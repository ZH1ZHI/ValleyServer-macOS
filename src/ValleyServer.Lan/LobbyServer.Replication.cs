using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private sealed class PeerSession(Guid id, LobbySnapshot offer)
    {
        public Guid Id { get; } = id;
        public LobbySnapshot Offer { get; } = offer;
        public long? ContextPlayerId { get; set; }
        public ResidentSync Residents { get; } = new();
        public Calendar Date { get; set; } = offer.Calendar;
        public DailyConditions? Conditions { get; set; }
        public OnlinePlayer? Actor { get; set; }
        public Dictionary<string, LocationDefinition> Destinations { get; } = new(StringComparer.Ordinal);
        public FarmSync Farm { get; } = new();
        public OutdoorSync? Field(string location) => location switch
        {
            "Farm" => Farm,
            "Greenhouse" => Outdoors.GetValueOrDefault(location),
            _ => null
        };
        public Dictionary<string, OutdoorSync> Outdoors { get; } = new(StringComparer.Ordinal);
        public long ChatSequence { get; set; }
        public uint ChestSent { get; set; }
        public ChestInventoryBaseline? Chest { get; set; }
        public PublicLoadout? Look { get; set; }
        public PrivatePlayerState? Private { get; set; }
        public DropPair? Discard { get; set; }
        public ResidentBook ResidentBonds { get; } = new();
        public CraftBook Recipes { get; } = new();
        public FishBook Fish { get; } = new();
        public BackpackDraft? Drag { get; set; }
        public PendingCast? Cast { get; set; }
        public LivestockOrder? Livestock { get; set; }
        public SmithOrder? Smith { get; set; }
        public BuildOrder? Construction { get; set; }
        public Demolition? PendingRemoval { get; set; }
        public SalePair? Sale { get; set; }
        public Guid WorldId { get; set; }
        public ShopStockBook Stock { get; } = new();
        public FareApproval? Fare { get; set; }
        public long ArrivalUntil { get; set; }
        public uint BagSent { get; set; }
        public NoteSession Note { get; set; } = new();
        public long? NoteEpoch { get; set; }
        public long RestoringUntil { get; set; }
        public bool CorrectPlayer { get; set; }
        public bool CorrectPosition { get; set; }
        public NetVersion PersonalWallet { get; set; }
        public Position? WakeDefault { get; set; }
        public FarmerDelta? WakeLocation { get; set; }
        public bool AwaitingMineLanding { get; set; }
        public PendingContact? Contact { get; set; }
        public Position? MineTarget { get; set; }
        public long CollisionAt { get; set; }
        public int EncounterHealth { get; set; }
        public ReplicaClock MineClock { get; set; } = new();
        public ReplicaMap<Guid, WorldDropState> MineDrops { get; } = new();
        public ReplicaClock Host { get; } = new();
        public ReplicaClock Team { get; } = new();
        public int WorldMineDepth { get; set; }
        public ReplicaClock World { get; } = new();
        public ReplicaClock Farmer { get; } = new();
        public Dictionary<long, PeerView> Peers { get; } = new();

        // Discards, sales and held items belong to the map and inventory
        // on which they started. Never finish across a reset.
        public void CancelPendingItems()
        {
            Cast = null;
            CancelSale(this);
            CancelConstruction(this);
            if (Discard == null && Drag == null) return;
            Discard = null;
            Drag = null;
            CorrectPlayer = true;
        }
    }

    // A named root remains available for team chat and night barriers. Keep the
    // last loadout actually sent to this viewer so a reunion can also clear items.
    private sealed class PeerView(PublicLoadout look)
    {
        private readonly ReplicaClock clock = new();
        public PublicLoadout Look { get; private set; } = look;

        public bool Send(Func<uint, bool> enqueue, PublicLoadout? visible = null)
        {
            if (!clock.Send(enqueue)) return false;
            if (visible != null) Look = visible;
            return true;
        }
    }

    private async Task ReplicateAsync(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        var events = await engine.DrainOutboundAsync(session.Id);
        if (!await engine.IsPlayerActiveAsync(session.Id, actor.PlayerId))
        {
            connection.Disconnect("Session closed");
            await CloseAsync(connection);
            return;
        }
        if (events.Any(m => m.Payload is EventUpdate { Event.Payload: DayStarted }))
            await StartOvernightAsync();
        if (overnight != null) return;

        if (session.Discard is { } incomplete && Expired(incomplete, actor))
        {
            session.Discard = null;
            session.CorrectPlayer = true;
        }
        if (session.Construction?.Expired(actor, session.Private, tradeClock.ElapsedMilliseconds) == true)
            CancelConstruction(session);
        if (session.Livestock?.Expired(actor, session.Private, tradeClock.ElapsedMilliseconds) == true) CancelSale(session);
        if (session.Smith?.Expired(actor, session.Private, tradeClock.ElapsedMilliseconds) == true) CancelSale(session);
        if (session.Sale?.Expired(actor, session.Private, tradeClock.ElapsedMilliseconds) == true) CancelSale(session);
        bool restorePeers = false;
        bool refresh = session.CorrectPlayer;
        bool checkChests = false;
        bool checkMineDrops = MineSite.At(actor.LocationId) != null && events.Any(e =>
            e.Payload is JoinBaseline or EventUpdate { Event.Payload: WorldDropSpawned or WorldDropPickedUp
                or WorldDropRemoved or WorldDropPositionChanged or WorldDropClaimChanged });
        bool checkObjects = false;
        bool checkRanches = false;
        bool checkForage = false;
        bool checkOrchard = false;
        bool checkShipping = false;
        bool checkPlayer = false;
        bool timeChanged = false;
        bool weather = false;
        bool luck = false;
        Calendar? date = null;
        int worldMineDepth = session.WorldMineDepth;
        // The engine already filters hearing by location and distance. Join a
        // one-shot signal only to its own committed tile change in this drain.
        HashSet<(long Revision, Guid Cause, Position Tile, string Cue)>? audible = null;
        if (actor.LocationId == "Farm")
            foreach (var message in events)
                if (message.Payload is EventUpdate { Event: { Payload: SharedSoundTriggered
                    { Origin.LocationId: "Farm", SoundId: "tool.hit" or "water.pour" } sound } source })
                    (audible ??= []).Add((source.WorldRevision, source.CausationId, sound.Origin.Position, sound.SoundId));

        bool Heard(EventEnvelope e, long owner, SoilTile soil, string cue) =>
            owner != actor.PlayerId && audible?.Remove((e.WorldRevision, e.CausationId, soil.Position, cue)) == true;

        foreach (var item in events)
        {
            if (item.Payload is JoinBaseline baseline)
            {
                refresh = restorePeers = true;
                session.CorrectPosition = true;
                session.CancelPendingItems();
                if (baseline.World.ViewerId != actor.PlayerId ||
                    !await RefreshFarmAsync(connection, session, actor)) return;
                worldMineDepth = Math.Max(worldMineDepth, baseline.World.Players.Max(p => p.Mine.ConnectedDepth));
                RestoreIncomingGifts(connection, session, baseline);
                date = session.Date = baseline.World.Calendar;
                session.Conditions = baseline.World.Conditions;
                weather = luck = true;
                if (sleep is { } vote && vote.Check.Id == baseline.ReadyCheck?.Id)
                    Send(connection, LobbyProtocol.ReadyAmounts("sleep", vote.Waiting.Count, vote.Check.Participants.Count));
                continue;
            }
            if (item.Payload is ChestInventoryBaseline) checkChests = true;
            if (item.Payload is not EventUpdate update) continue;
            if (update.Event.Payload is FishingAttemptEnded ended && session.Cast?.Id == ended.AttemptId)
            {
                session.Cast = null;
                session.CorrectPlayer = true;
            }
            if (update.Event.Payload is ChatMessageAccepted chat)
            {
                // The vanilla sender draws its own line before the server sees the packet.
                if (chat.PlayerId != actor.PlayerId && chat.Recipients.Contains(actor.PlayerId))
                    Send(connection, ChatInput.Encode(chat, actor.PlayerId));
                continue;
            }
            if (update.Event.Payload is PlayerEmoteTriggered emote)
            {
                if (emote.Origin.LocationId == actor.LocationId && LobbyProtocol.KnownEmote(emote.Cue) &&
                    session.Peers.TryGetValue(emote.PlayerId, out var clock) &&
                    sessions.Values.Any(s => s.Actor is { } player && player.PlayerId == emote.PlayerId &&
                        player.LocationId == actor.LocationId && player.MovementEpoch == emote.MovementEpoch))
                    clock.Send(tick => Send(connection, LobbyProtocol.PeerEmote(emote.PlayerId, tick, emote.Cue)));
                continue;
            }
            // Movement is already published on its own path. Walking out of range
            // emits ChestClosed, so walking alone never needs a whole map projection.
            if (update.Event.Payload is PlayerPositionChanged or PresentationEvent) continue;
            if (update.Event.Payload is AnimalPositionChanged or AnimalGrazed or GrassCut or GrassSpread or GrassTrimmed)
            {
                checkRanches = true;
                if (update.Event.Payload is AnimalGrazed) checkpoints?.Request("pasture meal");
                if (update.Event.Payload is AnimalPositionChanged or AnimalGrazed or GrassTrimmed) continue;
            }
            if (update.Event.Payload is not GameTimeAdvanced)
            {
                checkPlayer = true;
                if (update.Event.Payload is BuildingConstructionStarted or BuildingConstructionAdvanced or
                    BuildingConstructionCompleted or BuildingUpgradeStarted or BuildingUpgradeCompleted or
                    BuildingMoved or BuildingDemolished or AnimalDoorChanged or AnimalFed or AnimalPetted or
                    AnimalPurchased or IncubationStarted or AnimalHatched or AnimalBorn or AnimalRemoved or AnimalSold or AnimalHomeChanged or
                    AnimalStateChanged or AnimalProduceCollected) checkRanches = true;
                if (update.Event.Payload is AnimalHatched) checkpoints?.Request("coop hatch");
                if (ObjectChanged(update.Event.Payload)) checkObjects = true;
                if (ChestChanged(update.Event.Payload) || session.Chest != null) checkChests = true;
            }
            switch (update.Event.Payload)
            {
                case ReadyCheckCancelled cancelled when sleep?.Check.Id == cancelled.Check.Id:
                    ClearSleep();
                    break;
                case LocationWeatherChanged change:
                    UpdateWeather(change.Region, change.After, false);
                    break;
                case WeatherForecastChanged change:
                    UpdateWeather(change.Region, change.After, true);
                    break;
                case DailyLuckChanged change:
                    session.Conditions = session.Conditions! with { Luck = change.After };
                    luck = true;
                    break;
                case MineProgressChanged progress:
                    worldMineDepth = Math.Max(worldMineDepth, progress.After.ConnectedDepth);
                    break;
                case MineTargetMoved motion when motion.LocationId == actor.LocationId && session.MineTarget != null &&
                    MineSite.At(actor.LocationId) is { } mine:
                    var mineClock = session.MineClock;
                    if (!mineClock.Send(tick => Send(connection, LobbyProtocol.MineMove(mine,
                        new(tick, mineClock.Received ?? 0), motion.Position)))) return;
                    session.MineTarget = motion.Position;
                    session.CollisionAt = Environment.TickCount64 + 400;
                    break;
                case GameTimeAdvanced time:
                    timeChanged = true;
                    session.Date = time.Current;
                    if (date != null) { date = time.Current; break; }
                    session.World.Send(tick => Send(connection, LobbyProtocol.WorldTime(tick, time.Current.TimeOfDay)));
                    break;
                case FoodConsumed meal when meal.Food.DefinitionId is "turnip" or "bean" or "berry":
                    if (session.Peers.TryGetValue(meal.PlayerId, out var eater) && sessions.Values.Any(s =>
                        s.Actor is { } player && player.PlayerId == meal.PlayerId && player.LocationId == actor.LocationId))
                        eater.Send(tick => Send(connection, LobbyProtocol.PeerMeal(meal.PlayerId, tick, meal.Food)));
                    break;
                case ShippingItemDeposited or ShippingItemWithdrawn or ShippingSettled or WalletModeChanged:
                    checkShipping = true;
                    break;
                case VeinBroken vein:
                    checkForage |= vein.LocationId == actor.LocationId;
                    break;
                case ForageSpawned spawned:
                    checkForage |= spawned.Node.LocationId == "Farm" || spawned.Node.LocationId == actor.LocationId;
                    break;
                case ForageExpired expired:
                    checkForage |= expired.Node.LocationId == "Farm" || expired.Node.LocationId == actor.LocationId;
                    break;
                case ForageCollected pickup:
                    checkForage |= pickup.Node.LocationId == "Farm" || pickup.Node.LocationId == actor.LocationId;
                    break;
                case WorldDropSpawned spawn:
                    SyncDrop(connection, session.Farm, spawn.Drop.Id, spawn.Drop);
                    break;
                case WorldDropPickedUp pickup:
                    SyncDrop(connection, session.Farm, pickup.Before.Id, pickup.After);
                    break;
                case WorldDropRemoved deleted:
                    SyncDrop(connection, session.Farm, deleted.Drop.Id, null);
                    break;
                case WorldDropPositionChanged move:
                    SyncDrop(connection, session.Farm, move.After.Id, move.After);
                    break;
                case WorldDropClaimChanged claim:
                    SyncDrop(connection, session.Farm, claim.After.Id, claim.After);
                    break;
                case TreePlanted or TapperChanged or TreeGrowthAdvanced or FruitProduced or TreeShaken or TreeFelled:
                    checkOrchard = true;
                    break;
                case SoilTilled till:
                    SyncSoil(connection, session.Field(till.Tile.LocationId), till.Tile,
                        Heard(update.Event, till.PlayerId, till.Tile, "tool.hit") ? FarmImpact.Hoe : FarmImpact.None);
                    break;
                case SoilWatered water:
                    SyncSoil(connection, session.Field(water.Tile.LocationId), water.Tile,
                        Heard(update.Event, water.PlayerId, water.Tile, "water.pour") ? FarmImpact.Water : FarmImpact.None);
                    break;
                case SoilRemoved removal:
                    RemoveSoil(connection, session.Field(removal.Tile.LocationId), removal.Tile);
                    break;
                default:
                    foreach (var tile in SoilChanges(update.Event.Payload))
                        SyncSoil(connection, session.Field(tile.LocationId), tile);
                    break;
            }
        }
        if (worldMineDepth > session.WorldMineDepth)
        {
            if (!session.World.Send(tick => Send(connection, LobbyProtocol.WorldMineDepth(tick, worldMineDepth)))) return;
            session.WorldMineDepth = worldMineDepth;
        }
        if (weather && !SendWeather(connection, session, actor.LocationId, date)) return;
        if ((weather || timeChanged) && !SyncResident(connection, session, actor.LocationId)) return;
        if (timeChanged && !checkRanches && !SyncIncubatorTimers(connection, session.Farm, session.Date)) return;
        if (luck && !SendLuck(connection, session)) return;
        if (checkRanches || checkOrchard || checkObjects || checkChests || checkShipping || checkForage || checkMineDrops)
        {
            var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
            if (maps == null || checkRanches && !SyncRanches(connection, session, maps) ||
                checkOrchard && !SyncOrchard(connection, session.Farm, maps) ||
                checkShipping && !SyncSharedBin(connection, session.Farm, maps) ||
                checkForage && (!SyncForage(connection, session.Farm, maps) ||
                    session.Outdoors.TryGetValue(actor.LocationId, out var outside) && !SyncForage(connection, outside, maps)) ||
                checkObjects && !SyncObjects(connection, session.Farm, maps) ||
                checkMineDrops && !SyncMineDrops(connection, session, maps) ||
                checkChests && !await SyncChestsAsync(connection, session, actor, maps: maps)) return;
        }
        if (refresh || checkPlayer || session.CorrectPosition)
        {
            var state = await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId);
            if (state != null && SyncPrivate(connection, session, state, refresh)) session.CorrectPlayer = false;
        }

        if (restorePeers) RestorePeers(connection, session, force: true);
        if (!await CheckMineCollisionAsync(connection, session, actor)) connection.Disconnect("Mine synchronization failed");

        void UpdateWeather(WeatherRegion region, WeatherReading reading, bool forecast)
        {
            var conditions = session.Conditions!;
            var current = conditions.Regions[region];
            var next = forecast ? current with { Forecast = reading } : current with { Today = reading };
            session.Conditions = conditions with { Regions = conditions.Regions.SetItem(region, next) };
            weather |= region == LobbyProtocol.Region(actor.LocationId);
        }
    }

    private void RestorePeers(NetConnection connection, PeerSession viewer, bool force)
    {
        foreach (var other in sessions.Values)
        {
            if (other.Actor is not { } actor || actor.LocationId != viewer.Actor?.LocationId ||
                !viewer.Peers.TryGetValue(actor.PlayerId, out var view)) continue;
            view.Send(tick => Send(connection, LobbyProtocol.PeerMovement(actor, tick, true,
                force ? null : view.Look, other.Look)), other.Look);
        }
    }

    private bool SendWeather(NetConnection connection, PeerSession session, string scene, Calendar? date = null) =>
        session.World.Send(tick => Send(connection,
            LobbyProtocol.WorldConditions(tick, session.Conditions!.Regions[LobbyProtocol.Region(scene)], date)));

    private bool SendLuck(NetConnection connection, PeerSession session) =>
        session.Team.Send(tick => Send(connection,
            LobbyProtocol.TeamLuck(new(tick, session.Team.Received ?? 0), session.Conditions!.Luck.Value)));

    private sealed class FarmSync() : OutdoorSync("Farm")
    {
        public ShippingState Shipping { get; set; } = ShippingState.Empty;
        public uint ShippingSent { get; set; }
        public long DayId { get; set; }
        public ReplicaMap<Guid, WorldDropState> Drops { get; } = new();
        public ReplicaMap<(string Location, Position Tile), MapChest> Chests { get; } = new();
        private FarmScene cabin;
        private readonly HashSet<(string, Position)> reserved = [];
        public FarmScene Scene(string location) => location switch
        {
            "Farm" => default,
            "Cabin" => cabin,
            _ => throw new ArgumentException("Not part of the farm.")
        };

        public bool Blocked(string location, Position tile) =>
            !WarpRequest.InBounds(location, tile) || reserved.Contains((location, tile)) ||
            location == "Farm" && Travel.IsFarmArrival(tile);
        public ReplicaMap<(string Location, Position Tile), WorldObjectState> Objects { get; } = new();
        public ReplicaMap<Guid, BuildingState> Houses { get; } = new();
        public ReplicaMap<(Guid Home, Position Tile), RanchItem> RoomItems { get; } = new();
        public ReplicaMap<Guid, AnimalState> Herd { get; } = new();
        public Dictionary<Guid, Position> Pasture { get; } = [];
        public ReplicaMap<Position, ResourceNode> Grass { get; } = new();
        public ReplicaMap<Position, TreeState> Trees { get; } = new();
        public ReplicaMap<Position, TapperView> Tappers { get; } = new();

        public void Reset(EntryMapSnapshot snapshot)
        {
            Shipping = snapshot.State.WalletMode == WalletMode.Shared ? snapshot.Shipping : ShippingState.Empty;
            ShippingSent = Clock.Sent;
            DayId = snapshot.State.Calendar.DayId;
            Drops.Reset();
            foreach (var drop in snapshot.Drops.Where(LobbyProtocol.VisibleDrop))
                Drops.Remember(Guid.ParseExact(drop.Id, "N"), default, drop.Version, drop);
            cabin = new(FarmScene.BuildingId(snapshot.WorldId, true));
            Houses.Reset();
            Herd.Reset();
            Pasture.Clear();
            foreach (var (id, tile) in snapshot.Pasture) Pasture.Add(id, tile);
            Grass.Reset();
            foreach (var patch in snapshot.Grass) Grass.Remember(patch.Position, default, patch.Version, patch);
            RoomItems.Reset();
            foreach (var item in RanchItem.All(snapshot))
                RoomItems.Remember(item.Key, default, item.Revision(snapshot.State.Calendar), item);
            foreach (var animal in snapshot.Herd) Herd.Remember(animal.Id, default, animal.Version, animal);
            foreach (var house in snapshot.Ranches) Houses.Remember(house.Id, default, house.Version, house);
            reserved.Clear();
            reserved.UnionWith(FarmScene.Reserved(snapshot));
            Chests.Reset();
            foreach (var chest in snapshot.Chests.Where(VisibleChest))
                Chests.Remember((chest.LocationId, chest.Position), default, chest.Version, chest);
            Objects.Reset();
            foreach (var obj in snapshot.Objects.Where(LobbyProtocol.VisibleObject))
                Objects.Remember((obj.LocationId, obj.Position), default, obj.Version, obj);
            InstallForage(snapshot);
            Trees.Reset();
            Tappers.Reset();
            foreach (var tree in snapshot.Trees)
            {
                Trees.Remember(tree.Position, default, tree.Version, tree);
                if (tree.Tap != null)
                    Tappers.Remember(tree.Position, default, tree.Version, TapperView.At(tree, DayId));
            }
        }
    }

    private async Task<bool> RefreshFarmAsync(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        ReleaseNote(session);
        session.Fare = null;
        if (actor.LocationId == "Cabin" || Ranch.IsRoom(actor.LocationId)) return await ReconcileFarmAsync(connection, session, actor);
        var snapshot = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (snapshot == null || !snapshot.Locations.Any(l => l.Id == "Farm" && l.InstanceId == null) ||
            !await ReplaceFarmAsync(connection, session, actor, snapshot, activate: false)) return false;
        return actor.LocationId == "Farm" ||
            ReplaceOutdoorMap(connection, session, snapshot, activate: false);
    }

    // NPCs, forage, room locks and mine drops are fields on the same location
    // root. Bind them to this viewer's clock on every new or replaced baseline.
    private void BindOutdoorRoot(PeerSession session, EntryMapSnapshot maps)
    {
        var clock = session.Outdoors[maps.ResumeLocationId].Clock;
        session.Residents.Reset(maps, clock);
        if (maps.ResumeLocationId == "CommunityCenter") session.Note = new() { Clock = clock };
        if (maps.ResumeLocationId == "Mine") session.EncounterHealth = encounter.Health;
        session.MineClock = clock;
        session.MineTarget = maps.State.MineTargetHealth > 0 ? maps.State.MineTargetPosition : null;
        session.CollisionAt = session.MineTarget != null && session.MineTarget != MineSite.At(maps.ResumeLocationId)?.Target
            ? Environment.TickCount64 + 1200 : 0;
        ResetMineDrops(session, maps);
    }

    private bool ReplaceOutdoorMap(NetConnection connection, PeerSession session, EntryMapSnapshot maps, bool activate)
    {
        if (!SendOutdoorMap(connection, session, maps, activate)) return false;
        BindOutdoorRoot(session, maps);
        return maps.ResumeLocationId != "CommunityCenter" || ReplayNoteOwners(connection, session);
    }

    private async Task<bool> ReplaceFarmAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        EntryMapSnapshot snapshot, bool activate)
    {
        if (!session.Farm.Clock.Replace(tick => Send(connection, activate ?
                LobbyProtocol.ActivateMap(snapshot, tick) : LobbyProtocol.RefreshFarm(snapshot, tick)))) return false;
        session.CancelPendingItems();
        session.Farm.Reset(snapshot);
        InstallRanchRooms(session, snapshot);
        session.Chest = null;
        return !snapshot.Chests.Any(c => c.LockedBy == actor.PlayerId) ||
            await SyncChestsAsync(connection, session, actor);
    }

    // The client keeps the parent Farm root alive while inside its Cabin.
    // Replacing that root then leaves the door pointing at yesterday's map.
    // Reconcile from the current snapshot on both resync and overnight completion.
    private async Task<bool> ReconcileFarmAsync(NetConnection connection, PeerSession session, OnlinePlayer actor)
    {
        var maps = await engine.GetActiveMapsAsync(session.Id, actor.PlayerId);
        if (maps == null) return false;
        var farm = session.Farm;
        if (!SyncRanches(connection, session, maps) || !SyncOrchard(connection, farm, maps)) return false;
        var tiles = maps.Soil.Where(t => t.LocationId == "Farm").ToDictionary(t => t.Position);
        foreach (var (pos, old) in farm.Tiles.Entries.ToArray())
            if (!tiles.ContainsKey(pos)) RemoveSoil(connection, farm, old.State);
        foreach (var tile in tiles.Values) SyncSoil(connection, farm, tile);
        var drops = maps.Drops.Where(LobbyProtocol.VisibleDrop).ToDictionary(d => d.Id);
        foreach (var old in farm.Drops.Entries.Select(e => e.Value.State).ToArray())
            if (!drops.ContainsKey(old.Id)) SyncDrop(connection, farm, old.Id, null);
        foreach (var drop in drops.Values) SyncDrop(connection, farm, drop.Id, drop);
        return SyncSharedBin(connection, farm, maps) && SyncForage(connection, farm, maps) &&
            SyncObjects(connection, farm, maps) &&
            await SyncChestsAsync(connection, session, actor, session.Chest?.Chest.Id, maps);
    }
}
