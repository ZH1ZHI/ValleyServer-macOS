using System.Collections.Frozen;
using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// Rules for ordinary retail rods. A network catch may identify a fish but
// never sets its quantity, price, experience or collection progress.
public sealed record FishSpecies(int Number, string Name, int Price, int Difficulty, int MinimumSize, int MaximumSize,
    string Location, ImmutableArray<int> Seasons, int Start = 600, int End = 2600, bool? Rain = null)
{
    public string ItemId { get; } = StandardBundles.ItemId(Number);

    // A perfect catch can exceed the base maximum by one. Size affects
    // the personal record only. It never changes a stack, a price or XP.
    public bool ValidSize(int inches) => inches >= MinimumSize && inches <= MaximumSize + 1;

    public bool Available(string location, int season, int time, WeatherKind weather) =>
        Location == location && Seasons.Contains(season) && time >= Start && time < End &&
        (Rain == null || Rain == (weather is WeatherKind.Rain or WeatherKind.Storm));

    // One supported habitat per species. These are not all the places a
    // local game might select. Trap catches are separate from rod fishing.
    public static ImmutableArray<FishSpecies> All { get; } =
    [
        new(145, "Sunfish", 30, 30, 5, 15, "Town", [0, 1], End: 1900, Rain: false),
        new(143, "Catfish", 200, 75, 12, 72, "Town", [0, 2, 3], End: 2400, Rain: true),
        new(706, "Shad", 60, 45, 20, 48, "Town", [0, 1, 2], Start: 900, Rain: true),
        new(699, "Tiger Trout", 150, 60, 10, 20, "Town", [2, 3], End: 1900),
        new(136, "Largemouth Bass", 100, 50, 11, 30, "Mountain", [0, 1, 2, 3], End: 1900),
        new(142, "Carp", 30, 15, 15, 50, "Mountain", [0, 1, 2]),
        new(700, "Bullhead", 75, 46, 12, 30, "Mountain", [0, 1, 2, 3]),
        new(698, "Sturgeon", 200, 78, 12, 60, "Mountain", [1, 3], End: 1900),
        new(131, "Sardine", 40, 30, 1, 12, "Beach", [0, 2, 3], End: 1900),
        new(130, "Tuna", 100, 70, 12, 60, "Beach", [1, 3], End: 1900),
        new(150, "Red Snapper", 50, 40, 8, 25, "Beach", [1, 2, 3], End: 1900, Rain: true),
        new(701, "Tilapia", 75, 50, 11, 30, "Beach", [1, 2], End: 1400),
        new(140, "Walleye", 105, 45, 10, 40, "Mountain", [2, 3], Start: 1200, Rain: true),
        new(132, "Bream", 45, 35, 12, 30, "Town", [0, 1, 2, 3], Start: 1800),
        new(148, "Eel", 85, 70, 12, 80, "Beach", [0, 2], Start: 1600, Rain: true),
        new(128, "Pufferfish", 200, 80, 1, 36, "Beach", [1], 1200, 1600, false),
        new(164, "Sandfish", 75, 65, 8, 24, "Desert", [0, 1, 2, 3], End: 2000),
        new(734, "Woodskip", 75, 50, 11, 30, "Woods", [0, 1, 2, 3]),
        new(702, "Chub", 50, 35, 12, 24, "Mountain", [0, 1, 2, 3])
    ];

    public static readonly FrozenDictionary<int, FishSpecies> ByNumber = All.ToFrozenDictionary(f => f.Number);
    public static readonly FrozenDictionary<string, FishSpecies> ByItem = All.ToFrozenDictionary(f => f.ItemId);
}

public static class FishingGround
{
    // The host has no map files. Use bounded stretches of open water next to
    // walkable banks, checked against the client map by the optional tests.
    public static bool IsWater(string location, Position tile)
    {
        if (!tile.IsFinite || tile.X != Math.Truncate(tile.X) || tile.Y != Math.Truncate(tile.Y)) return false;
        var (x, y) = tile;
        return location switch
        {
            "Town" => x is >= 23 and <= 35 && y is >= 102 and <= 107 ||
                      x is >= 37 and <= 47 && y is >= 103 and <= 108 ||
                      x is >= 68 and <= 74 && y is >= 41 and <= 49,
            "Mountain" => x is >= 44 and <= 56 && y is >= 10 and <= 16 ||
                          x is >= 61 and <= 75 && y is >= 25 and <= 31 ||
                          x is >= 49 and <= 55 && y is >= 20 and <= 28,
            "Beach" => x is >= 40 and <= 52 && y is >= 26 and <= 32 ||
                       x is >= 18 and <= 45 && y is >= 37 and <= 43 ||
                       x is >= 3 and <= 17 && y is >= 40 and <= 46,
            "Woods" => x is >= 7 and <= 17 && y is >= 20 and <= 26,
            "Desert" => x is >= 8 and <= 12 && y is >= 12 and <= 17,
            _ => false
        };
    }

    internal static bool WithinCast(OnlinePlayer player, Position tile) =>
        player.Position.IsFinite && IsWater(player.LocationId, tile) &&
        !IsWater(player.LocationId, new(Math.Floor(player.Position.X), Math.Floor(player.Position.Y))) &&
        Math.Pow(player.Position.X - tile.X, 2) + Math.Pow(player.Position.Y - tile.Y, 2) <= 49;
}
