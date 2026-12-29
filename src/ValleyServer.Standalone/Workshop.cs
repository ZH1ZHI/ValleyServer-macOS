using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record MachinePlan(string Key, int Number, string Name, MachineKind Kind, SkillKind Skill,
    int Level, ImmutableArray<ItemStack> Materials, int Price = 50)
{
    public string ItemId => Kind == MachineKind.Preserver ? "preserver" : Key;
}

public sealed record WorkshopProduct(int Number, string Name, int Category, int Price, int Food = -300, string Type = "Basic")
{
    public string ItemId => StandardBundles.ItemId(Number);
}

// Recipes refer to the same inventory identities as the shops, mine and
// bundles. A recipe is usable only when the save defines its entire chain.
public static partial class Workshop
{
    public static readonly ImmutableArray<MachinePlan> Machines =
    [
        new("furnace", 13, "Furnace", MachineKind.Furnace, SkillKind.Mining, 0,
            [new("ore", 20), new("stone", 25)]),
        new("kiln", 114, "Charcoal Kiln", MachineKind.Kiln, SkillKind.Foraging, 2,
            [new("wood", 20), new("cc-334", 2)], 0),
        new("mayo", 24, "Mayonnaise Machine", MachineKind.Mayonnaise, SkillKind.Farming, 2,
            [new("wood", 15), new("stone", 15), new("cc-86", 1), new("cc-334", 1)]),
        new("jar", 15, "Preserves Jar", MachineKind.Preserver, SkillKind.Farming, 4,
            [new("wood", 50), new("stone", 40), new("cc-382", 8)]),
        new("press", 16, "Cheese Press", MachineKind.CheesePress, SkillKind.Farming, 6,
            [new("wood", 45), new("stone", 45), new("cc-709", 10), new("cc-334", 1)]),
        new("loom", 17, "Loom", MachineKind.Loom, SkillKind.Farming, 7,
            [new("wood", 60), new("fiber", 30), new("cc-726", 1)]),
        new("oil-maker", 19, "Oil Maker", MachineKind.OilMaker, SkillKind.Farming, 8,
            [new("cc-766", 50), new("cc-709", 20), new("cc-336", 1)]),
        new("keg", 12, "Keg", MachineKind.Keg, SkillKind.Farming, 8,
            [new("wood", 30), new("cc-334", 1), new("cc-335", 1), new("cc-725", 1)]),
        new("seed-maker", 25, "Seed Maker", MachineKind.SeedMaker, SkillKind.Farming, 9,
            [new("wood", 25), new("cc-382", 10), new("cc-336", 1)]),
        new("bee-house", 10, "Bee House", MachineKind.BeeHouse, SkillKind.Farming, 3,
            [new("wood", 40), new("cc-382", 8), new("cc-335", 1), new("cc-724", 1)]),
        new("lightning-rod", 9, "Lightning Rod", MachineKind.LightningRod, SkillKind.Foraging, 6,
            [new("cc-335", 1), new("cc-338", 1), new("cc-767", 5)])
    ];

    public static readonly ImmutableDictionary<string, MachinePlan> ByItem = Machines.ToImmutableDictionary(m => m.ItemId);
    public static readonly ImmutableDictionary<string, WorkshopProduct> Products = new WorkshopProduct[]
    {
        new(380, "Iron Ore", -15, 10), new(382, "Coal", -15, 15), new(384, "Gold Ore", -15, 25),
        new(386, "Iridium Ore", -15, 100), new(334, "Copper Bar", -15, 60), new(335, "Iron Bar", -15, 120),
        new(336, "Gold Bar", -15, 250), new(337, "Iridium Bar", -15, 1000), new(338, "Refined Quartz", -15, 50),
        new(306, "Mayonnaise", -26, 190, 20), new(307, "Duck Mayonnaise", -26, 375, 30),
        new(424, "Cheese", -26, 230, 50), new(426, "Goat Cheese", -26, 400, 50), new(428, "Cloth", -26, 470),
        new(247, "Oil", 0, 100, 5), new(432, "Truffle Oil", -26, 1065, 15),
        new(346, "Beer", -26, 200, 20), new(303, "Pale Ale", -26, 300, 20), new(459, "Mead", -26, 300, 30),
        new(395, "Coffee", 0, 150, 1, "Crafting"), new(724, "Maple Syrup", -27, 200, 20),
        new(725, "Oak Resin", -27, 150), new(726, "Pine Tar", -27, 100), new(787, "Battery Pack", -16, 500),
        new(684, "Bug Meat", -28, 8), new(766, "Slime", -28, 5), new(767, "Bat Wing", -28, 15), new(768, "Solar Essence", -28, 40),
        new(769, "Void Essence", -28, 50), new(340, "Honey", -26, 100)
    }.ToImmutableDictionary(x => x.ItemId);

    internal static IEnumerable<RecipeDefinition> Schematics => Machines.Select(m =>
        new RecipeDefinition(m.Key, m.Materials, new(m.ItemId, 1)) { Skill = m.Skill, Level = m.Level });

    internal static IEnumerable<ItemDefinition> Definitions => Machines
        .Select(m => new ItemDefinition(m.ItemId, m.Name, 99, PlaceableObject: true, Machine: m.Kind))
        .Append(new("pickaxe", "Pickaxe", 1))
        .Append(new("axe", "Axe", 1))
        .Append(new("rusty-sword", "Rusty Sword", 1))
        .Concat(Products.Values.OrderBy(p => p.Number).Select(p => new ItemDefinition(p.ItemId, p.Name, 999)))
        .Concat(Flavors.Values.OrderBy(p => p.ItemId, StringComparer.Ordinal).Select(p => new ItemDefinition(p.ItemId, p.ItemId, 999)));

    internal static IEnumerable<MachineRecipe> Processes()
    {
        static MachineRecipe Process(MachineKind kind, string input, int count, string output, int minutes, string rule,
            int amount = 1, ItemQuality quality = ItemQuality.Normal) =>
            new($"{kind}-{input}", kind, input, count, output, minutes / 10)
            { Rule = rule, OutputCount = amount, OutputQuality = quality };

        yield return Process(MachineKind.Furnace, "ore", 5, "cc-334", 30, "Default_CopperOre");
        yield return Process(MachineKind.Furnace, "cc-380", 5, "cc-335", 120, "Default_IronOre");
        yield return Process(MachineKind.Furnace, "cc-384", 5, "cc-336", 300, "Default_GoldOre");
        yield return Process(MachineKind.Furnace, "cc-386", 5, "cc-337", 480, "Default_IridiumOre");
        yield return Process(MachineKind.Furnace, "cc-80", 1, "cc-338", 90, "Default_Quartz");
        yield return Process(MachineKind.Furnace, "cc-82", 1, "cc-338", 90, "Default_FireQuartz", 3);
        yield return Process(MachineKind.Kiln, "wood", 10, "cc-382", 30, "Default");
        foreach (string egg in new[] { "cc-176", "cc-180" })
            yield return Process(MachineKind.Mayonnaise, egg, 1, "cc-306", 180, "Default_Egg");
        foreach (string egg in new[] { "cc-174", "cc-182" })
            yield return Process(MachineKind.Mayonnaise, egg, 1, "cc-306", 180, "Default_LargeEgg", quality: ItemQuality.Gold);
        yield return Process(MachineKind.Mayonnaise, "cc-442", 1, "cc-307", 180, "Default_DuckEgg");
        yield return Process(MachineKind.CheesePress, "cc-184", 1, "cc-424", 200, "Default_Milk");
        yield return Process(MachineKind.CheesePress, "cc-186", 1, "cc-424", 200, "Default_LargeMilk", quality: ItemQuality.Gold);
        yield return Process(MachineKind.CheesePress, "cc-436", 1, "cc-426", 200, "Default_GoatMilk");
        yield return Process(MachineKind.CheesePress, "cc-438", 1, "cc-426", 200, "Default_LargeGoatMilk", quality: ItemQuality.Gold);
        yield return Process(MachineKind.Loom, "cc-440", 1, "cc-428", 240, "Default");
        yield return Process(MachineKind.OilMaker, "cc-430", 1, "cc-432", 360, "Default_Truffle");
        yield return Process(MachineKind.OilMaker, "cc-270", 1, "cc-247", 1000, "Default_Corn");
        yield return Process(MachineKind.OilMaker, "cc-421", 1, "cc-247", 60, "Default_Sunflower");
        yield return Process(MachineKind.OilMaker, "seed-431", 1, "cc-247", 3200, "Default_SunflowerSeeds");
        yield return Process(MachineKind.Keg, "cc-262", 1, "cc-346", 1750, "Default_Wheat");
        yield return Process(MachineKind.Keg, "cc-304", 1, "cc-303", 2250, "Default_Hops");
        yield return Process(MachineKind.Keg, "seed-433", 5, "cc-395", 120, "Default_CoffeeBeans");
        yield return Process(MachineKind.Keg, "cc-340", 1, "cc-459", 600, "Default_Honey");
        foreach (var good in Flavors.Values.OrderBy(p => p.ItemId, StringComparer.Ordinal)) yield return good.Recipe();
        var seeds = new[] { ("turnip", "turnip-seed"), ("bean", "bean-seed") }
            .Concat(MarketCrop.All.Select(c => (c.ProductId, c.SeedId)))
            .Concat(SpecialCrop.All.Where(c => c.Seed is not ("433" or "885")).Select(c => (c.ProductId, c.SeedId)));
        foreach (var (product, seed) in seeds)
            yield return Process(MachineKind.SeedMaker, product, 1, seed, 20, "Default");
    }
}
