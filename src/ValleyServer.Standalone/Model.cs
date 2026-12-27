using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// Internal model only. IDs, coordinates and revisions are not Stardew wire formats.
public readonly record struct Position(double X, double Y)
{
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);
}
public enum SessionPhase { Lobby, Active, Closed, Reserved }
public enum WorldPhase { Running, TransitionPending, Stopping }
public enum ResultKind { Applied, NoChange, Rejected }
public enum ErrorCode { None, InvalidSession, InvalidPhase, RoleUnavailable, CapacityExceeded,
    InvalidLocation, StaleUpdate, InvalidPayload, StorageFailed, ServerStopping,
    InvalidContainer, OutOfReach, ContainerBusy, AccessDenied, StaleInventory, InvalidSlot,
    InsufficientItems, IncompatibleStack, InventoryFull, StaleEntity, PositionBlocked, ContainerNotEmpty, NotPlaceable, InvalidDrop, InvalidObject, ResourceBusy, LocationBusy, InsufficientStamina, InvalidBuff, BuffAlreadyActive, InvalidRecipe, RecipeNotLearned, NotEdible, InvalidTool, ToolBroken, InsufficientToolCharge, InvalidWaterSource,
    InvalidProfession, SkillLevelTooLow, MissingPrerequisite, ProfessionAlreadyChosen, InvalidSoil, AlreadyWatered, AlreadyFertilized, InvalidFertilizer, InvalidSeed, CropPresent, OutOfSeason, InvalidCrop, CropNotMature, InvalidTree, TreeNotMature, InvalidResource, InsufficientFunds, OutOfStock, PurchaseLimit }
public sealed record CommandResult(ResultKind Kind, ErrorCode Error = ErrorCode.None, string? Detail = null);
public sealed record Calendar(int Year, int Season, int Day, int TimeOfDay)
{
    // Each playable day spans 120 ten-minute advances, from 06:00 to 26:00.
    public long DayId => ((Year - 1L) * 4 + Season) * 28 + Day;
    public Calendar NextMorning() => Day < 28 ? new(Year, Season, Day + 1, 600)
        : Season < 3 ? new(Year, Season + 1, 1, 600) : new(checked(Year + 1), 0, 1, 600);
    internal long Step => (DayId - 1) * 120
        + (TimeOfDay / 100 * 60 + TimeOfDay % 100 - 360) / 10;
}
public sealed record LocationDefinition(string Id, int Width, int Height, bool AlwaysActive, Guid? InstanceId = null, Position? WaterSource = null,
    WeatherRegion? Region = null)
{
    // An explicit two-tile bin is optional. Worlds without one retain their original shipping counter.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Position? ShippingBin { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<ForageSite> ForageSites { get; init; }

    internal ForageSite ForageAt(Position tile) =>
        (!ForageSites.IsDefaultOrEmpty ? ForageSites.FirstOrDefault(site => site.Tile == tile) : null)
        ?? new(tile, new(ResourceNode.Output(ResourceNodeKind.Forage), 1));

    internal IEnumerable<Position> BinTiles()
    {
        if (ShippingBin is not { } bin) yield break;
        yield return bin;
        yield return bin with { X = bin.X + 1 };
    }

    public RoomStyle? Style { get; init; }
    public Guid? BuildingId { get; init; }
    internal static bool ValidDynamicId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 128
        && !id.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));
    public bool Contains(Position p) => p.IsFinite && p.X >= 0 && p.Y >= 0 && p.X < Width && p.Y < Height;
}
public sealed record PlayerRecord(long Id, string Name, string HomeLocationId, string ResumeLocationId,
    Position ResumePosition, int Facing, PlayerVitals? Vitals = null)
{
    public PlayerAccess Access { get; init; } = null!;
    public HarborStory? Story { get; init; }
    public MinigameRecord Arcade { get; init; } = new();
    public DiscoveryState Discoveries { get; init; } = new();
    public ImmutableSortedSet<Milestone> Achievements { get; init; } = ImmutableSortedSet<Milestone>.Empty;
    public int MasteryExperience => Skills.Values.Sum(s => DiscoveryState.MasteryPoints(s.Experience));
    public int TrinketPower => Equipment?.Values.Count(item => item?.Instance?.Rune == RuneKind.Spark) ?? 0;
    public LostItem? Lost { get; init; }
    public ImmutableArray<FamilyChild> Children { get; init; } = [];
    public ImmutableArray<MailState> Mail { get; init; } = [];
    public ImmutableArray<ObjectiveState> Quests { get; init; } = [];
    public MineProgress Mine { get; init; } = MineProgress.Empty;
    public PetState? Pet { get; init; }
    public HorseState? Horse { get; init; }
    public long ProfileVersion { get; init; }
    public int ColorRgb { get; init; }
    public ToolUpgradeOrder? Upgrade { get; init; }
    public DailySearches? Searches { get; init; }
    public PassoutState? Passout { get; init; }
    public Position? BedPosition { get; init; }
    public ImmutableDictionary<string, WorldFlagState> PersonalFlags { get; init; } = null!;
    public PlayerActivity Activity { get; init; } = PlayerActivity.Empty;
    public ImmutableSortedDictionary<SkillKind, SkillProgress> Skills { get; init; } = ImmutableSortedDictionary<SkillKind, SkillProgress>.Empty;
    public ImmutableSortedDictionary<SkillKind, ProfessionState> Professions { get; init; } = ImmutableSortedDictionary<SkillKind, ProfessionState>.Empty;
    public ImmutableArray<string> KnownRecipes { get; init; } = [];
    public ImmutableDictionary<EquipmentSlot, ItemStack> Equipment { get; init; } = ImmutableDictionary<EquipmentSlot, ItemStack>.Empty;
}
public sealed record OnlinePlayer(long PlayerId, Guid SessionId, string LocationId, Position Position,
    int Facing, long MovementEpoch, long LastMovementSequence)
{
    // The LAN position is 32px left and 16px above the standing pixel.
    public Position StandingTile() => new(Math.Floor(Position.X + .5), Math.Floor(Position.Y + .25));

    public MinigameRun? Minigame { get; init; }
    public Guid? ReadyFestival { get; init; }
    public DialogueContext? Dialogue { get; init; }
    public FishingAttempt? Fishing { get; init; }
    public Guid? MountId { get; init; }
    public long MountVersion { get; init; }
    public SleepState Sleep { get; init; }
    public long SleepVersion { get; init; }
    public Guid? SleepCheckId { get; init; }
    public ToolPower? Power { get; init; }
    public long PowerVersion { get; init; }
    public long BuffVersion { get; init; }
    public ImmutableSortedDictionary<string, PlayerBuff> Buffs { get; init; } =
        ImmutableSortedDictionary.Create<string, PlayerBuff>(StringComparer.Ordinal);
}
public sealed record SessionView(Guid Id, SessionPhase Phase, long? PlayerId);
public sealed record LocationView(LocationDefinition Definition, ImmutableArray<long> Players, bool IsActive, bool ManuallyActivated);
public sealed record WorldSnapshot(int SchemaVersion, Guid WorldId, long Revision, Calendar Calendar,
    ImmutableArray<PlayerRecord> Players, ImmutableArray<LocationDefinition> Locations, WorldEntities? Entities = null,
    ImmutableList<ItemFlow>? ItemFlows = null)
{
    public long? ViewerId { get; init; }
    public WorldEvents Events { get; init; } = new();
    public ImmutableArray<FestivalState> Festivals { get; init; } = [];
    public IslandState Island { get; init; } = IslandState.Empty;
    public RestorationState Restoration { get; init; } = new();
    public CommunityState Community { get; init; } = CommunityState.Empty;
    public ImmutableArray<Bond> Bonds { get; init; } = [];
    public ImmutableArray<ObjectiveState> Orders { get; init; } = [];
    public DungeonRules Dungeon { get; init; } = new();
    public ImmutableSortedSet<long> RetiredPlayers { get; init; } = ImmutableSortedSet<long>.Empty;
    internal bool WasPlayer(long id) => Players.Any(p => p.Id == id) || RetiredPlayers.Contains(id);
    internal bool IsRetiredBag(string inventoryId) => RetiredPlayers.Any(id => InventoryModel.BackpackId(id) == inventoryId);
    public ShopState Shop { get; init; } = null!;
    public ShippingState Shipping { get; init; } = null!;
    public WalletState Wallet { get; init; } = null!;
    public DailyConditions Conditions { get; init; } = null!;
    public DaySettlement? LastSettlement { get; init; }
    public ImmutableDictionary<string, WorldFlagState> TeamFlags { get; init; } = null!;
}
public sealed record SaveReceipt(Guid SaveId, long Revision);
public sealed record SaveView(Guid? InFlightSaveId, long? SnapshotRevision, long LastSavedRevision, bool Dirty);
public sealed record ServerView(WorldSnapshot World, WorldPhase Phase, long Tick,
    ImmutableArray<OnlinePlayer> OnlinePlayers, ImmutableArray<SessionView> Sessions,
    ImmutableArray<LocationView> Locations, SaveView Save, ImmutableArray<ChestLease> ChestAccess,
    ImmutableArray<ResourceLock> ResourceLocks = default, DayTransitionStatus? Transition = null, ReadyCheck? ReadyCheck = null,
    ImmutableArray<AnimalPresence> AnimalPositions = default, ImmutableArray<DungeonLevel> DungeonLevels = default,
    ImmutableArray<SocialInvitation> Invitations = default);

public sealed record ServerOptions
{
    // Fixed map fixtures supplied by the LAN projection (cabin, greenhouse).
    public ImmutableHashSet<Position> FarmExclusions { get; init; } = [];
    // An older world can be larger than the map displayed by its clients.
    public (int Width, int Height) PastureSize { get; init; } = (int.MaxValue, int.MaxValue);
    internal bool InPasture(Position tile) => tile.X >= 0 && tile.Y >= 0 &&
        tile.X < PastureSize.Width && tile.Y < PastureSize.Height && !FarmExclusions.Contains(tile);
    public int MaxFarmGrass { get; init; } = int.MaxValue;
    public bool ReusableFarmTools { get; init; }
    public int MaxWorldDrops { get; init; } = 4096;
    public int MaxPlayers { get; init; } = 4;
    // A fixed LAN roster derives its actual connection limit from the loaded save.
    public bool UseRosterCapacity { get; init; }
    public TimeSpan TimePerTenMinutes { get; init; } = TimeSpan.FromSeconds(7);
    public TimeSpan MaxElapsedPerInput { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxTimeStepsPerInput { get; init; } = 100;
    public int JournalCapacity { get; init; } = 4096;
    public int PresentationHistoryCapacity { get; init; } = 512;
    public int OutboundCapacity { get; init; } = 256;
    public void Validate()
    {
        if (PastureSize.Width < 1 || PastureSize.Height < 1 || MaxFarmGrass < 1
            || MaxWorldDrops < 1 || MaxPlayers < 1 || TimePerTenMinutes <= TimeSpan.Zero || MaxElapsedPerInput <= TimeSpan.Zero
            || MaxTimeStepsPerInput < 1 || JournalCapacity < 1 || PresentationHistoryCapacity < 1 || OutboundCapacity < 1)
            throw new ArgumentOutOfRangeException(nameof(ServerOptions));
    }
}

public static class InitialWorld
{
    public const int CurrentSchema = 56;
    public const int MaxInitialPlayers = 8;
    internal static readonly Position FarmWater = new(2, 3);
    // Synthetic fixtures: these locations do not represent original game maps.
    public static WorldSnapshot Create(Calendar? date = null, int playerCount = 2)
    {
        if (playerCount is < 1 or > MaxInitialPlayers) throw new ArgumentOutOfRangeException(nameof(playerCount));
        var players = Enumerable.Range(1, playerCount).Select(id => PlayerRoster.New(id,
            id == 1 ? "Farmhand" : $"Farmhand {id}", "Cabin", new(id + 1, 2))).ToImmutableArray();
        var world = new WorldSnapshot(CurrentSchema, Guid.NewGuid(), 0, date ?? new(1, 0, 1, 600),
        players,
        [new("Farm", 100, 100, true, WaterSource: FarmWater, Region: WeatherRegion.Farm),
         new("Cabin", 16, 16, true), new("Town", 100, 100, false, Region: WeatherRegion.Town)]);
        return world with { Entities = InventoryModel.Starter(world.Players), ItemFlows = [],
            Shop = ShopState.Fresh(world.Calendar.DayId), Shipping = ShippingState.Empty, Wallet = WalletState.Empty,
            Conditions = DailyConditions.Create(world.WorldId, world.Calendar.DayId),
            TeamFlags = ImmutableDictionary<string, WorldFlagState>.Empty };
    }

    public static void Validate(WorldSnapshot world)
    {
        if (world.ViewerId.HasValue || world.SchemaVersion is < 1 or > CurrentSchema || world.WorldId == Guid.Empty || world.Revision < 0
            || !WorldFlagState.ValidMap(world.TeamFlags, world)
            || world.Players.IsDefault || world.Locations.IsDefault || world.Calendar is null)
            throw new InvalidDataException("Invalid world snapshot header.");
        var calendar = world.Calendar;
        if (calendar.Year < 1 || calendar.Season is < 0 or > 3 || calendar.Day is < 1 or > 28
            || calendar.TimeOfDay is < 600 or > 2600 || calendar.TimeOfDay % 100 >= 60
            || calendar.TimeOfDay % 10 != 0)
            throw new InvalidDataException("Invalid calendar.");
        if (world.SchemaVersion >= 22 && (world.Conditions is null || !world.Conditions.IsValid(calendar.DayId, world.Revision)))
            throw new InvalidDataException("Invalid daily weather or luck.");
        if (world.LastSettlement is { } settlement && (world.SchemaVersion < 20 || settlement.TransitionId == Guid.Empty
            || settlement.DayId < 1 || settlement.DayId != calendar.DayId - 1
            || (settlement.ClosingConditions is { } closing && (world.SchemaVersion < 22
                || !closing.IsValid(settlement.DayId, settlement.ClosingRevision)
                || world.Conditions.Regions.Any(pair => pair.Value.Today.Version == 0
                    && pair.Value.Today.Kind != closing.Regions[pair.Key].Forecast.Kind)))
            || settlement.ClosingRevision < 0 || settlement.ClosingRevision >= world.Revision))
            throw new InvalidDataException("Invalid last day settlement.");
        var locations = new Dictionary<string, LocationDefinition>(StringComparer.Ordinal);
        var instances = new HashSet<Guid>();
        foreach (var location in world.Locations)
            if (location is null || (world.SchemaVersion < 37 && location.BuildingId.HasValue) || (world.SchemaVersion < 38 && location.Style != null) || string.IsNullOrWhiteSpace(location.Id) || location.Width < 1
                || (location.InstanceId is Guid instance && (world.SchemaVersion < 10 || instance == Guid.Empty
                    || !instances.Add(instance) || location.AlwaysActive || !LocationDefinition.ValidDynamicId(location.Id)))
                || (location.Region is { } region && !Enum.IsDefined(region))
                || location.ShippingBin.HasValue && (location.Id != "Farm" || location.InstanceId != null ||
                    location.BuildingId != null || location.BinTiles().Any(p => !location.Contains(p) ||
                        p.X != Math.Floor(p.X) || p.Y != Math.Floor(p.Y) || p == location.WaterSource))
                || (location.WaterSource is Position water && (!location.Contains(water)
                    || water.X != Math.Floor(water.X) || water.Y != Math.Floor(water.Y)))
                || location.Height < 1 || !locations.TryAdd(location.Id, location))
                throw new InvalidDataException("Invalid or duplicate location.");
        var incidents = new HashSet<Guid>();
        var ids = new HashSet<long>();
        foreach (var player in world.Players)
            if (player is null || (player.Access == null ? world.SchemaVersion >= 56 : !player.Access.Valid(world))
                || (world.SchemaVersion < 45 && player.Lost != null) || (world.SchemaVersion < 41 && (player.Pet != null || player.Horse != null)) || player.Id <= 0 || !ids.Add(player.Id) || string.IsNullOrWhiteSpace(player.Name)
                || !WorldFlagState.ValidMap(player.PersonalFlags, world)
                || player.Skills is null || (world.SchemaVersion >= 16 && player.Skills.Count != SkillProgress.InitialSkills.Count)
                || player.Skills.Any(kv => !Enum.IsDefined(kv.Key) || kv.Value is null || !kv.Value.IsValid()
                    || (world.SchemaVersion < 16 && kv.Value != SkillProgress.Initial))
                || !Professions.Valid(player, world.SchemaVersion)
                || player.KnownRecipes.IsDefault || (world.SchemaVersion < 13 && !player.KnownRecipes.IsEmpty)
                || (world.SchemaVersion >= 11 && player.Vitals is null)
                || (player.Vitals is not null && !player.Vitals.IsValid())
                || (world.SchemaVersion >= 23 && player.Vitals!.Health == 0 && player.Passout?.Reason != PassoutReason.HealthDepleted)
                || (player.Passout is { } incident && (world.SchemaVersion < 23 || !incidents.Add(incident.Id)
                    || !incident.Valid(player, calendar)))
                || !locations.TryGetValue(player.HomeLocationId, out var home)
                || (world.SchemaVersion >= 21 && player.BedPosition is null)
                || (player.BedPosition is Position bed && (!home.Contains(bed) || bed.X != Math.Floor(bed.X) || bed.Y != Math.Floor(bed.Y)))
                || !locations.TryGetValue(player.ResumeLocationId, out var location)
                || !location.Contains(player.ResumePosition) || player.Facing is < 0 or > 3)
                throw new InvalidDataException("Invalid player or location reference.");
        PlayerRoster.Validate(world, ids);
        WalletState.Validate(world, ids);
        if (world.SchemaVersion >= 2) InventoryModel.Validate(world);
        else if (world.Entities is not null || world.ItemFlows is { Count: > 0 }) throw new InvalidDataException("Legacy snapshot cannot contain entity data.");
        RestorationState.Validate(world);
        MineProgress.Validate(world);
        if (world.SchemaVersion >= 19)
            foreach (var (key, flag) in world.TeamFlags)
            {
                MineSite.FromKey(key)?.Health(world);
                MineSite.ForVeinKey(key)?.Depleted(world.Calendar.DayId, flag);
            }
    }
}
