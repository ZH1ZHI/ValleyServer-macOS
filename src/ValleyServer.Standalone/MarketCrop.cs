using System.Collections.Frozen;
using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// Additional seeds sold at the physical counter. A harvest uses the exact
// stack identity used by the pantry and bulletin board, including its quality.
public sealed record MarketCrop(int SeedNumber, int ProductNumber, int Cost, int SalePrice,
    ImmutableArray<int> Seasons, ImmutableArray<int> StageDays, int RegrowDays = 0, int Yield = 1, int FirstYear = 1)
{
    public string SeedId { get; } = FormattableString.Invariant($"seed-{SeedNumber}");
    public string ProductId { get; } = StandardBundles.ItemId(ProductNumber);
    public bool SoldOn(long day) => day >= 1 && (day - 1) / 112 >= FirstYear - 1 &&
        Seasons.Contains((int)((day - 1) / 28 % 4));

    internal ItemDefinition Definition => new(SeedId, SeedId, 999,
        Crop: new(ProductId, Seasons, StageDays, Yield, RegrowDays));

    public static ImmutableArray<MarketCrop> All { get; } =
    [
        new(474, 190, 80, 175, [0], [1, 2, 4, 4, 1]),
        new(475, 192, 50, 80, [0], [1, 1, 1, 2, 1]),
        new(479, 254, 80, 250, [1], [1, 2, 3, 3, 3]),
        new(480, 256, 50, 60, [1], [2, 2, 2, 2, 3], RegrowDays: 4),
        new(481, 258, 80, 50, [1], [1, 3, 3, 4, 2], RegrowDays: 4, Yield: 3),
        new(482, 260, 40, 40, [1], [1, 1, 1, 1, 1], RegrowDays: 3),
        new(487, 270, 150, 50, [1, 2], [2, 3, 3, 3, 3], RegrowDays: 4),
        new(488, 272, 20, 60, [2], [1, 1, 1, 1, 1], RegrowDays: 5),
        new(490, 276, 100, 320, [2], [1, 2, 3, 4, 3]),
        new(492, 280, 60, 160, [2], [1, 3, 3, 3]),
        new(453, 376, 100, 140, [1], [1, 2, 2, 2]),
        new(483, 262, 10, 25, [1, 2], [1, 1, 1, 1]),
        new(485, 266, 100, 260, [1], [2, 1, 2, 2, 2], FirstYear: 2),
        new(476, 248, 40, 60, [0], [1, 1, 1, 1], FirstYear: 2),
        new(273, 271, 40, 30, [0], [1, 2, 2, 3], FirstYear: 2),
        new(477, 250, 70, 110, [0], [1, 2, 2, 1]),
        new(427, 591, 20, 30, [0], [1, 1, 2, 2]),
        new(429, 597, 30, 50, [0], [1, 2, 2, 2]),
        new(484, 264, 40, 90, [1], [2, 1, 2, 1]),
        new(302, 304, 60, 25, [1], [1, 1, 2, 3, 4], RegrowDays: 1),
        new(455, 593, 50, 90, [1], [1, 2, 3, 2]),
        new(431, 421, 200, 80, [1, 2], [1, 2, 3, 2]),
        new(301, 398, 60, 80, [2], [1, 1, 2, 3, 3], RegrowDays: 3),
        new(299, 300, 70, 150, [2], [1, 2, 2, 2]),
        new(489, 274, 30, 160, [2], [2, 2, 1, 2, 1], FirstYear: 2),
        new(491, 278, 50, 80, [2], [1, 1, 1, 1]),
        new(493, 282, 240, 75, [2], [1, 2, 1, 1, 2], RegrowDays: 5, Yield: 2),
        new(425, 595, 200, 290, [2], [1, 4, 4, 3])
    ];

    public static readonly FrozenDictionary<string, MarketCrop> Seeds = All.ToFrozenDictionary(c => c.SeedId);
    public static readonly FrozenDictionary<string, MarketCrop> Products = All.ToFrozenDictionary(c => c.ProductId);
}
