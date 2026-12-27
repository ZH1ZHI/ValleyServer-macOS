using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum ResourceNodeKind { Grass, Branch, Rock, Forage, ArtifactSpot }
public sealed record ResourceNode(string LocationId, Position Position, [property: JsonRequired] ResourceNodeKind Kind,
    long CreatedDayId, long Version)
{
    // Older snapshots start at full density. Non-grass resources cannot carry a cut count.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte GrassCuts { get; init; }

    internal static readonly ItemDefinition Fiber = new("fiber", "Sample fiber", 99);
    internal static string Output(ResourceNodeKind kind) => kind switch
    {
        ResourceNodeKind.Forage => "wild-herb",
        ResourceNodeKind.ArtifactSpot => "relic",
        ResourceNodeKind.Grass => Fiber.Id,
        ResourceNodeKind.Branch => "wood",
        ResourceNodeKind.Rock => "stone",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static bool CanPlace(LocationDefinition land, Position target, ResourceNodeKind kind) =>
        kind is ResourceNodeKind.Forage or ResourceNodeKind.ArtifactSpot
            ? land.Region.HasValue && land.Contains(target) && target.X == Math.Floor(target.X) && target.Y == Math.Floor(target.Y)
                && land.WaterSource != target && !(land.Id == "Town" && target == new Position(2, 3))
            : SoilTile.CanTill(land, target);

    internal bool Expired(LocationDefinition land, Calendar calendar) =>
        Kind == ResourceNodeKind.Forage && land.ForageAt(Position).Season is int season &&
        (season != calendar.Season || CreatedDayId < calendar.DayId - calendar.Day + 1);

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions,
        Dictionary<string, LocationDefinition> locations, HashSet<(string, Position)> occupied)
    {
        var nodes = world.Entities!.Resources;
        if (world.SchemaVersion < 29)
        {
            if (!nodes.IsDefaultOrEmpty) throw new InvalidDataException("Unexpected legacy resources.");
            return;
        }
        if (nodes.IsDefault) throw new InvalidDataException("Missing resource nodes.");
        foreach (var node in nodes)
            if (node is null || string.IsNullOrWhiteSpace(node.LocationId) || !locations.TryGetValue(node.LocationId, out var land)
                || !CanPlace(land, node.Position, node.Kind) || !occupied.Add((node.LocationId, node.Position))
                || (world.SchemaVersion < 30 && node.Kind is ResourceNodeKind.Forage or ResourceNodeKind.ArtifactSpot)
                || node.GrassCuts > (node.Kind == ResourceNodeKind.Grass ? 3 : 0)
                || !Enum.IsDefined(node.Kind) || node.CreatedDayId < 1 || node.CreatedDayId > world.Calendar.DayId
                || node.Version < 1 || node.Version > world.Revision || node.Expired(land, world.Calendar)
                || !definitions.TryGetValue(Output(node.Kind), out var item) || !InventoryModel.SupportsResource(item, 1))
                throw new InvalidDataException("Invalid terrain resource.");
    }
}

// Host rules seed the first grass patch and place debris. Subsequent growth runs at dawn.
public readonly record struct GrassStroke(Position Tile, long Version, byte Remaining);
public sealed record TrimPasture(Guid SessionId, long ExpectedMovementEpoch, long ExpectedBackpackVersion,
    ImmutableArray<GrassStroke> Patches) : AwakePlayerCommand(SessionId)
{
    public ImmutableArray<FarmTarget> Harvests { get; init; } = [];
    public int VisibleSlots { get; init; }
}
public sealed record GrassTrimmed(long PlayerId, Guid ToolId, ImmutableArray<GrassStroke> Patches) : ServerEvent;
public sealed record PlantGrassStarter(Guid SessionId, Position Target, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record SpreadGrass(string LocationId, Position Target, long ExpectedWorldRevision);
public sealed record GenerateDebris(string LocationId, Position Target, ResourceNodeKind Kind, long ExpectedWorldRevision);
public sealed record CutGrass(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch, long ExpectedNodeVersion)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);
public sealed record BreakResourceNode(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch, long ExpectedNodeVersion)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);
public sealed record GrassSpread(long DayId, ImmutableArray<ResourceNode> Added) : ServerEvent;
public sealed record GrassCut(long PlayerId, Guid ToolId, ResourceNode Node, string DropId) : ServerEvent;
public sealed record DebrisGenerated(ResourceNode Node) : ServerEvent;
public sealed record ResourceNodeDepleted(long PlayerId, Guid ToolId, ResourceNode Node, string DropId) : ServerEvent;
