using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum TreeKind { Oak, Apple, Orchard, Wild }

public sealed record TreeState(Guid Id, string LocationId, Position Position, string SeedId,
    [property: JsonRequired] TreeKind Kind, long PlantedBy, long PlantedDayId,
    [property: JsonRequired] int Stage, int Health, [property: JsonRequired] int Fruit,
    long? LastShakenDayId, long Version)
{
    public const int MatureStage = 3;
    public const int MaxHealth = 3;
    public const int MaxFruit = 3;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? RipeSince { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TapperState? Tap { get; init; }
    public bool IsMature => Stage == (Kind switch
    {
        TreeKind.Orchard => Orchard.Days, TreeKind.Wild => Woodlot.Mature, _ => MatureStage
    });

    public ItemStack Harvest(long day) => Kind switch
    {
        TreeKind.Orchard => new(Orchard.Seeds[SeedId].ProductId, Fruit, ((day - RipeSince!.Value) / 112) switch
        {
            0 => ItemQuality.Normal, 1 => ItemQuality.Silver, 2 => ItemQuality.Gold, _ => ItemQuality.Iridium
        }),
        TreeKind.Apple => new("apple", Fruit),
        _ => new(SeedId, 1)
    };

    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("apple", "Sample apple", 99),
        new("acorn", "Sample acorn", 99, Tree: TreeKind.Oak),
        new("apple-sapling", "Sample apple sapling", 99, Tree: TreeKind.Apple)
    ];

    internal static string Destination(string location, Position target) =>
        FormattableString.Invariant($"tree:{location}:{target.X}:{target.Y}");

    internal TreeState Advance(Calendar morning, long revision, HashSet<(string, Position)> obstacles)
    {
        if (Kind == TreeKind.Wild)
        {
            if (Tap is { } tap && tap.Remaining(SeedId, morning.DayId - 1) > 0)
                return this with { Version = revision };
            var grown = Woodlot.Grow(this, morning);
            return grown == this ? this : grown with { Version = revision };
        }
        if (Kind == TreeKind.Orchard)
        {
            if (!IsMature && Orchard.Ring(Position).Any(p => obstacles.Contains((LocationId, p)))) return this;
            int stage = Math.Min(Orchard.Days, Stage + 1);
            int count = stage == Orchard.Days && morning.Season == Orchard.Seeds[SeedId].Season
                ? Math.Min(MaxFruit, Fruit + 1) : Fruit;
            if (stage == Stage && count == Fruit) return this;
            return this with { Stage = stage, Version = revision, Fruit = count,
                RipeSince = stage == Orchard.Days ? RipeSince ?? morning.DayId : null };
        }
        if (!IsMature) return this with { Stage = Stage + 1, Version = revision };
        if (Kind == TreeKind.Apple && morning.Season == 0 && Fruit < MaxFruit)
            return this with { Fruit = Fruit + 1, Version = revision };
        return this;
    }

    private bool ValidGrowth(long day)
    {
        if (Kind == TreeKind.Wild)
            return LocationId == "Farm" && RipeSince == null && LastShakenDayId == null && Fruit == 0 &&
                (Stage is >= 0 and <= 3 || Stage == Woodlot.Mature) && (IsMature ? 4 : Stage) <= day - PlantedDayId;
        if (Kind != TreeKind.Orchard)
            return RipeSince == null && Stage == Math.Min(MatureStage, day - PlantedDayId)
                && (Fruit == 0 || Kind == TreeKind.Apple && Fruit <= day - PlantedDayId - MatureStage)
                && (LastShakenDayId is not long last || last >= PlantedDayId + MatureStage && last <= day && Fruit <= day - last);
        if (Stage is < 0 or > Orchard.Days || Stage > day - PlantedDayId) return false;
        if (!IsMature) return Fruit == 0 && RipeSince == null && LastShakenDayId == null;
        if (RipeSince is not long ripe || ripe < PlantedDayId + Orchard.Days || ripe > day ||
            LastShakenDayId is long shaken && (shaken < ripe || shaken > day)) return false;
        // Only the last year is needed to bound uncollected fruit.
        long first = Math.Max(LastShakenDayId + 1 ?? ripe, day - 111);
        int expected = 0;
        for (long d = first; d <= day && expected < MaxFruit; d++)
            if ((d - 1) / 28 % 4 == Orchard.Seeds[SeedId].Season) expected++;
        return Fruit == expected;
    }

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions,
        Dictionary<string, LocationDefinition> locations, HashSet<(string, Position)> occupied)
    {
        var trees = world.Entities!.Trees;
        if (world.SchemaVersion < 28)
        {
            if (!trees.IsDefaultOrEmpty) throw new InvalidDataException("Unexpected legacy trees.");
            return;
        }
        if (trees.IsDefault) throw new InvalidDataException("Missing trees.");
        if (trees.IsEmpty) return;
        var pending = new Dictionary<Guid, TreeState>();
        long day = world.Calendar.DayId;
        foreach (var t in trees)
        {
            if (t is null || t.Id == Guid.Empty || !pending.TryAdd(t.Id, t) || string.IsNullOrWhiteSpace(t.LocationId)
                || !locations.TryGetValue(t.LocationId, out var land) || !SoilTile.CanTill(land, t.Position)
                || !occupied.Add((t.LocationId, t.Position)) || string.IsNullOrWhiteSpace(t.SeedId)
                || !definitions.TryGetValue(t.SeedId, out var seed) || seed.Tree != t.Kind
                || t.PlantedDayId < 1 || t.PlantedDayId > day || !world.WasPlayer(t.PlantedBy)
                || t.Health is < 1 or > MaxHealth || t.Fruit is < 0 or > MaxFruit || !t.ValidGrowth(day)
                || t.Version <= 0 || t.Version > world.Revision)
                throw new InvalidDataException("Invalid tree state.");
        }
        foreach (var flow in world.ItemFlows!)
        {
            if (!pending.Remove(flow.OperationId, out var t)) continue;
            if (flow.Kind != ItemFlowKind.Consume || flow.Item.DefinitionId != t.SeedId || flow.Item.Quantity != 1
                || flow.Change.InventoryId != InventoryModel.BackpackId(t.PlantedBy)
                || flow.RuleReference != Destination(t.LocationId, t.Position) || flow.WorldRevision > t.Version)
                throw new InvalidDataException("Tree consumption mismatch.");
        }
        if (pending.Count != 0) throw new InvalidDataException("Missing tree consumption.");
        TapperState.Validate(world, definitions);
    }
}

public sealed record PlantTree(Guid SessionId, Position Target, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record ShakeTree(Guid SessionId, Position Target, int TargetSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedTreeVersion) : AwakePlayerCommand(SessionId);
public sealed record ChopTree(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch, long ExpectedTreeVersion)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);

public sealed record TreePlanted(long PlayerId, TreeState Tree) : ServerEvent;
public sealed record TreeChange(TreeState Before, TreeState After);
public sealed record TreeGrowthAdvanced(long DayId, ImmutableArray<TreeChange> Changes) : ServerEvent;
public sealed record FruitProduced(long DayId, ImmutableArray<TreeChange> Changes) : ServerEvent;
public sealed record TreeShaken(long PlayerId, TreeChange Change, ItemStack Produce, Guid GrantId) : ServerEvent;
public sealed record FruitHarvested(long PlayerId, Guid TreeId, ItemStack Fruit, Guid GrantId) : ServerEvent;
public sealed record TreeDamaged(long PlayerId, Guid ToolId, TreeChange Change) : ServerEvent;
public sealed record TreeFelled(long PlayerId, Guid ToolId, TreeState Tree, ImmutableArray<string> DropIds) : ServerEvent;
