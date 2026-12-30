using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum BuildingKind { House, Barn, Stable, Pond, Coop, LivestockBarn, Well }
public sealed record BuildingPlan(BuildingKind Kind, int Width, int Height, int Price, bool Interior)
{
    public static readonly ImmutableArray<BuildingPlan> Plans =
    [
        new(BuildingKind.House, 3, 2, 200, true), new(BuildingKind.Barn, 3, 2, 180, true),
        new(BuildingKind.Stable, 2, 2, 120, false), new(BuildingKind.Pond, 2, 2, 100, false),
        new(BuildingKind.Coop, 6, 3, 4000, true), new(BuildingKind.LivestockBarn, 7, 4, 6000, true),
        new(BuildingKind.Well, 3, 3, 1000, false)
    ];
    public static BuildingPlan For(BuildingKind kind) => Plans[(int)kind];
}

public sealed record ConstructionOrder(long StartedDayId, long Paid, int DaysLeft);
public sealed record BuildingState(Guid Id, BuildingKind Kind, Position Origin, int Level,
    [property: JsonRequired] long Version, ConstructionOrder? Project, int? ColorRgb = null)
{
    public FishPondState? Pond { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IncubatingEgg? Incubator { get; init; }
    public bool AnimalDoorOpen { get; init; }
    [JsonIgnore] public BuildingPlan Plan => BuildingPlan.For(Kind);
    [JsonIgnore] public bool IsRanch => Ranch.IsHouse(Kind);
    [JsonIgnore] public int MaxLevel => IsRanch ? 3 : Kind == BuildingKind.Well ? 1 : 2;
    [JsonIgnore] public bool SuppliesWater => Kind == BuildingKind.Well && Level == 1 && Project == null;
    [JsonIgnore] public int Capacity => IsRanch ? Level * 4 : Kind == BuildingKind.Barn ? Level * 2 : 0;
    public Position Entrance => new(Origin.X + (IsRanch ? 1 : Plan.Width / 2), Origin.Y + Plan.Height);
    public string? RoomId => Plan.Interior && Level > 0 ? RoomKey(Id) : null;
    internal static string RoomKey(Guid id) => $"room-{id:N}";
    internal LocationDefinition Room()
    {
        var (width, height) = IsRanch ? Ranch.RoomSize(Kind, Level) : (8, 8);
        return new(RoomId!, width, height, false, Id) { BuildingId = Id };
    }

    // The front landing is reserved for access and remains walkable.
    public IEnumerable<Position> Site()
    {
        for (int y = 0; y < Plan.Height; y++)
            for (int x = 0; x < Plan.Width; x++) yield return new(Origin.X + x, Origin.Y + y);
        if (Kind != BuildingKind.Well) yield return Entrance;
    }
    internal static bool Suitable(LocationDefinition farm, Position p) =>
        farm.Contains(p) && p.X == Math.Floor(p.X) && p.Y == Math.Floor(p.Y)
        && p != farm.WaterSource && (farm.ShippingBin.HasValue ? !farm.BinTiles().Contains(p) : p != ServerEngine.ShippingBin);

    internal static void Validate(WorldSnapshot world, Dictionary<string, LocationDefinition> locations,
        HashSet<(string, Position)> occupied)
    {
        var buildings = world.Entities!.Buildings;
        if (buildings.IsDefault || (world.SchemaVersion < 37 && !buildings.IsEmpty))
            throw new InvalidDataException("Invalid building collection.");
        var ids = new HashSet<Guid>();
        foreach (var b in buildings)
        {
            if (b == null || b.Id == Guid.Empty || !ids.Add(b.Id) || !Enum.IsDefined(b.Kind)
                || b.Level < 0 || b.Level > b.MaxLevel || b.Version < 0 || b.Version > world.Revision || b.ColorRgb is < 0 or > 0xFFFFFF
                || !locations.TryGetValue("Farm", out var farm)
                || b.Site().Any(p => !Suitable(farm, p) || !occupied.Add(("Farm", p))))
                throw new InvalidDataException("Invalid building site.");
            if (world.Players.Any(p => p.ResumeLocationId == "Farm" && b.Site().Any(tile => tile != b.Entrance
                && tile == new Position(Math.Floor(p.ResumePosition.X), Math.Floor(p.ResumePosition.Y)))))
                throw new InvalidDataException("Player inside a building footprint.");
            if (b.Project is { } project)
            {
                var cost = Ranch.Next(b.Kind, b.Level);
                int duration = cost?.Nights ?? (b.Level == 0 ? 2 : 1);
                if (b.Level == b.MaxLevel || project.Paid != (cost?.Gold ?? b.Plan.Price * (b.Level + 1))
                    || project.StartedDayId < 1 || project.StartedDayId > world.Calendar.DayId
                    || project.DaysLeft < 1 || project.StartedDayId + duration != world.Calendar.DayId + project.DaysLeft)
                    throw new InvalidDataException("Invalid construction deadline.");
            }
            else if (b.Level == 0) throw new InvalidDataException("Unfinished building without construction.");
            if (b.RoomId is { } room)
            {
                if (!locations.TryGetValue(room, out var interior) || interior != (b.Room() with { Style = interior.Style, Width = interior.Style?.Renovated == true ? 12 : b.Room().Width })
                    || world.Players.Any(p => p.HomeLocationId == room && b.Kind != BuildingKind.House)
                    || world.Players.Count(p => p.HomeLocationId == room) > 1)
                    throw new InvalidDataException("Invalid building interior.");
            }
            else if (locations.ContainsKey(RoomKey(b.Id)) || world.Locations.Any(l => l.InstanceId == b.Id))
                throw new InvalidDataException("Unexpected building interior.");
        }
        if (world.Locations.Any(l => l.BuildingId is Guid id && !buildings.Any(b => b.Id == id && b.RoomId == l.Id)))
            throw new InvalidDataException("Orphaned building interior.");
    }

    internal static WorldSnapshot Advance(WorldSnapshot world, Guid _)
    {
        var entities = world.Entities!;
        if (!entities.Buildings.Any(b => b.Project != null)) return world;
        var rooms = world.Locations.ToBuilder();
        var next = entities.Buildings.Select(b =>
        {
            if (b.Project is not { } order) return b;
            if (order.DaysLeft > 1) return b with
            {
                Project = order with { DaysLeft = order.DaysLeft - 1 }, Version = b.Version + 1
            };
            var completed = b with { Level = b.Level + 1, Version = b.Version + 1, Project = null };
            if (b.Level == 0 && completed.RoomId != null) rooms.Add(completed.Room());
            else if (completed.IsRanch)
            {
                var old = rooms.Single(r => r.Id == completed.RoomId);
                rooms[rooms.IndexOf(old)] = completed.Room();
            }
            return completed;
        }).ToImmutableArray();
        return world with { Locations = rooms.OrderBy(l => l.Id, StringComparer.Ordinal).ToImmutableArray(),
            Entities = entities with { Buildings = next } };
    }
}

public sealed record StartBuildingConstruction(Guid SessionId, BuildingKind Kind, Position Origin, long ExpectedMovementEpoch,
    long ExpectedWalletVersion) : AwakePlayerCommand(SessionId)
{
    public long? ExpectedBackpackVersion { get; init; }
    public int VisibleSlots { get; init; } = int.MaxValue;
}
public abstract record BuildingCommand(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch)
    : AwakePlayerCommand(SessionId);
public sealed record UpgradeBuilding(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    long ExpectedWalletVersion) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch)
{
    public long? ExpectedBackpackVersion { get; init; }
    public int VisibleSlots { get; init; } = int.MaxValue;
}
public sealed record MoveBuilding(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    Position Origin) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record DemolishBuilding(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch)
    : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);
public sealed record ChangeBuildingAppearance(Guid SessionId, Guid BuildingId, long ExpectedVersion, long ExpectedMovementEpoch,
    int? ColorRgb) : BuildingCommand(SessionId, BuildingId, ExpectedVersion, ExpectedMovementEpoch);

public sealed record BuildingChange(BuildingState Before, BuildingState After);
public sealed record BuildingConstructionStarted(long PlayerId, BuildingState Building, long WalletVersion) : ServerEvent;
public sealed record BuildingConstructionAdvanced(BuildingChange Change) : ServerEvent;
public sealed record BuildingConstructionCompleted(BuildingChange Change) : ServerEvent;
public sealed record BuildingUpgradeStarted(long PlayerId, BuildingChange Change, long WalletVersion) : ServerEvent;
public sealed record BuildingUpgradeCompleted(BuildingChange Change) : ServerEvent;
public sealed record BuildingMoved(long PlayerId, BuildingChange Change) : ServerEvent;
public sealed record BuildingDemolished(long PlayerId, BuildingState Building) : ServerEvent;
public sealed record BuildingAppearanceChanged(long PlayerId, BuildingChange Change) : ServerEvent;
