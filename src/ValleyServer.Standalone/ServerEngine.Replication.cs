using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record MapChest(string LocationId, Position Position, int? ColorRgb,
    string Id = "", long Version = 0, long? LockedBy = null)
{
    public static MapChest From(ChestState chest, long? owner = null) =>
        new(chest.LocationId, chest.Position, chest.ColorRgb, chest.Id, chest.Version, owner);
}
public sealed record FarmMember(long Id, string Name, string Home);
public sealed record EntryWorldState(Calendar Calendar, int PlayerLimit, long PlayerId, Position ResumePosition,
    long Gold, WalletMode WalletMode,
    DailyConditions Conditions, DungeonDifficulty Difficulty, int Walnuts, int WalnutsFound, int Health = 100, int MaxHealth = 100)
{
    public ImmutableArray<CartSelection> Cart { get; init; } = [];
    public ImmutableArray<string> PurchasedRanchTools { get; init; } = [];
    public RestorationState Restoration { get; init; } = new();
    public bool CenterIntroduced { get; init; }
    public int DeepestMineFloor { get; init; }
    public int? MineTargetHealth { get; init; }
    public Position? MineTargetPosition { get; init; }
}
public sealed record MapForage(ResourceNode Node, ItemStack Reward)
{
    public MineVein? Vein { get; init; }
}

public sealed record EntryMapSnapshot(Guid WorldId, long Revision, string ResumeLocationId,
    ImmutableArray<LocationDefinition> Locations, ImmutableArray<SoilTile> Soil, ImmutableArray<MapChest> Chests, EntryWorldState State)
{
    public long WalletVersion { get; init; }
    public ImmutableArray<AnimalState> Herd { get; init; } = [];
    public ImmutableDictionary<Guid, Position> Pasture { get; init; } = ImmutableDictionary<Guid, Position>.Empty;
    public ImmutableArray<ResourceNode> Grass { get; init; } = [];
    public ImmutableArray<BuildingState> Ranches { get; init; } = [];
    public ImmutableArray<FarmMember> Members { get; init; } = [];
    public ShippingState Shipping { get; init; } = ShippingState.Empty;
    public ImmutableArray<Position> CabinBeds { get; init; } = [];
    public ImmutableArray<WorldDropState> Drops { get; init; } = [];
    public ImmutableArray<WorldObjectState> Objects { get; init; } = [];
    public ImmutableArray<TreeState> Trees { get; init; } = [];
    public ImmutableArray<MapForage> Forage { get; init; } = [];
    public ImmutableArray<LocationDefinition> StaticLocations { get; init; } = [];
}

// Read only the bound player's state. Never send this view with a roster or a peer introduction.
public sealed record PrivatePlayerState(long PlayerId, InventoryState Backpack, PlayerVitals Vitals,
    ImmutableSortedDictionary<SkillKind, SkillProgress> Skills, ImmutableDictionary<EquipmentSlot, ItemStack> Equipment,
    WalletMode WalletMode, long Gold)
{
    public long WalletRevision { get; init; }
    public ToolUpgradeOrder? Upgrade { get; init; }
    public ImmutableArray<JournalEntry> Journal { get; init; } = [];
    public Letter? Inbox { get; init; }
    public ImmutableArray<CartSelection> Cart { get; init; } = [];
    public ImmutableArray<string> PurchasedRanchTools { get; init; } = [];
    public ImmutableArray<ResidentFriendship> Friendships { get; init; } = [];
    public long DayId { get; init; }
    public int DeepestMineFloor { get; init; }
    public RestorationState Restoration { get; init; } = new();
    public ShippingState? PersonalShipping { get; init; }
    public ImmutableArray<string> KnownRecipes { get; init; } = [];
    public ImmutableDictionary<string, CollectionEntry> Caught { get; init; } =
        ImmutableDictionary<string, CollectionEntry>.Empty;
    public ImmutableDictionary<string, CollectionEntry> Crafted { get; init; } =
        ImmutableDictionary<string, CollectionEntry>.Empty;

    public static PrivatePlayerState FromBaseline(JoinBaseline baseline)
    {
        var world = baseline.World;
        var player = world.Players.Single(p => p.Id == world.ViewerId);
        var bag = world.Entities!.Inventories.Single(b => b.Id == InventoryModel.BackpackId(player.Id));
        return Project(player, bag, world.Wallet, world.Shipping, world.Bonds, world.Calendar.DayId) with
        {
            Journal = JournalEntry.For(player, world.Orders),
            Restoration = world.Restoration, Cart = TravelingCart.Sold(world.WorldId, world.Shop),
            PurchasedRanchTools = world.Shop.RanchToolsFor(player.Id)
        };
    }

    internal static PrivatePlayerState Project(PlayerRecord player, InventoryState bag, WalletState wallet,
        ShippingState shipping, ImmutableArray<Bond> bonds, long day) => new(player.Id, bag, player.Vitals!, player.Skills, player.Equipment, wallet.Mode, wallet.Balance(player.Id))
        {
            DayId = day, WalletRevision = wallet.Version, Upgrade = player.Upgrade,
            Inbox = Letter.Next(player),
            DeepestMineFloor = Math.Max(player.Mine.Deepest, player.Mine.ShaftDepth),
            Friendships = ResidentFriendship.For(player, bonds, day),
            PersonalShipping = wallet.Mode == WalletMode.Separate ? shipping.ForOwner(player.Id) : null,
            KnownRecipes = player.KnownRecipes,
            Caught = player.Activity.Collections.GetValueOrDefault(CollectionKind.Caught)
                ?? ImmutableDictionary<string, CollectionEntry>.Empty,
            Crafted = player.Activity.Collections.GetValueOrDefault(CollectionKind.Crafted)
                ?? ImmutableDictionary<string, CollectionEntry>.Empty
        };
}

public sealed partial class ServerEngine
{
    public Task<PrivatePlayerState?> GetPrivatePlayerStateAsync(Guid sessionId, long playerId) => InvokeAsync(() =>
        TryPlayer(sessionId, out var actor) && actor.PlayerId == playerId
            ? PrivatePlayerState.Project(_players[playerId], _inventories[InventoryModel.BackpackId(playerId)], _wallet,
                _shipping, _bonds, _calendar.DayId) with
                {
                    Journal = JournalEntry.For(_players[playerId], _orders),
                    Restoration = _restoration.For(playerId), Cart = TravelingCart.Sold(_worldId, _shop),
                    PurchasedRanchTools = _shop.RanchToolsFor(playerId)
                }
            : null);


    public Task<ChestInventoryBaseline?> GetOpenChestAsync(Guid sessionId) => InvokeAsync(() =>
    {
        if (!TryPlayer(sessionId, out var actor) ||
            ChestLocks.FirstOrDefault(l => l.SessionId == sessionId) is not { } lease ||
            !_chests.TryGetValue(lease.Resource.Id, out var chest) || !CanReach(actor, chest)) return null;
        return new ChestInventoryBaseline(chest, _inventories[chest.InventoryId], lease.LeaseId);
    });

    public Task<bool> IsPlayerActiveAsync(Guid sessionId, long playerId) =>
        InvokeAsync(() => TryPlayer(sessionId, out var player) && player.PlayerId == playerId);

    // Capture the reserved player's initial scene scope in one turn, before activating them.
    public Task<EntryMapSnapshot?> GetEntryMapsAsync(Guid sessionId, long playerId) => InvokeAsync(() =>
    {
        if (_phase != WorldPhase.Running || !TrySession(sessionId, out var session) ||
            session.Phase != SessionPhase.Reserved || session.PlayerId != playerId) return null;
        return CaptureMaps(_players[playerId]);
    });

    public Task<EntryMapSnapshot?> GetActiveMapsAsync(Guid sessionId, long playerId) => InvokeAsync(() =>
        TryPlayer(sessionId, out var online) && online.PlayerId == playerId
            ? CaptureMaps(Project(online)) : null);

    private EntryMapSnapshot CaptureMaps(PlayerRecord player)
    {
        long playerId = player.Id;
        var site = MineSite.At(player.ResumeLocationId);
        int? health = site?.Health(_calendar.DayId, _teamFlags.GetValueOrDefault(site.Key));
        var locations = _locations.Values.Where(l => l.AlwaysActive || l.Id == player.ResumeLocationId ||
            l.Id == player.HomeLocationId).OrderBy(l => l.Id, StringComparer.Ordinal).ToImmutableArray();
        var ids = locations.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        return new EntryMapSnapshot(_worldId, _revision, player.ResumeLocationId, locations,
            CaptureSoil().Where(tile => ids.Contains(tile.LocationId)).ToImmutableArray(),
            _chests.Values.Where(c => ids.Contains(c.LocationId)).OrderBy(c => c.Id, StringComparer.Ordinal)
                .Select(c => MapChest.From(c, _locks.GetValueOrDefault(new(ResourceKind.Chest, c.Id))?.PlayerId)).ToImmutableArray(),
            new EntryWorldState(_calendar, _options.MaxPlayers, playerId, player.ResumePosition,
                _wallet.Balance(playerId), _wallet.Mode,
                _conditions, _dungeon.Difficulty, _island.Balance, _island.Finds.Count,
                player.Vitals!.Health, player.Vitals.MaxHealth)
                {
                    Restoration = _restoration.For(player.Id),
                    Cart = TravelingCart.Sold(_worldId, _shop),
                    PurchasedRanchTools = _shop.RanchToolsFor(playerId),
                    CenterIntroduced = HasTravelFlag(TravelProgress.Center),
                    DeepestMineFloor = Math.Max(player.Mine.Deepest, player.Mine.ShaftDepth),
                    MineTargetPosition = health > 0 ? MineTargetPosition(site!) : null,
                    MineTargetHealth = health
                })
        {
            WalletVersion = _wallet.Version,
            Herd = _animals.Values.Where(a => a.Stall != null).OrderBy(a => a.HomeId).ThenBy(a => a.Stall).ToImmutableArray(),
            Pasture = _animalPositions.Values.Where(p => p.LocationId == "Farm" && _animals[p.AnimalId].Stall != null)
                .ToImmutableDictionary(p => p.AnimalId, p => p.Position),
            Grass = _resources.Values.Where(n => n.LocationId == "Farm" && n.Kind == ResourceNodeKind.Grass &&
                    _options.InPasture(n.Position))
                .OrderBy(n => n.Position.Y).ThenBy(n => n.Position.X).ToImmutableArray(),
            Ranches = _buildings.Values.Where(b => b.IsRanch || b.Kind == BuildingKind.Well).OrderBy(b => b.Id).ToImmutableArray(),
            Members = _players.Values.OrderBy(p => p.Id).Select(p => new FarmMember(p.Id, p.Name, p.HomeLocationId))
                .ToImmutableArray(),
            Shipping = _wallet.Mode == WalletMode.Shared ? _shipping : _shipping.ForOwner(playerId),
            StaticLocations = _locations.Values.Where(l => l.InstanceId == null && l.BuildingId == null)
                .OrderBy(l => l.Id, StringComparer.Ordinal).ToImmutableArray(),
            Objects = _objects.Values.Where(o => ids.Contains(o.LocationId)).OrderBy(o => o.Id, StringComparer.Ordinal)
                .ToImmutableArray(),
            CabinBeds = _players.Values.Where(p => p.HomeLocationId == "Cabin" && ids.Contains(p.HomeLocationId))
                .OrderBy(p => p.Id).Select(p => p.BedPosition!.Value).ToImmutableArray(),
            Trees = CaptureTrees().Where(t => t.LocationId == "Farm" && t.Kind is TreeKind.Orchard or TreeKind.Wild).ToImmutableArray(),
            Forage = CaptureResources().Where(n => ids.Contains(n.LocationId) && n.Kind == ResourceNodeKind.Forage)
                .Select(n => new MapForage(n, _locations[n.LocationId].ForageAt(n.Position).Reward))
                .Concat(VisibleVeins(player.ResumeLocationId)).ToImmutableArray(),
            Drops = _drops.Values.Where(drop => ids.Contains(drop.LocationId)).OrderBy(d => d.Id, StringComparer.Ordinal).ToImmutableArray()
        };
    }

    private CommandResult AttemptJoin(JoinPlayer command)
    {
        var result = Join(command);
        if (result.Kind == ResultKind.Rejected)
            Emit(new PlayerJoinAborted(command.SessionId, command.PlayerId, _cause, result.Error));
        return result;
    }

    private CommandResult Resync(RequestResync command)
    {
        if (!TryPlayer(command.SessionId, out var p)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (command.LastRevision < 0) return Reject(ErrorCode.InvalidPayload);
        var session = _sessions[p.SessionId];
        if (session.Outbox.Count >= _options.OutboundCapacity) return Reject(ErrorCode.CapacityExceeded);
        // Retain already queued reliable messages. Everything after this baseline belongs to the new view.
        Emit(new ReplicationResyncRequired(session.Id, command.LastRevision, "requested"));
        session.Presentations.Clear();
        SendBaseline(session, p.PlayerId, resync: true);
        return Applied();
    }

    private void SendBaseline(Session session, long viewer, bool resync)
    {
        var baseline = new JoinBaseline(ForViewer(viewer), _online.Values.OrderBy(p => p.PlayerId)
            .Select(p => VisibleActor(p, viewer)).ToImmutableArray(),
            session.Subscriptions.Order(StringComparer.Ordinal).ToImmutableArray(), ChestAccess(),
            _locks.Values.ToImmutableArray(), ActiveLocations(), AnimalPositions(), Levels())
        {
            Invitations = _invitations.Values
                .Where(i => i.RecipientSession == session.Id && i.RecipientId == viewer)
                .Select(i => i.ForRecipient()).ToImmutableArray(),
            ReadyCheck = _readyCheck
        };
        Send(session, baseline);
        Emit(new ReplicationBaselineEstablished(session.Id, viewer, baseline.World.Revision, resync));
    }
}
