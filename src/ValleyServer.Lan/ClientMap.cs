using System.Collections.Frozen;
using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Metadata for addressing the installed client's maps. No map tiles, textures,
// scripts or client paths are read from the world or from network requests.
internal sealed record ClientMap(string Id, int Width, int Height, string Type, WeatherRegion Region,
    string? Asset = null, bool Indoors = false)
{
    public static readonly FrozenDictionary<string, ClientMap> Supported = new ClientMap[]
    {
        new("Farm", 80, 65, "StardewValley.Farm", WeatherRegion.Farm),
        new("Cabin", 12, 12, "StardewValley.Locations.Cabin", WeatherRegion.Farm, "FarmHouse", Indoors: true),
        new("BusStop", 65, 30, "StardewValley.Locations.BusStop", WeatherRegion.Farm),
        new("Town", 130, 110, "StardewValley.Locations.Town", WeatherRegion.Town),
        new("Forest", 120, 120, "StardewValley.Locations.Forest", WeatherRegion.Farm),
        new("Backwoods", 50, 40, "StardewValley.GameLocation", WeatherRegion.Farm),
        new("Mountain", 135, 41, "StardewValley.Locations.Mountain", WeatherRegion.Town),
        new("Beach", 104, 50, "StardewValley.Locations.Beach", WeatherRegion.Town),
        new("Railroad", 70, 62, "StardewValley.Locations.Railroad", WeatherRegion.Town),
        new("SeedShop", 48, 32, "StardewValley.Locations.SeedShop", WeatherRegion.Town, Indoors: true),
        new("Saloon", 46, 25, "StardewValley.GameLocation", WeatherRegion.Town, Indoors: true),
        new("BoatTunnel", 16, 14, "StardewValley.Locations.BoatTunnel", WeatherRegion.Town, Indoors: true),
        new("FishShop", 12, 10, "StardewValley.Locations.FishShop", WeatherRegion.Town, Indoors: true),
        new("Hospital", 24, 20, "StardewValley.GameLocation", WeatherRegion.Town, Indoors: true),
        new("AnimalShop", 35, 20, "StardewValley.GameLocation", WeatherRegion.Farm, Indoors: true),
        new("Blacksmith", 15, 20, "StardewValley.GameLocation", WeatherRegion.Town, Indoors: true),
        new("ScienceHouse", 32, 25, "StardewValley.GameLocation", WeatherRegion.Town, Indoors: true),
        new("SamHouse", 25, 25, "StardewValley.GameLocation", WeatherRegion.Town, Indoors: true),
        new("HaleyHouse", 25, 30, "StardewValley.GameLocation", WeatherRegion.Town, Indoors: true),
        new("CommunityCenter", 70, 30, "StardewValley.Locations.CommunityCenter", WeatherRegion.Town,
            "CommunityCenter_Ruins", Indoors: true),
        new("WizardHouse", 14, 25, "StardewValley.Locations.WizardHouse", WeatherRegion.Farm, Indoors: true),
        new("Woods", 60, 32, "StardewValley.Locations.Woods", WeatherRegion.Farm),
        new("Mine", 77, 20, "StardewValley.Locations.Mine", WeatherRegion.Town, Indoors: true),
        new("UndergroundMine1", 20, 20, "StardewValley.Locations.MineShaft", WeatherRegion.Town, @"Mines\1", true),
        new("UndergroundMine2", 35, 35, "StardewValley.Locations.MineShaft", WeatherRegion.Town, @"Mines\2", true),
        new("Desert", 50, 60, "StardewValley.Locations.Desert", WeatherRegion.Farm),
        new("IslandSouth", 43, 60, "StardewValley.Locations.IslandSouth", WeatherRegion.Town, "Island_S")
    }.ToFrozenDictionary(map => map.Id, StringComparer.Ordinal);

    public bool Contains(Position p) => p.IsFinite && p.X >= 0 && p.X < Width && p.Y >= 0 && p.Y < Height;

    // Only used for fresh LAN worlds. Leave existing world definitions intact.
    public static ImmutableArray<LocationDefinition> NewLocations(ImmutableArray<LocationDefinition> locations)
    {
        var result = locations.Select(l => l.Id switch
        {
            "Town" => l with { Width = Supported[l.Id].Width, Height = Supported[l.Id].Height },
            // The north shore of the eastern pond is accessible to the client.
            "Farm" => l with { WaterSource = new(71, 28), ShippingBin = new(64, 18) },
            _ => l
        }).ToImmutableArray();
        foreach (var map in Supported.Values.OrderBy(m => m.Id, StringComparer.Ordinal))
            if (!result.Any(l => l.Id == map.Id))
                result = result.Add(new(map.Id, map.Width, map.Height, false, Region: map.Region));
        return result;
    }
}

internal readonly record struct TravelLink(int X, int Y, string Destination, int ToX, int ToY);

internal static class Travel
{
    // Short arrival offsets keep a farmer off the reverse trigger. A structure's
    // door leads back to the anchor chosen in WriteBuilding.
    private static IEnumerable<TravelLink> Exits(string scene) => scene switch
    {
        "Cabin" => [new(3, 12, "Farm", 42, 23)],
        "Farm" => [..Vertical(80, 15, 18, "BusStop", 12, 24),
                   ..Horizontal(65, 40, 42, "Forest", 69, 2), ..Horizontal(-1, 40, 41, "Backwoods", 14, 37)],
        "BusStop" => [..Vertical(9, 22, 25, "Farm", 77, 17), ..Vertical(44, 22, 25, "Town", 2, 54),
                     ..Vertical(11, 6, 9, "Backwoods", 47, 30), new(29, 14, "Desert", 33, 29)],
        "Town" => [..Vertical(-1, 53, 55, "BusStop", 41, 24), ..Vertical(-1, 89, 93, "Forest", 117, 25),
                   ..Horizontal(-1, 79, 83, "Mountain", 15, 38), ..Horizontal(110, 53, 55, "Beach", 38, 2),
                   new(53, 20, "CommunityCenter", 32, 23)],
        "Forest" => [..Horizontal(-1, 67, 72, "Farm", 40, 62), ..Vertical(120, 24, 27, "Town", 2, 91),
                     ..Vertical(-1, 6, 7, "Woods", 57, 15)],
        "Backwoods" => [..Horizontal(40, 13, 15, "Farm", 40, 2), ..Vertical(50, 10, 17, "Mountain", 2, 13),
                        ..Vertical(50, 28, 32, "BusStop", 13, 8)],
        "Mountain" => [..Vertical(-1, 12, 14, "Backwoods", 47, 13), ..Horizontal(41, 14, 16, "Town", 81, 2),
                       ..Horizontal(-1, 9, 10, "Railroad", 29, 59), new(54, 4, "Mine", 18, 13),
                       new(103, 15, "Mine", 67, 17)],
        "Beach" => [..Horizontal(-1, 38, 39, "Town", 54, 107), new(12, 39, "IslandSouth", 21, 41)],
        "Railroad" => [..Horizontal(62, 27, 30, "Mountain", 9, 2)],
        // Doors use client-side interactions on the way in and walking triggers on the way out.
        "SeedShop" => [new(6, 30, "Town", 43, 57)],
        "Saloon" => [new(14, 25, "Town", 45, 71)],
        "BoatTunnel" => [new(6, 13, "FishShop", 4, 4)],
        "FishShop" => [new(5, 10, "Beach", 30, 34)],
        "Hospital" => [new(10, 20, "Town", 36, 56)],
        "AnimalShop" => [new(13, 20, "Forest", 90, 16)],
        "Blacksmith" => [new(5, 20, "Town", 94, 82)],
        "ScienceHouse" => [new(6, 25, "Mountain", 12, 26), new(3, 9, "Mountain", 8, 21)],
        "SamHouse" => [new(4, 24, "Town", 10, 86)],
        "HaleyHouse" => [new(2, 25, "Town", 20, 89)],
        "CommunityCenter" => [new(32, 24, "Town", 52, 21), new(33, 24, "Town", 53, 22)],
        "WizardHouse" => [new(8, 25, "Forest", 5, 27)],
        "Woods" => [..Vertical(60, 15, 16, "Forest", 2, 7)],
        "Mine" => [new(18, 14, "Mountain", 54, 5), new(67, 18, "Mountain", 103, 17)],
        // Test-world round trips do not depend on vehicle unlocks, fares or cutscenes.
        "Desert" => [new(33, 27, "BusStop", 29, 16)],
        "IslandSouth" => [new(21, 43, "Beach", 12, 37)],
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
