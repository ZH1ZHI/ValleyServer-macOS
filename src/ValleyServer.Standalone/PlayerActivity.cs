using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum PlayerStat { StepsTaken, QuestsCompleted, MonstersDefeated, ToolsUsed, ItemsCrafted, MealsEaten,
    ItemsHarvested, FishCaught, ItemsShipped, ItemsFound }
public enum CollectionKind { Crafted, Eaten, Harvested, Caught, Shipped, Found }

public sealed record StatCounter(long Value, long Version);
public sealed record CollectionEntry(long Count, ItemQuality BestQuality, long FirstRevision, long LastRevision, long Version)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BestFishSize { get; init; }
}

public sealed record PlayerActivity(ImmutableSortedDictionary<PlayerStat, StatCounter> Stats,
    ImmutableSortedDictionary<CollectionKind, ImmutableDictionary<string, CollectionEntry>> Collections)
{
    public static PlayerActivity Empty { get; } = new(
        ImmutableSortedDictionary<PlayerStat, StatCounter>.Empty,
        ImmutableSortedDictionary<CollectionKind, ImmutableDictionary<string, CollectionEntry>>.Empty);

    private static readonly StatCounter Zero = new(0, 0);
    public static PlayerActivity Initial { get; } = Empty with
    {
        Stats = Enum.GetValues<PlayerStat>().ToImmutableSortedDictionary(stat => stat, _ => Zero)
    };

    public StatCounter Counter(PlayerStat stat) => Stats[stat];
    public CollectionEntry? Entry(CollectionKind category, string itemId) =>
        Collections.GetValueOrDefault(category)?.GetValueOrDefault(itemId);

    internal static PlayerStat TotalFor(CollectionKind category) => category switch
    {
        CollectionKind.Crafted => PlayerStat.ItemsCrafted,
        CollectionKind.Eaten => PlayerStat.MealsEaten,
        CollectionKind.Harvested => PlayerStat.ItemsHarvested,
        CollectionKind.Caught => PlayerStat.FishCaught,
        CollectionKind.Shipped => PlayerStat.ItemsShipped,
        CollectionKind.Found => PlayerStat.ItemsFound,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    internal bool IsValid(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions)
    {
        if (Stats is null || Collections is null) return false;
        if (world.SchemaVersion < 18) return Collections.IsEmpty && (Stats.IsEmpty || Stats.SequenceEqual(Initial.Stats));
        if (Stats.Count != Initial.Stats.Count) return false;
        foreach (var (stat, counter) in Stats)
            if (!Enum.IsDefined(stat) || counter is null || counter.Version < 0 || counter.Version > world.Revision
                || (counter.Version == 0 && counter.Value != 0)
                || counter.Value < counter.Version) return false;
        if (Collections.Keys.Any(k => !Enum.IsDefined(k))) return false;
        foreach (var category in Enum.GetValues<CollectionKind>())
        {
            long total = 0, versions = 0;
            if (Collections.TryGetValue(category, out var entries))
            {
                if (entries is null || entries.IsEmpty) return false;
                foreach (var (id, entry) in entries)
                {
                    if (!definitions.TryGetValue(id, out var definition) || entry is null || !Enum.IsDefined(entry.BestQuality)
                        || (category == CollectionKind.Eaten && definition.Food is null)
                        || entry.BestFishSize != 0 && (category != CollectionKind.Caught ||
                            !FishSpecies.ByItem.TryGetValue(id, out var fish) || !fish.ValidSize(entry.BestFishSize))
                        || entry.Version < 1 || entry.Count < entry.Version || entry.Count > long.MaxValue - total
                        || entry.FirstRevision < 1 || entry.LastRevision > world.Revision
                        || entry.LastRevision < entry.FirstRevision || entry.LastRevision - entry.FirstRevision < entry.Version - 1
                        || (entry.Version == 1 && entry.FirstRevision != entry.LastRevision)) return false;
                    total += entry.Count;
                    versions += entry.Version;
                }
            }
            if (Counter(TotalFor(category)) != new StatCounter(total, versions)) return false;
        }
        return true;
    }
}

// Host-only rule inputs. ExpectedVersion applies to one counter or one category/item pair.
public sealed record IncrementStat(long PlayerId, PlayerStat Stat, long Amount, long ExpectedVersion, string Source);
public sealed record RecordCollectionEntry(long PlayerId, CollectionKind Category, string ItemId,
    long Quantity, ItemQuality Quality, long ExpectedVersion, string Source);

public sealed record StatChanged(long PlayerId, PlayerStat Stat, StatCounter Before, StatCounter After, string Source) : ServerEvent;
public sealed record CollectionEntryRecorded(long PlayerId, CollectionKind Category, string ItemId, ItemQuality Quality,
    CollectionEntry? Before, CollectionEntry After, string Source) : ServerEvent
{
    public bool FirstDiscovery => Before is null;
}
