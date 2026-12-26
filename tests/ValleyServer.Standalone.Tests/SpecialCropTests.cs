using ValleyServer.Standalone;
using static FarmFixture;

internal static class SpecialCropTests
{
    public static async Task Grow()
    {
        foreach (var (seed, product, season, days, count) in new (string, string, int, int, int)[]
        {
            ("CarrotSeeds", "cc-Carrot", 0, 3, 1), ("SummerSquashSeeds", "cc-SummerSquash", 1, 6, 1),
            ("BroccoliSeeds", "cc-Broccoli", 2, 8, 1), ("PowdermelonSeeds", "cc-Powdermelon", 3, 7, 1),
            ("478", "cc-252", 0, 13, 1), ("745", "cc-400", 0, 8, 1), ("486", "cc-268", 1, 13, 1),
            ("494", "cc-284", 2, 6, 1), ("347", "cc-417", 2, 24, 1), ("499", "cc-454", 0, 28, 1),
            ("833", "cc-832", 1, 14, 1), ("831", "cc-830", 1, 10, 1), ("433", "seed-433", 1, 10, 4),
            ("885", "fiber", 3, 7, 4), ("890", "cc-889", 2, 4, 1),
            ("495", "wild", 0, 7, 1), ("496", "wild", 1, 7, 1), ("497", "wild", 2, 7, 1), ("498", "wild", 3, 7, 1)
        })
        {
            var farm = StandardBundles.WithDefinitions(InitialWorld.Create(new(1, season, 1, 600)));
            string id = "seed-" + seed;
            Require(farm.Entities!.ItemDefinitions.Any(d => d.Id == id), "missing seed " + seed);
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: farm);
            bool winter = season == 3 && seed != "885";
            var p = await CropTests.Setup(e, id, winter ? "retaining-soil" : null,
                season == 3 ? WeatherKind.Snow : WeatherKind.Rain);
            await Apply(e, new PlantCrop(p, CropTests.Tile, 5, winter ? 7 : 5, 1, winter ? 1 : 0));
            if (winter)
                Require((await e.ApplyFarmToolsAsync(p, 1, [new(CropTests.Tile, (await CropTests.Soil(e)).Version)], 12))
                    .Length == 1, "winter watering");
            for (int i = 1; i <= days; i++)
            {
                await e.DrainOutboundAsync(p);
                await CropTests.Next(e, season == 3 ? WeatherKind.Snow : WeatherKind.Rain);
                Require((await CropTests.Soil(e)).Crop!.IsMature == (i == days), $"maturity {seed}/{i}");
            }
            var mature = await Snapshot(e);
            await using var reopened = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = mature });
            var session = await JoinFarm(reopened);
            await Travel(reopened, session, "Farm");
            var tile = await CropTests.Soil(reopened);
            Require(await reopened.HarvestFarmAsync(session, (await Actor(reopened, session)).MovementEpoch,
                CropTests.Tile, tile.Version, 12), "collection " + seed);
            var save = await Snapshot(reopened);
            var item = save.ItemFlows!.Last().Item;
            bool valid = product == "wild" ? StandardBundles.Find(13 + season)!.Items
                .Any(i => StandardBundles.ItemId(i.ObjectId) == item.DefinitionId) : product == item.DefinitionId;
            Require(valid && item.Quantity == count && ShippingState.Quote(item) > 0, "product " + seed);
            InitialWorld.Validate(save);
        }
    }

    public static async Task WildSeeds()
    {
        var farm = StandardBundles.WithDefinitions(InitialWorld.Create());
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: farm);
        var p = await JoinFarm(e);
        await Grant(e, 5, "cc-16");
        await Grant(e, 6, "cc-18");
        await Grant(e, 7, "cc-20", quality: ItemQuality.Silver);
        var action = new CraftItem(p, "spring-seeds", 1, Backpack(await Snapshot(e)).Version);
        await RejectWith(e, action, ErrorCode.SkillLevelTooLow);
        await Host(e.GrantSkillExperienceAsync(new(1, SkillKind.Foraging, 100, 0, "fixture")));
        await RejectWith(e, action, ErrorCode.InsufficientItems);
        await Grant(e, 8, "cc-22");
        action = action with { ExpectedBackpackVersion = Backpack(await Snapshot(e)).Version };
        await Apply(e, action);
        await RejectWith(e, action, ErrorCode.StaleInventory);
        var grown = await Snapshot(e);
        Require(Backpack(grown).Slots.Single(i => i?.DefinitionId == "seed-495")?.Quantity == 10 &&
            grown.ItemFlows!.TakeLast(5).Count(f => f.Kind == ItemFlowKind.Consume) == 4, "seed ingredients");
        InitialWorld.Validate(grown);
    }

    public static Task Sources()
    {
        int Price(string where, string seed, int day) =>
            RetailCatalog.UnitPrice(where, "seed-" + seed, false, ItemQuality.Normal, day);
        Require(Price("SandyHouse", "478", 50) == 100 && Price("SandyHouse", "486", 111) == 400 &&
            Price("SandyHouse", "494", 2) == 20 && Price("SandyHouse", "802", 15) == 150 &&
            Price("SeedShop", "486", 39) == 0, "Oasis prices or leaked specialty stock");
        Require(Price("Town", "745", 13) == 100 && Price("Town", "745", 12) == 0 &&
            Price("Town", "745", 125) == 100, "strawberries outside the festival");
        Require(Price("Forest", "347", 5) == 1000 && Price("Forest", "347", 6) == 0 &&
            Price("Forest", "347", 84) == 0, "rare seed schedule");
        return Task.CompletedTask;
    }
}
