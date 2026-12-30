using System.Collections.Immutable;
using System.Threading.Channels;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine : IAsyncDisposable
{
    public int PlayerLimit => _options.MaxPlayers;

    private sealed class Session(Guid id)
    {
        public Guid Id { get; } = id;
        public SessionPhase Phase;
        public long LastChat = -1, LastEmote = -1;
        public long? PlayerId;
        public Guid JoinAttempt;
        public HashSet<string> Subscriptions { get; } = new(StringComparer.Ordinal);
        public Queue<OutboundMessage> Presentations { get; } = new();
        public Queue<OutboundMessage> Outbox { get; } = new();
    }
    private sealed record SaveWaiter(long MinimumRevision, TaskCompletionSource<SaveReceipt> Completion);
    private sealed record SaveJob(Guid Id, WorldSnapshot Snapshot, Guid CorrelationId, bool IsDayCommit);
    private readonly Channel<Action> _inputs = Channel.CreateBounded<Action>(new BoundedChannelOptions(1024)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Task _loop;
    private readonly ISnapshotStore _store;
    private readonly ServerOptions _options;
    private readonly Guid _runId = Guid.NewGuid();
    private readonly Guid _worldId;
    private readonly Dictionary<long, PlayerRecord> _players;
    private readonly Dictionary<string, LocationDefinition> _locations;
    private readonly Dictionary<string, HashSet<long>> _members;
    private readonly Dictionary<Guid, Session> _sessions = [];
    // Keep recent close retries idempotent without retaining queues or scanning old connections on broadcast.
    private const int ClosedSessionHistoryCapacity = 64;
    private readonly OrderedDictionary<Guid, SessionView> _recentlyClosed = [];
    private readonly Dictionary<long, Guid> _claims = [];
    private readonly Dictionary<long, OnlinePlayer> _online = [];
    private readonly Queue<EventEnvelope> _journal = new();
    private readonly HashSet<Guid> _overflowed = [];
    private readonly List<SaveWaiter> _saveWaiters = [];
    private Calendar _calendar;
    private WorldPhase _phase;
    private long _revision, _tick, _eventSequence, _outboundSequence;
    private long _lastSavedRevision;
    private TimeSpan _clockAccumulator;
    private SaveJob? _saveJob;
    private Guid _cause, _correlation;
    private Task<SaveReceipt>? _stopSave;
    private bool _disposed;

    private ServerEngine(ISnapshotStore store, ServerOptions options, WorldSnapshot snapshot, SnapshotLoad load, WorldSnapshot source)
    {
        InitialWorld.Validate(snapshot);
        options.Validate();
        if (options.UseRosterCapacity)
        {
            if (snapshot.Players.IsEmpty || snapshot.Players.Length > options.MaxPlayers)
                throw new InvalidDataException($"Expected between 1 and {options.MaxPlayers} playable characters.");
            options = options with { MaxPlayers = snapshot.Players.Length };
        }
        _store = store; _options = options;
        _dayHooks = CreateDayHooks(options);
        _worldEvents = snapshot.Events;
        _festivals = snapshot.Festivals;
        _island = snapshot.Island;
        _restoration = snapshot.Restoration;
        _community = snapshot.Community;
        _bonds = snapshot.Bonds;
        _orders = snapshot.Orders;
        _dungeon = snapshot.Dungeon;
        _retiredPlayers = snapshot.RetiredPlayers;
        _shop = snapshot.Shop;
        _shipping = snapshot.Shipping;
        _wallet = snapshot.Wallet;
        _conditions = snapshot.Conditions;
        _lastSettlement = snapshot.LastSettlement;
        _teamFlags = snapshot.TeamFlags;
        _itemFlows = snapshot.ItemFlows!;
        _flowsById = _itemFlows.ToDictionary(f => f.OperationId);
        _worldId = snapshot.WorldId; _revision = snapshot.Revision; _calendar = snapshot.Calendar;
        _players = snapshot.Players.ToDictionary(p => p.Id);
        _itemDefinitions = snapshot.Entities!.ItemDefinitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        _inventories = snapshot.Entities.Inventories.ToDictionary(i => i.Id, StringComparer.Ordinal);
        _chests = snapshot.Entities.Chests.ToDictionary(c => c.Id, StringComparer.Ordinal);
        _drops = snapshot.Entities.Drops.ToDictionary(d => d.Id, StringComparer.Ordinal);
        _lastSoilRemovalRevision = snapshot.Entities.LastSoilRemovalRevision;
        _resources = snapshot.Entities.Resources.ToDictionary(n => (n.LocationId, n.Position));
        _trees = snapshot.Entities.Trees.ToDictionary(t => (t.LocationId, t.Position));
        _soil = snapshot.Entities.Soil.ToDictionary(t => (t.LocationId, t.Position));
        _objects = snapshot.Entities.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        foreach (var obj in _objects.Values.Where(o => o.Fixture?.Blocks == true)) _fences.Add(obj.Position);
        _occupancy = _chests.Values.Select(c => (c.LocationId, c.Position))
            .Concat(_objects.Values.Select(o => (o.LocationId, o.Position))).Concat(_soil.Keys).Concat(_trees.Keys).Concat(_resources.Keys).ToHashSet();
        foreach (var tile in snapshot.Locations.SelectMany(l => l.BinTiles()))
        {
            _occupancy.Add(("Farm", tile));
            _walls.Add(tile);
        }
        _buildings = snapshot.Entities.Buildings.ToDictionary(b => b.Id);
        foreach (var b in _buildings.Values) ReserveSite(b, true);
        _npcs = snapshot.Entities.Npcs.ToDictionary(n => n.Id);
        _animals = snapshot.Entities.Animals.ToDictionary(a => a.Id);
        foreach (var a in _animals.Values) _animalPositions.Add(a.Id, InBarn(a));
        _locations = snapshot.Locations.ToDictionary(l => l.Id, StringComparer.Ordinal);
        _members = _locations.Keys.ToDictionary(k => k, _ => new HashSet<long>(), StringComparer.Ordinal);
        _lastSavedRevision = load.World?.Revision ?? -1;
        _phase = _calendar.TimeOfDay == 2600 ? WorldPhase.TransitionPending : WorldPhase.Running;
        _cause = _correlation = Guid.NewGuid();
        if (load.Recovered) Emit(new WorldRecoveryCompleted(_worldId, source.Revision));
        if (source.SchemaVersion != snapshot.SchemaVersion)
            Emit(new WorldMigrated(_worldId, source.SchemaVersion, snapshot.SchemaVersion, source.Revision));
        if (load.World != null) Emit(new WorldLoaded(_worldId, _revision));
        else Emit(new WorldCreated(_worldId, snapshot.SchemaVersion));
        _loop = Task.Run(async () =>
        {
            await foreach (var action in _inputs.Reader.ReadAllAsync()) action();
        });
    }

    public static async Task<ServerEngine> CreateAsync(ISnapshotStore store, ServerOptions? options = null,
        WorldSnapshot? initialWorld = null)
    {
        var load = await store.LoadWithMetadataAsync();
        var source = load.World ?? initialWorld ?? InitialWorld.Create();
        return new(store, options ?? new(), InventoryModel.Upgrade(source), load, source);
    }

    public Task<CommandResult> ExecuteAsync(ServerCommand command) =>
        command is SetReady ready
            ? InvokeAsync(() => RespondToSleepCheck(ready)).Unwrap()
            : InvokeAsync(() => Dispatch(command));

    private CommandResult Dispatch(ServerCommand command)
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (command is AwakePlayerCommand requested && TryPlayer(requested.SessionId, out var requester)
            && !_players[requester.PlayerId].Access.Allows(Required(requested))) return Reject(ErrorCode.AccessDenied);
        if (command is AwakePlayerCommand action && TryPlayer(action.SessionId, out var actor) && (actor.Sleep != SleepState.Awake || _players[actor.PlayerId].Passout is not null))
            return Reject(ErrorCode.InvalidPhase);
        if (command is AwakePlayerCommand placement && command is (PlaceChest or PlaceObject or DropItems)
            && TryPlayer(placement.SessionId, out var visitor) && IsLevel(visitor.LocationId)) return Reject(ErrorCode.InvalidLocation);
        if (command is AwakePlayerCommand playing && command is not (ApplyPlayerMovement or ChangePlayerLocation or SubmitMinigameAction)
            && TryPlayer(playing.SessionId, out var arcade) && arcade.Minigame != null) return Reject(ErrorCode.ResourceBusy);
        if (command is AwakePlayerCommand casting && command is not (ApplyPlayerMovement or ChangePlayerLocation or ResolveFishingAttempt or CancelFishing)
            && TryPlayer(casting.SessionId, out var angler) && angler.Fishing != null) return Reject(ErrorCode.ResourceBusy);
        if (command is AwakePlayerCommand mounted && command is not (ApplyPlayerMovement or ChangePlayerLocation or DismountHorse)
            && TryPlayer(mounted.SessionId, out var rider) && rider.MountId.HasValue) return Reject(ErrorCode.InvalidPhase);
        return command switch
        {
            SendChat c => Chat(c), SendEmote c => Emote(c),
            AdoptPet c => TendPet(c, c.ExpectedMovementEpoch), FillPetBowl c => TendPet(c, c.ExpectedMovementEpoch),
            MountHorse c => Mount(c), DismountHorse c => Dismount(c),
            EnterBed c => Enter(c), LeaveBed c => ExitBed(c),
            OpenSession c => Open(c), ReservePlayer c => Reserve(c),
            JoinPlayer c => AttemptJoin(c), RequestResync c => Resync(c), LeavePlayer c => Leave(c.SessionId, c.Reason),
            ApplyPlayerMovement c => Move(c), ChangePlayerLocation c => Warp(c), AdvanceSimulation c => Advance(c),
            OpenChest c => OpenContainer(c), CloseChest c => CloseContainer(c), TransferItems c => Transfer(c), SortInventory c => Sort(c),
            ReorderBackpack c => Reorder(c), ChestInventoryAction c => EditChest(c),
            SetDropClaim c => ChangeClaim(c), DropItems c => Discard(c), PickUpDrop c => PickUp(c),
            ChangeChestAppearance c => RecolorChest(c),
            EquipItem c => ChangeEquipment(c.SessionId, c.SourceSlot, c.Slot, c.ExpectedBackpackVersion, equip: true),
            UnequipItem c => ChangeEquipment(c.SessionId, c.TargetSlot, c.Slot, c.ExpectedBackpackVersion, equip: false),
            BeginToolCharge c => BeginCharge(c), CancelToolCharge c => CancelCharge(c), TargetedToolCommand c => ResolveTool(c),
            RefillTool c => Refill(c),
            PlantGrassStarter c => PlantGrass(c),
            TrimPasture c => Mow(c),
            PlantTree c => Plant(c), ShakeTree c => Shake(c), UseTapper c => Tap(c),
            GatherCommand c => Gather(c),
            EnterDungeonLevel c => EnterMine(c), DungeonCommand c => Explore(c),
            SendSupplyParcel c => PostParcel(c), CollectMail c => CollectAttachment(c),
            ReadMail c => Inbox(c, c.MailId), ClaimMailAttachment c => Inbox(c, c.MailId),
            InteractWithResident c => Interact(c),
            GiveGift c => GiftNpc(c),
            TransferGiftToPlayer c => Invite(c.SessionId, Partner.Player(c.RecipientId), c.ExpectedVersion, c.ExpectedMovementEpoch, InvitationKind.Gift, c),
            ProposeRelationship c => Invite(c.SessionId, c.Other, c.ExpectedVersion, c.ExpectedMovementEpoch, InvitationKind.Dating),
            ProposeMarriage c => Invite(c.SessionId, c.Other, c.ExpectedVersion, c.ExpectedMovementEpoch, InvitationKind.Marriage),
            RespondToProposal c => Respond(c), RequestDivorce c => Divorce(c), ChooseFamilyOutcome c => ExpandFamily(c),
            UseTaskBoard c => UseBoard(c),
            AcceptQuest c => AcceptPersonal(c), ObjectiveCommand c => HandleObjective(c),
            TalkToNpc c => Talk(c), ChooseDialogueOutcome c => Answer(c),
            BeginFishing c => Cast(c), ResolveFishingAttempt c => Reel(c), CancelFishing c => CancelCast(c),
            BaitCrabPot c => OperatePot(c, c.ObjectId, c.SourceSlot, c.ExpectedVersion, c.ExpectedBackpackVersion, c.ExpectedMovementEpoch),
            CollectCrabPot c => OperatePot(c, c.ObjectId, c.TargetSlot, c.ExpectedVersion, c.ExpectedBackpackVersion, c.ExpectedMovementEpoch),
            AnimalCommand c => TendAnimal(c),
            CookMeal c => Cook(c),
            FixtureCommand c => EditFixture(c),
            RenovateHouse c => EditRoom(c, c.ExpectedVersion, c.ExpectedMovementEpoch),
            ChangeDecoration c => EditRoom(c, c.ExpectedVersion, c.ExpectedMovementEpoch),
            StartBuildingConstruction c => Build(c), BuildingCommand c => ManageBuilding(c),
            StartMinigame c => BeginArcade(c), SubmitMinigameAction c => PlayArcade(c),
            ChooseStoryOption c => StoryAction(c, c.StoryId), SkipStoryEvent c => StoryAction(c, c.StoryId),
            FestivalCommand c => AttendFestival(c),
            DiscoveryCommand c => Discover(c),
            IslandCommand c => OnIsland(c),
            TownCommand c => AtTownCounter(c),
            ShippingCommand c => Ship(c),
            TransferMoney c => TransferGold(c),
            MachineCommand c => UseMachine(c),
            SoilAction c => ChangeSoil(c),
            CultivateFarm c => Cultivate(c),
            ConsumeFood c => Eat(c),
            CraftItem c => Craft(c),
            ChooseProfession c => UpdateProfession(c.SessionId, c.Skill, c.ExpectedVersion, c),
            ResetProfession c => UpdateProfession(c.SessionId, c.Skill, c.ExpectedVersion, null),
            SelectActiveItem c => SelectItem(c),
            PlaceObject c => PlaceWorldObject(c), RemoveObject c => RemoveWorldObject(c),
            SetSignDisplay c => ChangeSignDisplay(c),
            PlaceChest c => PlaceContainer(c), HitChest c => UseChestTool(c), MoveChest c => MoveContainer(c), RemoveChest c => RemoveContainer(c),
            _ => Reject(ErrorCode.InvalidPayload)
        };
    }

    public Task<ServerView> InspectAsync() => InvokeAsync(() => new ServerView(Capture(), _phase, _tick,
        _online.Values.OrderBy(p => p.PlayerId).ToImmutableArray(),
        _sessions.Values.Select(s => new SessionView(s.Id, s.Phase, s.PlayerId))
            .Concat(_recentlyClosed.Values).ToImmutableArray(),
        _locations.Values.Select(l => new LocationView(l, _members[l.Id].Order().ToImmutableArray(),
            IsActive(l.Id), _manualLocations.Contains(l.Id))).ToImmutableArray(),
        new(_saveJob?.Id, _saveJob?.Snapshot.Revision, _lastSavedRevision, _revision > _lastSavedRevision),
        ChestAccess(), _locks.Values.ToImmutableArray(), _transition, _readyCheck, AnimalPositions(), Levels(), _invitations.Values.ToImmutableArray()));

    // Diagnostic journal is bounded. Sequence numbers allow readers to detect gaps.
    public Task<ImmutableArray<EventEnvelope>> EventsAsync(long afterSequence = 0) =>
        InvokeAsync(() => _journal.Where(e => e.Sequence > afterSequence).ToImmutableArray());

    public Task<ImmutableArray<OutboundMessage>> DrainOutboundAsync(Guid sessionId) => InvokeAsync(() =>
    {
        if (!_sessions.TryGetValue(sessionId, out var session)) return ImmutableArray<OutboundMessage>.Empty;
        var messages = session.Presentations.Count == 0 ? session.Outbox.ToImmutableArray()
            : session.Outbox.Concat(session.Presentations).OrderBy(m => m.Sequence).ToImmutableArray();
        session.Presentations.Clear();
        session.Outbox.Clear();
        return messages;
    });

    public async Task<SaveReceipt> SaveAsync(string reason = "manual") =>
        await await InvokeAsync(() => _phase == WorldPhase.Stopping
            ? throw new InvalidOperationException("Server is stopping; use ShutdownAsync to retry the final save.")
            : RequestSave(reason));

    // Periodic saves must not capture a partially settled day. Comparing and
    // queueing on the actor also avoids serializing a clean world just to poll it.
    public async Task<SaveReceipt?> CheckpointAsync(string reason = "checkpoint", bool force = false)
    {
        var pending = await InvokeAsync(() => _phase == WorldPhase.Running && (force || _revision > _lastSavedRevision)
            ? RequestSave(reason) : null);
        return pending == null ? null : await pending;
    }

    public async Task<SaveReceipt> ShutdownAsync()
    {
        var task = await InvokeAsync(() =>
        {
            if (_dayCompletion is not null) return StopAfterDayAsync(_dayCompletion.Task);
            if (_phase != WorldPhase.Stopping)
            {
                _phase = WorldPhase.Stopping;
                Emit(new ServerStopping(_worldId, _online.Count));
                foreach (var id in _sessions.Keys.ToArray()) Leave(id, "server stopping");
            }
            // Storage failure can be retried without reopening the world to new writes.
            if (_stopSave is null || _stopSave.IsFaulted) _stopSave = RequestSave("shutdown");
            return _stopSave;
        });
        return await task;
    }

    private async Task<SaveReceipt> StopAfterDayAsync(Task<CommandResult> day)
    {
        await day;
        return await ShutdownAsync();
    }

    private async Task<T> InvokeAsync<T>(Func<T> action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _inputs.Writer.WriteAsync(() =>
        {
            _cause = _correlation = Guid.NewGuid();
            try
            {
                var result = action();
                CloseOverflowedSessions();
                completion.SetResult(result);
            }
            catch (Exception ex) { completion.SetException(ex); }
        });
        return await completion.Task;
    }

    private CommandResult Open(OpenSession command)
    {
        if (command.SessionId == Guid.Empty) return Reject(ErrorCode.InvalidPayload);
        if (_recentlyClosed.ContainsKey(command.SessionId)) return Reject(ErrorCode.InvalidSession);
        if (_sessions.ContainsKey(command.SessionId)) return NoChange();
        var session = new Session(command.SessionId);
        _sessions.Add(session.Id, session);
        Emit(new ConnectionOpened(session.Id));
        var available = _players.Values.Where(p => !p.Access.Banned && !_claims.ContainsKey(p.Id));
        Send(session, new AvailablePlayers(available.Select(PublicProfile).ToImmutableArray(), _calendar));
        return Applied();
    }

    private CommandResult Reserve(ReservePlayer command)
    {
        if (!TrySession(command.SessionId, out var session)) return Reject(ErrorCode.InvalidSession);
        var result = Claim(session, command.PlayerId, command.ExpectedProfileVersion);
        if (result.Kind == ResultKind.Rejected)
            Emit(new PlayerJoinAborted(session.Id, command.PlayerId, _cause, result.Error));
        return result;
    }

    // A pending introduction owns a slot, but it cannot vote, move, or resume the simulation.
    private CommandResult Claim(Session session, long id, long? profileVersion)
    {
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (session.Phase == SessionPhase.Active || session.PlayerId is long other && other != id)
            return Reject(ErrorCode.InvalidPhase);
        if (!_players.TryGetValue(id, out var player)) return Reject(ErrorCode.RoleUnavailable);
        if (player.Access.Banned) return Reject(ErrorCode.AccessDenied);
        if (profileVersion.HasValue && player.ProfileVersion != profileVersion) return Reject(ErrorCode.StaleEntity);
        if (_claims.TryGetValue(id, out var owner))
            return owner == session.Id ? NoChange() : Reject(ErrorCode.RoleUnavailable);
        if (_claims.Count >= _options.MaxPlayers) return Reject(ErrorCode.CapacityExceeded);
        _claims.Add(id, session.Id);
        session.PlayerId = id;
        session.Phase = SessionPhase.Reserved;
        session.JoinAttempt = _cause;
        Emit(new PlayerJoinReserved(session.Id, id, session.JoinAttempt));
        return Applied();
    }

    private CommandResult Join(JoinPlayer command)
    {
        if (!TrySession(command.SessionId, out var session)) return Reject(ErrorCode.InvalidSession);
        if (session.Phase == SessionPhase.Active)
            return session.PlayerId == command.PlayerId ? NoChange() : Reject(ErrorCode.InvalidPhase);
        if (session.Outbox.Count >= _options.OutboundCapacity) return Reject(ErrorCode.CapacityExceeded, "Drain outbound messages first.");
        if (command.ExpectedRevision is long expected && expected != _revision) return Reject(ErrorCode.StaleUpdate);
        var result = Claim(session, command.PlayerId, null);
        if (result.Kind == ResultKind.Rejected) return result;
        var player = _players[command.PlayerId];
        CancelSleep(SleepCancellation.PlayerJoined, player.Id);
        bool first = _online.Count == 0;
        session.Phase = SessionPhase.Active;
        SetSubscriptions(session, player.ResumeLocationId);
        _online.Add(player.Id, new(player.Id, session.Id, player.ResumeLocationId, player.ResumePosition,
            player.Facing, 0, -1));
        bool wasActive = IsActive(player.ResumeLocationId);
        _members[player.ResumeLocationId].Add(player.Id);
        _revision++;
        SendBaseline(session, player.Id, resync: false);
        PublishActivityChange(player.ResumeLocationId, wasActive, "join", session.Id);
        var joined = Emit(new PlayerJoined(session.Id, player.Id, player.ResumeLocationId, player.ResumePosition, _revision));
        Broadcast(joined, except: session.Id);
        if (first) { _clockAccumulator = TimeSpan.Zero; Emit(new WorldClockResumed()); }
        return Applied();
    }

    private CommandResult Leave(Guid sessionId, string reason)
    {
        if (!_sessions.TryGetValue(sessionId, out var session))
            return _recentlyClosed.ContainsKey(sessionId) ? NoChange() : Reject(ErrorCode.InvalidSession);
        if (session.Phase == SessionPhase.Reserved && session.PlayerId is long pending)
        {
            _claims.Remove(pending);
            session.PlayerId = null;
            Emit(new PlayerJoinAborted(session.Id, pending, session.JoinAttempt, ErrorCode.InvalidSession));
        }
        else if (session.PlayerId is long id && _online.TryGetValue(id, out var player))
        {
            CancelSleep(_phase == WorldPhase.Stopping ? SleepCancellation.Shutdown : SleepCancellation.PlayerLeft, id);
            InterruptCharge(id, ToolPowerReason.Left);
            foreach (var buff in player.Buffs.Values) EndBuff(_online[id], buff, reason);
            CancelInvitations(id);
            CancelOrb(player, "leave");
            EndFishing(id, "leave");
            ReleaseMount(player, reason);
            StopArcade(id, "leave");
            UnreadyFestival(player);
            _online.Remove(id);
            ReleaseLocks(player, reason);
            _players[id] = Project(player);
            _members[player.LocationId].Remove(id);
            if (_members[player.LocationId].Count == 0) _pursuits.Remove(player.LocationId);
            _claims.Remove(id);
            session.PlayerId = null;
            session.Phase = SessionPhase.Closed;
            _revision++;
            Broadcast(Emit(new PlayerLeft(sessionId, id, player.LocationId, reason)), except: sessionId);
            PublishActivityChange(player.LocationId, true, "leave");
            if (_online.Count == 0) { _clockAccumulator = TimeSpan.Zero; Emit(new WorldClockPaused("no active players")); }
        }
        session.Phase = SessionPhase.Closed;
        session.Presentations.Clear();
        if (session.Subscriptions.Count > 0)
            Emit(new ReplicationScopeChanged(session.Id, session.Subscriptions.Order(StringComparer.Ordinal).ToImmutableArray(), []));
        session.Subscriptions.Clear();
        session.Outbox.Clear();
        _sessions.Remove(sessionId);
        if (_recentlyClosed.Count == ClosedSessionHistoryCapacity) _recentlyClosed.RemoveAt(0);
        _recentlyClosed.Add(sessionId, new SessionView(sessionId, SessionPhase.Closed, null));
        Emit(new SessionClosed(sessionId, reason));
        return Applied();
    }

    private CommandResult Move(ApplyPlayerMovement command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (command.MovementEpoch != player.MovementEpoch || command.Sequence <= player.LastMovementSequence)
            return Reject(ErrorCode.StaleUpdate);
        if (!_locations[player.LocationId].Contains(command.Position) || command.Facing is < 0 or > 3)
            return Reject(ErrorCode.InvalidPayload);
        if (IsLevel(player.LocationId) && !_levels[_locations[player.LocationId].InstanceId!.Value].GateOpen
            && command.Position.X >= 6) return Reject(ErrorCode.PositionBlocked);
        if (player.LocationId == "Farm" && CrossesBarrier(player.Position, command.Position))
            return Reject(ErrorCode.PositionBlocked);
        _online[player.PlayerId] = player with { Dialogue = null, Position = command.Position, Facing = command.Facing, LastMovementSequence = command.Sequence };
        if (player.Position == command.Position && player.Facing == command.Facing) return NoChange();
        if (player.Position != command.Position) ObserveMineStep(player.LocationId, command.Position);
        _revision++;
        Broadcast(Emit(new PlayerPositionChanged(player.PlayerId, player.LocationId, player.Position,
            command.Position, command.Facing, player.MovementEpoch)));
        if (player.Position != command.Position) EndFishing(player.PlayerId, "moved");
        if (!AtFair(_online[player.PlayerId]))
        {
            StopArcade(player.PlayerId, "left venue");
            UnreadyFestival(player);
        }
        MoveHorse(_online[player.PlayerId]);
        ReleaseLocks(_online[player.PlayerId], "out of reach", onlyOutOfReach: true);
        return Applied();
    }

    private CommandResult Warp(ChangePlayerLocation command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (command.ExpectedMovementEpoch != player.MovementEpoch) return Reject(ErrorCode.StaleUpdate);
        if (string.IsNullOrWhiteSpace(command.LocationId) || !_locations.TryGetValue(command.LocationId, out var location)) return Reject(ErrorCode.InvalidLocation);
        if (!location.Contains(command.Position) || command.Facing is < 0 or > 3) return Reject(ErrorCode.InvalidPayload);
        if (IsLevel(location.Id)) return Reject(ErrorCode.AccessDenied);
        var travel = CheckTravel(player.LocationId, location.Id, player.PlayerId);
        if (travel != ErrorCode.None) return Reject(travel);
        if (location.Id == _community.IslandId && player.LocationId != location.Id
            && (!_community.Ferry || player.LocationId != "Town" || !CanReachPosition(player, TownCounter)))
            return Reject(ErrorCode.AccessDenied);
        if (location.Id == "Farm" && (_walls.Contains(TileOf(command.Position)) || _fences.Contains(TileOf(command.Position)))) return Reject(ErrorCode.PositionBlocked);
        if (location.BuildingId is Guid building && location.Id != player.LocationId
            && (player.LocationId != "Farm" || !CanReachPosition(player, _buildings[building].Entrance)))
            return Reject(ErrorCode.OutOfReach);
        var session = _sessions[command.SessionId];
        int requiredMessages = 2 + (player.Power is null ? 0 : 1) + _locks.Values.Count(l => l.SessionId == session.Id);
        if (session.Outbox.Count + requiredMessages > _options.OutboundCapacity) return Reject(ErrorCode.CapacityExceeded);
        if (player.LocationId == command.LocationId && player.Position == command.Position && player.Facing == command.Facing)
            return NoChange();
        ReleaseLocks(player, "location changed");
        InterruptCharge(player.PlayerId, ToolPowerReason.Warped);
        _revision++;
        EndFishing(player.PlayerId, "warp");
        if (location.Id != "Farm") ReleaseMount(player, "warp");
        Relocate(player, location, command.Position, command.Facing);
        if (location.Id != player.LocationId && location.BuildingId is Guid home) HatchOnEntry(home);
        MoveHorse(_online[player.PlayerId]);
        return Applied();
    }

    private void Relocate(OnlinePlayer player, LocationDefinition location, Position position, int facing, bool rescue = false)
    {
        var session = _sessions[player.SessionId];
        CancelInvitations(player.PlayerId);
        CancelOrb(player, "warp");
        StopArcade(player.PlayerId, "warp");
        UnreadyFestival(player);
        bool changed = player.LocationId != location.Id;
        bool destinationWasActive = IsActive(location.Id);
        long epoch = checked(player.MovementEpoch + 1);
        _online[player.PlayerId] = _online[player.PlayerId] with { Dialogue = null, LocationId = location.Id, Position = position,
            Facing = facing, MovementEpoch = epoch, LastMovementSequence = -1 };
        if (rescue && !changed)
        {
            Broadcast(Emit(new PlayerPositionChanged(player.PlayerId, location.Id, player.Position, position, facing, epoch)));
            return;
        }
        _members[player.LocationId].Remove(player.PlayerId);
        _members[location.Id].Add(player.PlayerId);
        if (_members[player.LocationId].Count == 0) _pursuits.Remove(player.LocationId);
        SetSubscriptions(session, location.Id);
        Send(session, new LocationBaseline(location, _members[location.Id].Select(id => VisibleActor(_online[id], player.PlayerId)).ToImmutableArray(), ActiveLocations()));
        PublishActivityChange(location.Id, destinationWasActive, "entered", session.Id);
        Broadcast(Emit(new PlayerLocationChanged(player.PlayerId, player.LocationId, location.Id,
            player.Position, position, facing, epoch)));
        PublishActivityChange(player.LocationId, true, "departed", session.Id);
    }

    private CommandResult Advance(AdvanceSimulation command)
    {
        if (command.Elapsed < TimeSpan.Zero) return Reject(ErrorCode.InvalidPayload);
        _tick++;
        if (_online.Count == 0 || _phase != WorldPhase.Running) return NoChange();
        var elapsed = command.Elapsed;
        if (elapsed > _options.MaxElapsedPerInput)
        {
            Emit(new SimulationTimeDiscarded(elapsed - _options.MaxElapsedPerInput));
            elapsed = _options.MaxElapsedPerInput;
        }
        _clockAccumulator += elapsed;
        int steps = 0;
        while (_clockAccumulator >= _options.TimePerTenMinutes && steps < _options.MaxTimeStepsPerInput)
        {
            _clockAccumulator -= _options.TimePerTenMinutes;
            var previous = _calendar;
            int minutes = previous.TimeOfDay / 100 * 60 + previous.TimeOfDay % 100 + 10;
            _calendar = previous with { TimeOfDay = Math.Min(2600, minutes / 60 * 100 + minutes % 60) };
            _revision++; steps++;
            Broadcast(Emit(new GameTimeAdvanced(previous, _calendar)));
            AdvanceDropDeadlines();
            AdvanceMachines();
            AdvanceFishing();
            AdvanceOrbs();
            AdvanceNpcs();
            AdvancePasture();
            ExpireArcade();
            if (_worldEvents.Mist?.EndStep <= _calendar.Step) ClearMist("expired");
            CancelInvitations();
            ExpireBuffs();
            if (_calendar.TimeOfDay == 2600)
            {
                ReachDayBoundary();
                break;
            }
        }
        if (_clockAccumulator >= _options.TimePerTenMinutes)
        {
            // Bound catch-up work and accumulated debt; retain only the fractional step.
            long remainder = _clockAccumulator.Ticks % _options.TimePerTenMinutes.Ticks;
            Emit(new SimulationTimeDiscarded(_clockAccumulator - TimeSpan.FromTicks(remainder)));
            _clockAccumulator = TimeSpan.FromTicks(remainder);
        }
        bool powerChanged = _phase == WorldPhase.Running && AdvanceCharges(elapsed);
        bool pursued = _phase == WorldPhase.Running && AdvancePursuits(elapsed);
        return steps == 0 && !powerChanged && !pursued ? NoChange() : Applied();
    }

    private WorldSnapshot Capture() => new(InitialWorld.CurrentSchema, _worldId, _revision, _calendar,
        _players.Values.OrderBy(p => p.Id).Select(p =>
            _online.TryGetValue(p.Id, out var online) ? Project(online) : p).ToImmutableArray(),
        _locations.Values.Where(l => !IsLevel(l.Id)).OrderBy(l => l.Id, StringComparer.Ordinal).ToImmutableArray(), CaptureEntities(), _itemFlows)
        { Restoration = _restoration, Events = _worldEvents, Festivals = _festivals, Island = _island, Community = _community, Bonds = _bonds, Orders = _orders, Dungeon = _dungeon, RetiredPlayers = _retiredPlayers, Shop = _shop, Shipping = _shipping, Wallet = _wallet, TeamFlags = _teamFlags, LastSettlement = _lastSettlement, Conditions = _conditions };
    private PlayerRecord Project(OnlinePlayer online) => _players[online.PlayerId] with
    {
        // Dynamic levels are run-local. A reconnect resumes at the permanent mine entrance.
        ResumeLocationId = IsLevel(online.LocationId) ? "Town" : online.LocationId,
        // A saved 26:00 boundary must preserve the sleep destination even after a failed day write.
        ResumePosition = IsLevel(online.LocationId) ? DungeonLevel.Entrance : online.Sleep == SleepState.Sleeping ? _players[online.PlayerId].BedPosition!.Value : online.Position,
        Facing = online.Facing
    };

    private Task<SaveReceipt> RequestSave(string reason)
    {
        var completion = new TaskCompletionSource<SaveReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        _saveWaiters.Add(new(_revision, completion));
        if (_saveJob is null) StartSave(reason);
        return completion.Task;
    }

    private void StartSave(string reason, WorldSnapshot? dayDraft = null)
    {
        var job = new SaveJob(Guid.NewGuid(), dayDraft ?? Capture(), _correlation, dayDraft is not null);
        _saveJob = job;
        Emit(new WorldSaveStarted(job.Id, job.Snapshot.Revision, reason));
        // Capture above is immutable. Only I/O runs concurrently; completion re-enters the actor.
        _ = Task.Run(async () =>
        {
            Exception? failure = null;
            try { await _store.WriteAsync(job.Id, job.Snapshot); }
            catch (Exception ex) { failure = ex; }
            await _inputs.Writer.WriteAsync(() => CompleteSave(job, failure));
        });
    }

    private void CompleteSave(SaveJob job, Exception? failure)
    {
        _cause = job.Id; _correlation = job.CorrelationId;
        if (_saveJob?.Id != job.Id) return;
        _saveJob = null;
        if (failure is not null)
        {
            Emit(new WorldSaveFailed(job.Id, job.Snapshot.Revision, failure.Message));
            foreach (var waiter in _saveWaiters) waiter.Completion.TrySetException(failure);
            _saveWaiters.Clear();
            if (job.IsDayCommit) FailDay(failure);
            else if (_dayCompletion is not null) StartDaySave();
            CloseOverflowedSessions();
            return;
        }
        _lastSavedRevision = job.Snapshot.Revision;
        Emit(new WorldSaveCompleted(job.Id, job.Snapshot.Revision));
        if (job.IsDayCommit)
        {
            ResumeDay(job);
            CloseOverflowedSessions();
        }
        foreach (var waiter in _saveWaiters.Where(w => w.MinimumRevision <= job.Snapshot.Revision).ToArray())
        {
            waiter.Completion.TrySetResult(new(job.Id, job.Snapshot.Revision));
            _saveWaiters.Remove(waiter);
        }
        if (_phase == WorldPhase.Stopping && _stopSave?.IsCompletedSuccessfully == true)
            Emit(new ServerStopped(_worldId, job.Id, job.Snapshot.Revision));
        if (_dayCompletion is not null) StartDaySave();
        else if (_saveWaiters.Count != 0) StartSave("pending newer revision");
    }

    private EventEnvelope Emit(ServerEvent payload)
    {
        var envelope = new EventEnvelope(Guid.NewGuid(), _runId, ++_eventSequence, _revision, _tick, _cause, _correlation, payload);
        if (_journal.Count >= _options.JournalCapacity) _journal.Dequeue();
        _journal.Enqueue(envelope);
        return envelope;
    }
    private void Send(Session session, ReplicationPayload payload)
    {
        if (session.Phase == SessionPhase.Closed) return;
        if (session.Outbox.Count >= _options.OutboundCapacity) { _overflowed.Add(session.Id); return; }
        MakePresentationRoom(session);
        session.Outbox.Enqueue(new(++_outboundSequence, _revision, payload));
    }
    private void Broadcast(EventEnvelope envelope, Guid? except = null)
    {
        foreach (var session in _sessions.Values)
        {
            if (session.Phase != SessionPhase.Active || session.Id == except || session.PlayerId is not long viewer) continue;
            var visible = VisibleEvent(envelope.Payload, viewer);
            if (visible != null)
                Send(session, new EventUpdate(ReferenceEquals(visible, envelope.Payload) ? envelope : envelope with { Payload = visible }));
        }
    }
    private void CloseOverflowedSessions()
    {
        while (_overflowed.Count > 0)
        {
            var ids = _overflowed.ToArray(); _overflowed.Clear();
            foreach (var id in ids)
            {
                Emit(new ReplicationResyncRequired(id, null, "outbound queue overflow"));
                Leave(id, "outbound queue overflow");
            }
        }
    }
    private void SetSubscriptions(Session session, string locationId)
    {
        session.Presentations.Clear();
        var before = session.Subscriptions.Order(StringComparer.Ordinal).ToImmutableArray();
        session.Subscriptions.Clear();
        foreach (var location in _locations.Values)
            if (location.AlwaysActive || location.Id == locationId) session.Subscriptions.Add(location.Id);
        if (!session.Subscriptions.SetEquals(before))
            Emit(new ReplicationScopeChanged(session.Id, before, session.Subscriptions.Order(StringComparer.Ordinal).ToImmutableArray()));
    }
    private bool TrySession(Guid id, out Session session) =>
        _sessions.TryGetValue(id, out session!) && session.Phase != SessionPhase.Closed;
    private bool TryPlayer(Guid sessionId, out OnlinePlayer player)
    {
        player = null!;
        return TrySession(sessionId, out var session) && session.Phase == SessionPhase.Active
            && session.PlayerId is long id && _online.TryGetValue(id, out player!);
    }
    private static CommandResult Applied() => new(ResultKind.Applied);
    private static CommandResult NoChange() => new(ResultKind.NoChange);
    private static CommandResult Reject(ErrorCode error, string? detail = null) => new(ResultKind.Rejected, error, detail);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try { await ShutdownAsync(); }
        finally
        {
            _disposed = true;
            _inputs.Writer.TryComplete();
            await _loop;
        }
    }
}
