using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum PreserveKind { Wine, Jelly, Pickles, Juice }

public sealed record ArtisanGood(PreserveKind Kind, string Source, string Parent, int Value)
{
    public string ItemId => Kind.ToString().ToLowerInvariant() + "-" + Parent;
    public int Number => Kind switch { PreserveKind.Wine => 348, PreserveKind.Jelly => 344, PreserveKind.Pickles => 342, _ => 350 };
    public int Price => Kind switch
    {
        PreserveKind.Wine => Value * 3, PreserveKind.Juice => Value * 9 / 4, _ => Value * 2 + 50
    };
    internal MachineRecipe Recipe()
    {
        bool jar = Kind is PreserveKind.Jelly or PreserveKind.Pickles;
        return new(ItemId, jar ? MachineKind.Preserver : MachineKind.Keg, Source, 1, ItemId,
            jar ? 400 : Kind == PreserveKind.Wine ? 1000 : 600)
        {
            Rule = Kind == PreserveKind.Pickles ? "Default_Pickled" : $"Default_{Kind}",
            OutputQuality = ItemQuality.Normal
        };
    }
}

public static partial class Workshop
{
    public static readonly ImmutableDictionary<string, ArtisanGood> Flavors = Goods().ToImmutableDictionary(p => p.ItemId);
    public static bool MatchesObject(string id, int number) => id == StandardBundles.ItemId(number) ||
        Flavors.TryGetValue(id, out var product) && product.Number == number;

    // A separate identity for each ingredient is important. Blueberry wine
    // cannot stack with starfruit wine even though both occupy bundle ID 348.
    private static IEnumerable<ArtisanGood> Goods()
    {
        var inputs = new List<(string Source, string Parent, int Price, bool Fruit)>
            { ("turnip", "24", 35, false), ("bean", "188", 40, false) };
        foreach (var crop in MarketCrop.All)
        {
            if (crop.ProductNumber is 376 or 591 or 597 or 593 or 421 or 595) continue;
            inputs.Add((crop.ProductId, crop.ProductId[3..], crop.SalePrice, crop.ProductNumber is 254 or 258 or 260 or 398 or 282));
        }
        foreach (var crop in SpecialCrop.All)
        {
            if (crop.Wild || crop.Seed is "433" or "885" or "347") continue;
            inputs.Add((crop.ProductId, crop.Harvest, crop.Price, crop.Harvest is "252" or "400" or "268" or "454" or "90" or
                "832" or "889" or "Powdermelon"));
        }
        foreach (var tree in Orchard.All) inputs.Add((tree.ProductId, tree.ProductId[3..], tree.SalePrice, true));
        inputs.Add(("cc-396", "396", 80, true));
        inputs.Add(("cc-406", "406", 80, true));
        foreach (var (id, key, price, fruit) in inputs)
        {
            yield return new(fruit ? PreserveKind.Jelly : PreserveKind.Pickles, id, key, price);
            // Wheat and hops already have a specific keg recipe.
            if (key is not ("262" or "304")) yield return new(fruit ? PreserveKind.Wine : PreserveKind.Juice, id, key, price);
        }
    }
}
