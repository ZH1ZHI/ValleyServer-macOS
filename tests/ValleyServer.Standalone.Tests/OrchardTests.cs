using ValleyServer.Standalone;
using static FarmFixture;

internal static class OrchardTests
{
    private static readonly Position Target = new(1, 1);

    public static async Task Fruit()
    {
        foreach (var (seed, fruit, season, price) in new (int, int, int, int)[]
        {
            (628, 638, 0, 3400), (629, 634, 0, 2000), (630, 635, 1, 4000),
            (631, 636, 1, 6000), (632, 637, 2, 6000), (633, 613, 2, 4000),
            (69, 91, 1, 0), (835, 834, 1, 0)
        })
        {
            string id = $"sapling-{seed}", product = StandardBundles.ItemId(fruit);
            var date = new Calendar(1, (season + 3) % 4, 1, 600);
            var world = StandardBundles.WithDefinitions(InitialWorld.Create(date));
            Require(RetailCatalog.UnitPrice("SeedShop", id, false, ItemQuality.Normal, date.DayId) == price
                && (price == 0 || ShopOffer.Find(id)?.Available(world.Entities!.ItemDefinitions.ToDictionary(d => d.Id)) == true),
                $"wrong nursery price or availability for {seed}");
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
            var p = await JoinFarm(e);
            await Travel(e, p, "Farm");
            await Grant(e, 5, id, 2);
            await Apply(e, new PlantTree(p, Target, 5, 1, 1));
            await RejectWith(e, new PlantTree(p, new(3, 1), 5, 2, 1), ErrorCode.PositionBlocked);
            for (int i = 1; i <= 31; i++)
            {
                await e.DrainOutboundAsync(p);
                await CropTests.Next(e);
                var tree = (await Snapshot(e)).Entities!.Trees.Single();
                Require(tree.IsMature == (i >= 28) && tree.Fruit == Math.Clamp(i - 27, 0, 3),
                    $"early maturity or fruit count for {seed} at {i}");
            }
            var save = await Snapshot(e);
            InitialWorld.Validate(save);
            await using var restored = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = save });
            var first = await JoinFarm(restored);
            var second = await JoinFarm(restored, 2);
            await Travel(restored, first, "Farm");
            await Travel(restored, second, "Farm");
            var version = save.Entities!.Trees.Single().Version;
            Require(!await restored.HarvestOrchardAsync(first, (await Actor(restored, first)).MovementEpoch,
                Target, version, Backpack(save).Version, 2) && (await Snapshot(restored)).Entities!.Trees.Single().Fruit == 3,
                "full visible backpack lost fruit");
            async Task<CommandResult> Shake(Guid a, int n) => await restored.ExecuteAsync(new ShakeTree(
                a, Target, 6, Backpack(save, n).Version, (await Actor(restored, a)).MovementEpoch, version));
            var race = await Task.WhenAll(Shake(first, 1), Shake(second, 2));
            var after = await Snapshot(restored);
            Require(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Any(r => r.Error == ErrorCode.StaleEntity)
                && after.Entities!.Trees.Single().Fruit == 0 && after.ItemFlows!.Last().Item == new ItemStack(product, 3)
                && ShippingState.Quote(after.ItemFlows!.Last().Item) > 0, $"duplicate or unusable fruit for {seed}");
            InitialWorld.Validate(after);
            await CropTests.Next(restored);
            Require((await Snapshot(restored)).Entities!.Trees.Single().Fruit == 1, "missing next-day fruit");
        }
    }

    public static async Task Clearance()
    {
        var world = StandardBundles.WithDefinitions(InitialWorld.Create());
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var p = await SoilTests.Ready(e);
        await Grant(e, 5, "sapling-633");
        await Apply(e, new PlantTree(p, Target, 5, 4, 1));
        await Apply(e, new TillSoil(p, new(1, 2), 5, 0, 0, 1));
        await Grant(e, 6, "turnip-seed");
        await Apply(e, new PlantCrop(p, new(1, 2), 6, Backpack(await Snapshot(e)).Version, 1, 0));
        await CropTests.Next(e);
        var blocked = await Snapshot(e);
        Require(blocked.Entities!.Trees.Single().Stage == 0, "grew through an adjacent crop");
        Invalid(blocked with { Entities = blocked.Entities with { Trees = [blocked.Entities.Trees[0] with { Stage = 2 }] } });
    }
}
