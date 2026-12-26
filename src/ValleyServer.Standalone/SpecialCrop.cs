using System.Collections.Frozen;
using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// Wire keys aren't all numeric on 1.6. Persist the registry key, never a
// sprite index (several sprites share an index across texture sheets).
public sealed record SpecialCrop(string Seed, string Harvest, int Row, int Price,
    ImmutableArray<int> Seasons, ImmutableArray<int> Stages, int Regrow = 0, int Yield = 1)
{
    public string SeedId { get; } = "seed-" + Seed;
    public string ProductId { get; } = Harvest switch
    {
        "433" => "seed-433", "771" => "fiber", _ => "cc-" + Harvest
    };
    public bool Wild => Row == 23;

    public static ImmutableArray<SpecialCrop> All { get; } =
    [
        new("478", "252", 6, 220, [0], [2, 2, 2, 3, 4]),
        new("745", "400", 36, 120, [0], [1, 1, 2, 2, 2], 4),
        new("486", "268", 14, 750, [1], [2, 3, 2, 3, 3]),
        new("494", "284", 22, 100, [2], [1, 1, 2, 2]),
        new("347", "417", 32, 3000, [2], [2, 4, 6, 6, 6]),
        new("499", "454", 24, 550, [0, 1, 2], [2, 7, 7, 7, 5], 7),
        new("433", "433", 40, 15, [0, 1], [1, 2, 2, 3, 2], 2, 4),
        new("802", "90", 41, 75, [0, 1, 2, 3], [2, 2, 2, 3, 3], 3),
        new("831", "830", 42, 100, [1], [1, 2, 3, 4]),
        new("833", "832", 43, 300, [1], [1, 3, 3, 4, 3], 7),
        new("495", "16", 23, 50, [0], [3, 4]), new("496", "396", 23, 80, [1], [3, 4]),
        new("497", "404", 23, 40, [2], [3, 4]), new("498", "412", 23, 70, [3], [3, 4]),
        new("885", "771", 44, 1, [0, 1, 2, 3], [1, 2, 2, 2], Yield: 4),
        new("890", "889", 47, 1, [0, 1, 2, 3], [1, 1, 1, 1]),
        new("CarrotSeeds", "Carrot", 48, 35, [0], [1, 1, 1]),
        new("SummerSquashSeeds", "SummerSquash", 49, 45, [1], [1, 1, 1, 1, 2], 3),
        new("BroccoliSeeds", "Broccoli", 50, 70, [2], [1, 2, 2, 3], 4),
        new("PowdermelonSeeds", "Powdermelon", 51, 60, [3], [1, 1, 1, 2, 2])
    ];
    public static readonly FrozenDictionary<string, SpecialCrop> Seeds = All.ToFrozenDictionary(c => c.SeedId);
    public static readonly FrozenDictionary<string, SpecialCrop> Products = All.ToFrozenDictionary(c => c.ProductId);
    internal static IEnumerable<ItemDefinition> Definitions => All.SelectMany(c => new[]
    {
        new ItemDefinition(c.SeedId, c.SeedId, 999, Crop: new(c.ProductId, c.Seasons, c.Stages, c.Yield, c.Regrow)),
        new ItemDefinition(c.ProductId, c.ProductId, 999)
    });

    public static bool WildProduct(string seed, string product) =>
        Seeds.TryGetValue(seed, out var variant) && variant.Wild &&
        StandardBundles.Find(13 + variant.Seasons[0])!.Items.Any(i => StandardBundles.ItemId(i.ObjectId) == product);

    // Resolve the harvest once per planting. The client chooses neither the
    // product nor its price, and a later snapshot can reproduce the choice.
    internal static string Pick(string seed, string fallback, Guid planting)
    {
        if (!Seeds.TryGetValue(seed, out var variety) || !variety.Wild) return fallback;
        var choices = StandardBundles.Find(13 + variety.Seasons[0])!.Items;
        return StandardBundles.ItemId(choices[planting.ToByteArray()[0] % choices.Length].ObjectId);
    }
}
