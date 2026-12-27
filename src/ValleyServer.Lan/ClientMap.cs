using System.Collections.Frozen;
using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Metadata for addressing the installed client's maps. No map tiles, textures,
// scripts or client paths are read from the world or from network requests.
internal sealed record ClientMap(string Id, int Width, int Height, string Type, WeatherRegion Region, int FieldCount,
    string? Asset = null, bool Indoors = false)
{
    public static readonly FrozenDictionary<string, ClientMap> Supported = new ClientMap[]
    {
        new("Farm", 80, 65, "StardewValley.Farm", WeatherRegion.Farm, NetSchema.Farm),
        new("Cabin", 12, 12, "StardewValley.Locations.Cabin", WeatherRegion.Farm, NetSchema.Cabin, "FarmHouse", Indoors: true),
        new("BusStop", 65, 30, "StardewValley.Locations.BusStop", WeatherRegion.Farm, 44),
        new("Town", 130, 110, "StardewValley.Locations.Town", WeatherRegion.Town, 45),
        new("Forest", 120, 120, "StardewValley.Locations.Forest", WeatherRegion.Farm, 49),
        new("Backwoods", 50, 40, "StardewValley.GameLocation", WeatherRegion.Farm, 44),
        new("Mountain", 135, 41, "StardewValley.Locations.Mountain", WeatherRegion.Town, 47),
        new("Beach", 104, 50, "StardewValley.Locations.Beach", WeatherRegion.Town, 46),
        new("Railroad", 70, 62, "StardewValley.Locations.Railroad", WeatherRegion.Town, 48),
        new("SeedShop", 48, 32, "StardewValley.Locations.SeedShop", WeatherRegion.Town, 46, Indoors: true),
        new("Saloon", 46, 25, "StardewValley.GameLocation", WeatherRegion.Town, 44, Indoors: true),
        new("BoatTunnel", 16, 14, "StardewValley.Locations.BoatTunnel", WeatherRegion.Town, 44, Indoors: true),
        new("FishShop", 12, 10, "StardewValley.Locations.FishShop", WeatherRegion.Town, 46, Indoors: true),
        new("Hospital", 24, 20, "StardewValley.GameLocation", WeatherRegion.Town, 44, Indoors: true),
        new("AnimalShop", 35, 20, "StardewValley.GameLocation", WeatherRegion.Farm, 44, Indoors: true),
        new("Blacksmith", 15, 20, "StardewValley.GameLocation", WeatherRegion.Town, 44, Indoors: true),
        new("ScienceHouse", 32, 25, "StardewValley.GameLocation", WeatherRegion.Town, 44, Indoors: true),
        new("SamHouse", 25, 25, "StardewValley.GameLocation", WeatherRegion.Town, 44, Indoors: true),
        new("HaleyHouse", 25, 30, "StardewValley.GameLocation", WeatherRegion.Town, 44, Indoors: true),
        new("CommunityCenter", 70, 30, "StardewValley.Locations.CommunityCenter", WeatherRegion.Town, 60,
            "CommunityCenter_Ruins", Indoors: true),
        new("WizardHouse", 14, 25, "StardewValley.Locations.WizardHouse", WeatherRegion.Farm, 44, Indoors: true),
        new("Woods", 60, 32, "StardewValley.Locations.Woods", WeatherRegion.Farm, 47),
        new("Mine", 77, 20, "StardewValley.Locations.Mine", WeatherRegion.Town, 44, Indoors: true),
        new("Greenhouse", 20, 24, "StardewValley.GameLocation", WeatherRegion.Farm, 44, Indoors: true),
        new("SandyHouse", 20, 10, "StardewValley.GameLocation", WeatherRegion.Farm, 44, Indoors: true),
        new("Desert", 50, 60, "StardewValley.Locations.Desert", WeatherRegion.Farm, 44),
        new("IslandSouth", 43, 60, "StardewValley.Locations.IslandSouth", WeatherRegion.Town, 52, "Island_S")
    }.Concat(MineSite.Floors.Select(s => new ClientMap(s.LocationId, s.Width, s.Height, "StardewValley.Locations.MineShaft",
        WeatherRegion.Town, 66, FormattableString.Invariant($@"Mines\{s.Layout}"), true)))
        .ToFrozenDictionary(map => map.Id, StringComparer.Ordinal);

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
            "Greenhouse" => l with { WaterSource = new(10, 7) },
            "Farm" => l with { WaterSource = new(71, 28), ShippingBin = new(64, 18), ForageSites = Sites(l.Id) },
            _ => l with { ForageSites = Sites(l.Id) }
        }).ToImmutableArray();
    }

    // Separate positions are stable across seasons and upgrades. An older
    // save may already use a tile, in which case its original site wins.
    internal static ImmutableArray<ForageSite> FarmSupplies(string location) => location switch
    {
        "Railroad" => [
            new(new(27, 58), new("seed-CarrotSeeds", 2)) { Season = 0 },
            new(new(28, 58), new("seed-SummerSquashSeeds", 2)) { Season = 1 },
            new(new(30, 58), new("seed-BroccoliSeeds", 2)) { Season = 2 },
            new(new(31, 58), new("seed-PowdermelonSeeds", 2)) { Season = 3 },
            new(new(29, 56), new("cc-330", 2))],
        "Forest" => [new(new(72, 4), new("cc-770", 1)), new(new(70, 5), new("cc-92", 5)),
            new(new(68, 6), new("wild-309", 1)) { ForagingExperience = 7 },
            new(new(70, 6), new("wild-310", 1)) { ForagingExperience = 7 },
            new(new(72, 6), new("wild-311", 1)) { ForagingExperience = 7 }],
        "IslandSouth" => [
            new(new(19, 29), new("cc-881", 2)), new(new(22, 29), new("cc-851", 1)),
            new(new(24, 27), new("cc-852", 1)), new(new(18, 27), new("cc-719", 5))],
        _ => []
    };

    private static ImmutableArray<ForageSite> Sites(string location)
    {
        var sites = PermanentSites(location);
        var extra = BundleForage.All.Where(s => s.Location == location).Select(s => s.Site).Concat(FarmSupplies(location)).ToImmutableArray();
        if (extra.IsEmpty) return sites;
        return sites.IsDefault ? extra : sites.AddRange(extra);
    }

    // The piles are near, but clear of, the sample arrival and exit tiles.
    private static ImmutableArray<ForageSite> PermanentSites(string location) => location switch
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

// Fixed server-side locations for Community Center materials.
// The client supplies only the tile and its network version on collection.
internal sealed record BundleForage(string Location, int X, int Y, int? Season, int ObjectId, int Category,
    ItemQuality Quality = ItemQuality.Normal, int Quantity = 1)
{
    public string ItemId => StandardBundles.ItemId(ObjectId);
    public ForageSite Site => new(new(X, Y), new(ItemId, Quantity, Quality))
        { Season = Season, ForagingExperience = 7 };

    public static ImmutableArray<BundleForage> All { get; } =
    [
        new("Forest",    68,  3, 0,  16, -81),
        new("BusStop",   11, 23, 0,  18, -81),
        new("Mountain",  14, 37, 0,  20, -81, ItemQuality.Silver),
        new("Backwoods", 13, 36, 0,  22, -81),
        new("Mountain",  14, 36, 1, 396, -79, ItemQuality.Silver),
        new("Backwoods", 13, 35, 1, 398, -79),
        new("BusStop",   11, 22, 1, 402, -80),
        new("Forest",    68,  4, 2, 404, -81),
        new("Mountain",  17, 36, 2, 406, -79, ItemQuality.Silver),
        new("Backwoods", 15, 35, 2, 408, -81),
        new("BusStop",   14, 23, 2, 410, -79),
        new("Forest",    71,  3, 3, 412, -81),
        new("Mountain",  17, 37, 3, 414, -79, ItemQuality.Silver),
        new("Backwoods", 13, 34, 3, 416, -81),
        new("BusStop",   15, 23, 3, 418, -80),
        // Loose hardwood uses the same daily ground pickup as ordinary wood.
        // No stump, axe upgrade or resource clump is implied by the pile.
        new("Woods",     54, 14, null, 709, -16, Quantity: 2),
        new("Woods",     52, 16, 0, 257, -81),
        new("Woods",     53, 13, 1, 420, -81),
        new("Mine",      17, 10, null, 78, -81),
        new("Desert",    16, 31, null, 88, -79),
        new("Desert",    20, 31, null, 90, -79),
        // Loose minerals on the two existing mine floors. The lower
        // level remains reachable only through the shared ladder.
        new("UndergroundMine1",  9, 5, null, 80, -2),
        new("UndergroundMine1",  8, 7, null, 86, -2),
        new("UndergroundMine2",  7, 6, null, 84, -2),
        new("UndergroundMine2",  8, 7, null, 82, -2),
        new("UndergroundMine2",  9, 6, null, 62, -2),
        new("UndergroundMine2", 10, 7, null, 536, 0)
    ];

    public static readonly FrozenDictionary<string, BundleForage> ByItem =
        All.ToFrozenDictionary(x => x.ItemId, StringComparer.Ordinal);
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
        "Greenhouse" => [new(10, 23, "Farm", 30, 16)],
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
        "Desert" => [new(33, 27, "BusStop", 29, 16), new(6, 51, "SandyHouse", 4, 9)],
        "SandyHouse" => [new(4, 10, "Desert", 6, 52)],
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
    internal static readonly FrozenSet<Position> FarmArrivals = ClientMap.Supported.Keys.SelectMany(Exits)
        .Where(link => link.Destination == "Farm").Select(link => new Position(link.ToX, link.ToY)).ToFrozenSet();

    public static bool IsFarmArrival(Position tile) => FarmArrivals.Contains(tile);

    // The first exit of an indoor resident room is its public front door.
    internal static TravelLink FrontExit(string scene) => Exits(scene).First();

    public static TravelLink[] From(string scene, EntryMapSnapshot snapshot) => Exits(scene)
        .Where(link => snapshot.StaticLocations.Any(l => l.Id == link.Destination &&
            l.Contains(new(link.ToX, link.ToY + 0.25)))).ToArray();
}
