using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record RanchCost(int Gold, int Wood, int Stone, int Nights);

public static partial class Ranch
{
    private static readonly ImmutableArray<RanchCost> Coops =
        [new(4000, 300, 100, 3), new(10000, 400, 150, 2), new(20000, 500, 200, 2)];
    private static readonly ImmutableArray<RanchCost> Barns =
        [new(6000, 350, 150, 3), new(12000, 450, 200, 2), new(25000, 550, 300, 2)];
    private static readonly RanchCost Well = new(BuildingPlan.For(BuildingKind.Well).Price, 0, 75, 2);

    public static bool IsRoom(string id) => id.Length == 37 && id.StartsWith("room-", StringComparison.Ordinal) &&
        Guid.TryParseExact(id.AsSpan(5), "N", out var room) && room != Guid.Empty && id == $"room-{room:N}";

    public static bool FarmRoot(string location) => location is "Farm" or "Cabin" || IsRoom(location);

    public static bool IsHouse(BuildingKind kind) => kind is BuildingKind.Coop or BuildingKind.LivestockBarn;

    public static RanchCost? Next(BuildingKind kind, int level) => level is < 0 or >= 3 ? null : kind switch
    {
        BuildingKind.Coop => Coops[level],
        BuildingKind.LivestockBarn => Barns[level],
        BuildingKind.Well when level == 0 => Well,
        _ => null
    };

    public static string Interior(BuildingKind kind, int level) =>
        (kind == BuildingKind.Coop ? "Coop" : "Barn") + (level switch { 2 => "2", 3 => "3", _ => "" });

    public static (int Width, int Height) RoomSize(BuildingKind kind, int level) => kind == BuildingKind.Coop
        ? (level switch { 2 => 16, 3 => 23, _ => 12 }, 10)
        : (level switch { 2 => 22, 3 => 25, _ => 18 }, 15);

    // Farm tile immediately below the animal door, distinct from the farmer's landing.
    public static Position AnimalExit(BuildingState house) => new(
        house.Origin.X + (house.Kind == BuildingKind.Coop ? 2 : house.Level > 1 ? 4 : 3),
        house.Origin.Y + house.Plan.Height);

    public static Position Landing(BuildingKind kind) => kind == BuildingKind.Coop ? new(2, 9) : new(11, 14);
}
