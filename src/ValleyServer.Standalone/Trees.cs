using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum TreeKind { Oak, Apple }

public sealed record TreeState(Guid Id, string LocationId, Position Position, string SeedId,
    [property: JsonRequired] TreeKind Kind, long PlantedBy, long PlantedDayId,
    [property: JsonRequired] int Stage, int Health, [property: JsonRequired] int Fruit,
    long? LastShakenDayId, long Version)
{
    public const int MatureStage = 3;
    public const int MaxHealth = 3;
    public const int MaxFruit = 3;
    public bool IsMature => Stage == MatureStage;

    internal static readonly ImmutableArray<ItemDefinition> Samples =
    [
        new("apple", "Sample apple", 99),
        new("acorn", "Sample acorn", 99, Tree: TreeKind.Oak),
        new("apple-sapling", "Sample apple sapling", 99, Tree: TreeKind.Apple)
    ];

    internal static string Destination(string location, Position target) =>
        FormattableString.Invariant($"tree:{location}:{target.X}:{target.Y}");

    internal TreeState Advance(Calendar morning, long revision)
    {
        if (!IsMature) return this with { Stage = Stage + 1, Version = revision };
        if (Kind == TreeKind.Apple && morning.Season == 0 && Fruit < MaxFruit)
            return this with { Fruit = Fruit + 1, Version = revision };
        return this;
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
                || t.Stage != Math.Min(MatureStage, day - t.PlantedDayId) || t.Health is < 1 or > MaxHealth
                || t.Fruit is < 0 or > MaxFruit || (t.Fruit > 0 && (t.Kind != TreeKind.Apple
                    || t.Fruit > day - t.PlantedDayId - MatureStage))
                || (t.LastShakenDayId is long shaken && (shaken < t.PlantedDayId + MatureStage || shaken > day
                    || t.Fruit > day - shaken))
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
