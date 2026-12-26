using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// Sites belong to the world definition. A live resource occupies the tile until
// collected. An empty site is buildable and does not by itself reserve space.
public sealed record ForageSite(Position Tile, ItemStack Reward)
{
    // A missing season is a permanent site, including sites in older saves.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Season { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ForagingExperience { get; init; }

    public bool ActiveIn(int season) => Season == null || Season == season;

    internal static bool ValidReward(ItemDefinition definition, ItemStack reward, bool seasonal = false) =>
        reward.Instance == null && (reward.Quality == ItemQuality.Normal ||
            seasonal && definition.Crop == null && Enum.IsDefined(reward.Quality)) &&
        reward.Quantity > 0 && reward.Quantity <= definition.MaxStack &&
        (InventoryModel.SupportsResource(definition, reward.Quantity) || definition.Crop != null || definition.Tree == TreeKind.Wild);

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        foreach (var location in world.Locations)
        {
            if (location.ForageSites.IsDefaultOrEmpty) continue;
            if (world.SchemaVersion < 30 || location.InstanceId != null || location.BuildingId != null ||
                location.ForageSites.Length > 256) throw new InvalidDataException("Invalid forage sites.");
            var seen = new HashSet<Position>();
            foreach (var site in location.ForageSites)
                if (site?.Reward == null || site.Season is < 0 or > 3 ||
                    site.ForagingExperience < 0 || site.ForagingExperience > SkillProgress.Thresholds[^1] ||
                    !seen.Add(site.Tile) || location.BinTiles().Contains(site.Tile) ||
                    !ResourceNode.CanPlace(location, site.Tile, ResourceNodeKind.Forage) ||
                    string.IsNullOrWhiteSpace(site.Reward.DefinitionId) ||
                    !definitions.TryGetValue(site.Reward.DefinitionId, out var item) ||
                    !ValidReward(item, site.Reward, site.Season.HasValue))
                    throw new InvalidDataException("Invalid forage site or reward.");
        }
    }
}

public sealed record DailySearches(long DayId, Guid? GarbageGrantId = null, Guid? PanningGrantId = null)
{
    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("wild-herb", "Sample wild herb", 99), new("relic", "Sample relic", 99), new("ore", "Sample ore", 99)
    ];

    internal static string Source(bool pan, long day) => FormattableString.Invariant($"search:{(pan ? "pan" : "trash")}:{day}");

    internal static void Validate(WorldSnapshot world)
    {
        var pending = new Dictionary<Guid, (long PlayerId, bool Pan)>();
        foreach (var player in world.Players)
        {
            if (player.Searches is not { } searches) continue;
            if (world.SchemaVersion < 30 || searches.DayId != world.Calendar.DayId
                || (searches.GarbageGrantId is null && searches.PanningGrantId is null)
                || (searches.GarbageGrantId is Guid g && !pending.TryAdd(g, (player.Id, false)))
                || (searches.PanningGrantId is Guid p && !pending.TryAdd(p, (player.Id, true))))
                throw new InvalidDataException("Invalid search record.");
        }
        if (world.SchemaVersion < 30) return;
        foreach (var flow in world.ItemFlows!)
        {
            if (!pending.Remove(flow.OperationId, out var expected)) continue;
            if (flow.Kind != ItemFlowKind.Grant || flow.RuleReference != Source(expected.Pan, world.Calendar.DayId)
                || flow.Change.InventoryId != InventoryModel.BackpackId(expected.PlayerId)
                || flow.Item.DefinitionId != (expected.Pan ? "ore" : "wood") || flow.Item.Quantity != 1)
                throw new InvalidDataException("Mismatched search reward.");
        }
        if (pending.Count > 0) throw new InvalidDataException("Missing search reward.");
    }
}

public sealed record GenerateForage(string LocationId, Position Target, ResourceNodeKind Kind, long ExpectedWorldRevision);
public abstract record GatherCommand(Guid SessionId, Position Target, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record CollectForage(Guid SessionId, Position Target, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedNodeVersion)
    : GatherCommand(SessionId, Target, TargetSlot, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record SearchGarbageCan(Guid SessionId, Position Target, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedDayId)
    : GatherCommand(SessionId, Target, TargetSlot, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record PanForResources(Guid SessionId, Position Target, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedDayId)
    : GatherCommand(SessionId, Target, TargetSlot, ExpectedBackpackVersion, ExpectedMovementEpoch);
public sealed record DigArtifactSpot(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch, long ExpectedNodeVersion)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);

public sealed record ForageSpawned(ResourceNode Node) : ServerEvent;
public sealed record ForageExpired(ResourceNode Node) : ServerEvent;
public sealed record ForageCollected(long PlayerId, ResourceNode Node, ItemStack Item, Guid GrantId) : ServerEvent;
public sealed record ArtifactSpotDug(long PlayerId, Guid ToolId, ResourceNode Node, string DropId) : ServerEvent;
public sealed record GarbageCanSearched(long PlayerId, string LocationId, Position Target, DailySearches Searches, ItemStack Item) : ServerEvent;
public sealed record PanningCompleted(long PlayerId, string LocationId, Position Target, DailySearches Searches, ItemStack Item) : ServerEvent;
