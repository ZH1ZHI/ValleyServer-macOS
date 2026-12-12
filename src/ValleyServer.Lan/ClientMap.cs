using System.Collections.Frozen;
using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Metadata for addressing the installed client's maps. No map tiles, textures,
// scripts or client paths are read from the world or from network requests.
internal sealed record ClientMap(string Id, int Width, int Height, string Type, WeatherRegion Region, int FieldCount,
    string? Asset = null)
{
    public static readonly FrozenDictionary<string, ClientMap> Supported = new ClientMap[]
    {
        new("Farm", 80, 65, "StardewValley.Farm", WeatherRegion.Farm, NetSchema.Farm),
        new("Cabin", 12, 12, "StardewValley.Locations.Cabin", WeatherRegion.Farm, NetSchema.Cabin, "FarmHouse"),
        new("BusStop", 65, 30, "StardewValley.Locations.BusStop", WeatherRegion.Farm, 44),
        new("Town", 130, 110, "StardewValley.Locations.Town", WeatherRegion.Town, 45),
        new("Forest", 120, 120, "StardewValley.Locations.Forest", WeatherRegion.Farm, 49),
        new("Backwoods", 50, 40, "StardewValley.GameLocation", WeatherRegion.Farm, 44),
        new("Mountain", 135, 41, "StardewValley.Locations.Mountain", WeatherRegion.Town, 47),
        new("Beach", 104, 50, "StardewValley.Locations.Beach", WeatherRegion.Town, 46),
        new("Railroad", 70, 62, "StardewValley.Locations.Railroad", WeatherRegion.Town, 48)
    }.ToFrozenDictionary(map => map.Id, StringComparer.Ordinal);

    public bool Contains(Position p) => p.IsFinite && p.X >= 0 && p.X < Width && p.Y >= 0 && p.Y < Height;

    // Only used for fresh LAN worlds. Leave existing world definitions intact.
    public static ImmutableArray<LocationDefinition> NewLocations(ImmutableArray<LocationDefinition> locations)
    {
        var result = locations;
        foreach (var map in Supported.Values.OrderBy(m => m.Id, StringComparer.Ordinal))
            if (!result.Any(l => l.Id == map.Id))
                result = result.Add(new(map.Id, map.Width, map.Height, false, Region: map.Region));
        return result.Select(l => l.Id switch
        {
            "Town" => l with { Width = Supported[l.Id].Width, Height = Supported[l.Id].Height, ForageSites = Sites(l.Id) },
            "Farm" => l with { WaterSource = new(71, 28), ShippingBin = new(64, 18), ForageSites = Sites(l.Id) },
            _ => l with { ForageSites = Sites(l.Id) }
        }).ToImmutableArray();
    }

    // The piles are near, but clear of, the sample arrival and exit tiles.
    private static ImmutableArray<ForageSite> Sites(string location) => location switch
    {
        "Farm" =>
        [
            new(new(56, 20), new("wood", 5)), new(new(57, 20), new("stone", 3)),
            new(new(56, 22), new("turnip-seed", 3)), new(new(57, 22), new("bean-seed", 1))
        ],
        "BusStop" => [new(new(13, 23), new("wood", 3))],
        "Town" => [new(new(3, 53), new("turnip", 1)) { ForagingExperience = 7 }],
        "Forest" => [new(new(70, 3), new("bean", 1)) { ForagingExperience = 7 }],
        "Backwoods" => [new(new(15, 36), new("wood", 5))],
        "Mountain" => [new(new(16, 37), new("stone", 5))],
        "Beach" => [new(new(39, 3), new("stone", 3))],
        "Railroad" => [new(new(30, 60), new("wood", 3))],
        _ => default
    };
}

internal readonly record struct TravelLink(int X, int Y, string Destination, int ToX, int ToY);

internal static class Travel
{
    // Short arrival offsets keep a farmer off the reverse trigger. A structure's
    // door leads back to the anchor chosen in WriteBuilding.
    private static IEnumerable<TravelLink> Exits(string scene) => scene switch
    {
        "Cabin" => [new(FarmScene.LandingX, FarmScene.LandingY + 1, "Farm",
            (int)FarmScene.Entrance.X, (int)FarmScene.Entrance.Y)],
        "Farm" => [..Vertical(80, 15, 18, "BusStop", 12, 24),
                   ..Horizontal(65, 40, 42, "Forest", 69, 2), ..Horizontal(-1, 40, 41, "Backwoods", 14, 37)],
        "BusStop" => [..Vertical(9, 22, 25, "Farm", 77, 17), ..Vertical(44, 22, 25, "Town", 2, 54),
                     ..Vertical(11, 6, 9, "Backwoods", 47, 30)],
        "Town" => [..Vertical(-1, 53, 55, "BusStop", 41, 24), ..Vertical(-1, 89, 93, "Forest", 117, 25),
                   ..Horizontal(-1, 79, 83, "Mountain", 15, 38), ..Horizontal(110, 53, 55, "Beach", 38, 2)],
        "Forest" => [..Horizontal(-1, 67, 72, "Farm", 40, 62), ..Vertical(120, 24, 27, "Town", 2, 91)],
        "Backwoods" => [..Horizontal(40, 13, 15, "Farm", 40, 2), ..Vertical(50, 10, 17, "Mountain", 2, 13),
                        ..Vertical(50, 28, 32, "BusStop", 13, 8)],
        "Mountain" => [..Vertical(-1, 12, 14, "Backwoods", 47, 13), ..Horizontal(41, 14, 16, "Town", 81, 2),
                       ..Horizontal(-1, 9, 10, "Railroad", 29, 59)],
        "Beach" => [..Horizontal(-1, 38, 39, "Town", 54, 107)],
        "Railroad" => [..Horizontal(62, 27, 30, "Mountain", 9, 2)],
        _ => []
    };

    private static IEnumerable<TravelLink> Vertical(int x, int low, int high, string to, int tx, int ty)
    {
        for (int y = low; y <= high; y++) yield return new(x, y, to, tx, ty);
    }

    private static IEnumerable<TravelLink> Horizontal(int y, int low, int high, string to, int tx, int ty)
    {
        for (int x = low; x <= high; x++) yield return new(x, y, to, tx, ty);
    }

    // A chest or fence on a return tile can strand a player arriving from another scene.
    private static readonly FrozenSet<Position> FarmArrivals = ClientMap.Supported.Keys.SelectMany(Exits)
        .Where(link => link.Destination == "Farm").Select(link => new Position(link.ToX, link.ToY)).ToFrozenSet();

    public static bool IsFarmArrival(Position tile) => FarmArrivals.Contains(tile);

    public static TravelLink[] From(string scene, EntryMapSnapshot snapshot) => Exits(scene)
        .Where(link => snapshot.StaticLocations.Any(l => l.Id == link.Destination &&
            l.Contains(new(link.ToX, link.ToY + 0.25)))).ToArray();
}
