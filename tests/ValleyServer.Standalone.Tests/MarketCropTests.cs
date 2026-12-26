using ValleyServer.Standalone;
using static FarmFixture;

internal static class MarketCropTests
{
    public static async Task ScytheRace()
    {
        var initial = StandardBundles.WithDefinitions(InitialWorld.Create());
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: initial);
        var a = await CropTests.Setup(e, "seed-477", "fertilizer");
        await Apply(e, new PlantCrop(a, CropTests.Tile, 5, 7, 1, 1));

        async Task<CultivateFarm> Request(Guid session)
        {
            var epoch = (await Actor(e, session)).MovementEpoch;
            return new(session, epoch, FarmOperation.Scythe, [new(CropTests.Tile, (await CropTests.Soil(e)).Version)], 12);
        }
        async Task Equip(Guid session, int player)
        {
            await Host(e.IssueScytheAsync(session, (await Actor(e, session)).MovementEpoch, 12));
            var bag = Backpack(await Snapshot(e), player);
            int slot = Array.FindIndex(bag.Slots.ToArray(), i => i?.DefinitionId == "scythe");
            await Apply(e, new SelectActiveItem(session, slot, bag.Version));
        }
        await RejectWith(e, await Request(a), ErrorCode.InvalidTool);
        await Equip(a, 1);
        await RejectWith(e, await Request(a), ErrorCode.CropNotMature);
        for (int i = 0; i < 6; i++)
        {
            await e.DrainOutboundAsync(a);
            await CropTests.Next(e);
        }
        await Travel(e, a, "Farm");
        var b = await JoinFarm(e, 2);
        await Travel(e, b, "Farm");
        await Equip(b, 2);
        var first = await Request(a);
        var rival = await Request(b);
        await RejectWith(e, first with { ExpectedMovementEpoch = first.ExpectedMovementEpoch + 1 }, ErrorCode.StaleUpdate);
        await RejectWith(e, first with { Targets = [first.Targets[0], first.Targets[0]] }, ErrorCode.InvalidPayload);
        var attempts = await Task.WhenAll(e.ExecuteAsync(first), e.ExecuteAsync(rival));
        Require(attempts.Count(r => r.Kind == ResultKind.Applied) == 1, "scythe race");
        var after = await Snapshot(e);
        Require(after.Entities!.Soil.Single().Crop == null &&
            after.ItemFlows!.Count(f => f.RuleReference.StartsWith("harvest:", StringComparison.Ordinal)) == 1 &&
            after.Players.SelectMany(p => Backpack(after, p.Id).Slots)
                .Single(s => s?.DefinitionId == "cc-250") is { Quantity: 1, Quality: ItemQuality.Silver },
            "race changed quality or paid twice");
        await RejectWith(e, first, ErrorCode.InvalidCrop);
        await using var reopened = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: after);
        Require((await CropTests.Soil(reopened)).Crop == null, "restored a harvested plant");
    }

    public static async Task Seasons()
    {
        var expected = new (int Seed, int Product, int Days, int Repeat, int Quantity, int Price)[]
        {
            (474,190,12,0,1,175), (475,192,6,0,1,80), (479,254,12,0,1,250), (480,256,11,4,1,60),
            (481,258,13,4,3,50), (482,260,5,3,1,40), (487,270,14,4,1,50), (488,272,5,5,1,60),
            (490,276,13,0,1,320), (492,280,10,0,1,160), (453,376,7,0,1,140), (483,262,4,0,1,25),
            (485,266,9,0,1,260), (476,248,4,0,1,60), (273,271,8,0,1,30), (477,250,6,0,1,110),
            (427,591,6,0,1,30), (429,597,7,0,1,50), (484,264,6,0,1,90), (302,304,11,1,1,25),
            (455,593,8,0,1,90), (431,421,8,0,1,80), (301,398,10,3,1,80), (299,300,7,0,1,150),
            (489,274,8,0,1,160), (491,278,4,0,1,80), (493,282,7,5,2,75), (425,595,12,0,1,290)
        };
        foreach (var (seed, product, days, repeat, quantity, price) in expected)
        {
            string source = $"seed-{seed}", result = StandardBundles.ItemId(product);
            int season = seed switch
            {
                474 or 475 or 476 or 273 or 477 or 427 or 429 => 0,
                488 or 490 or 492 or 301 or 299 or 489 or 491 or 493 or 425 => 2,
                _ => 1
            };
            var date = new Calendar(seed is 485 or 476 or 273 or 489 ? 2 : 1, season, 1, 600);
            var initial = StandardBundles.WithDefinitions(InitialWorld.Create(date));
            Require(ReferenceEquals(initial, StandardBundles.WithDefinitions(initial)), "duplicate definition on extend");
            await using var engine = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: initial);
            var session = await CropTests.Setup(engine, source);
            await Apply(engine, new PlantCrop(session, CropTests.Tile, 5, 5, 1, 0));
            for (int i = 1; i <= days; i++)
            {
                await engine.DrainOutboundAsync(session);
                await CropTests.Next(engine);
                var state = (await CropTests.Soil(engine)).Crop!;
                Require(state.CropId == result && state.GrowthDays == i && state.IsMature == (i == days),
                    $"wrong crop or maturity for {seed} at {i}");
            }
            await Travel(engine, session, "Farm");
            var plot = await CropTests.Soil(engine);
            var epoch = (await Actor(engine, session)).MovementEpoch;
            Require(await engine.HarvestFarmAsync(session, epoch, CropTests.Tile, plot.Version, 12) &&
                !await engine.HarvestFarmAsync(session, epoch, CropTests.Tile, plot.Version, 12), "single harvest");
            var saved = await Snapshot(engine);
            var stack = Backpack(saved).Slots.Single(s => s?.DefinitionId == result)!;
            Require(stack == new ItemStack(result, quantity) && ShippingState.Quote(stack) == price &&
                RetailCatalog.UnitPrice("SeedShop", result, true, stack.Quality, date.DayId) == price,
                $"bad yield or price for {seed}");
            InitialWorld.Validate(saved);
            Require(((await CropTests.Soil(engine)).Crop is null) == (repeat == 0), "incorrect harvest removal");
            for (int i = 1; i <= repeat; i++)
            {
                await engine.DrainOutboundAsync(session);
                await CropTests.Next(engine);
                Require((await CropTests.Soil(engine)).Crop?.IsMature == (i == repeat), $"regrowth {seed}");
            }
        }
    }

    public static Task Offers()
    {
        int Buy(string id, long day) => RetailCatalog.UnitPrice("SeedShop", id, false, ItemQuality.Normal, day);
        Require(Buy("retaining-soil", 14) == 0 && Buy("retaining-soil", 15) == 100 &&
            Buy("quality-fertilizer", 112) == 0 && Buy("quality-fertilizer", 113) == 150,
            "retail fertilizer dates or prices");
        foreach (var (day, ids) in new (long, int[])[]
        {
            (1, [427, 429, 474, 475, 477]), (28, [427, 429, 474, 475, 477]),
            (29, [302, 431, 453, 455, 479, 480, 481, 482, 483, 484, 487]),
            (57, [299, 301, 425, 431, 483, 487, 488, 490, 491, 492, 493]),
            (85, []), (112, []), (113, [273, 427, 429, 474, 475, 476, 477]),
            (141, [302, 431, 453, 455, 479, 480, 481, 482, 483, 484, 485, 487]),
            (169, [299, 301, 425, 431, 483, 487, 488, 489, 490, 491, 492, 493])
        })
        {
            int Price(string id, ItemQuality quality) => RetailCatalog.UnitPrice("SeedShop", id, false, quality, day);
            Require(MarketCrop.All.Where(c => Price(c.SeedId, ItemQuality.Normal) > 0)
                .Select(c => c.SeedNumber).Order().SequenceEqual(ids), $"wrong store season on day {day}");
            foreach (var c in MarketCrop.All)
                Require(Price(c.SeedId, ItemQuality.Gold) == 0 && Price(c.ProductId, ItemQuality.Normal) == 0 &&
                    RetailCatalog.UnitPrice("FishShop", c.SeedId, false, ItemQuality.Normal, day) == 0,
                    "invalid product, quality or vendor was available");
        }
        return Task.CompletedTask;
    }

    public static async Task Quality()
    {
        // Test the growth history separately from the shop and wire format.
        foreach (var initialGrade in new[] { "quality-fertilizer", "fertilizer", "retaining-soil" })
        {
            var initial = StandardBundles.WithDefinitions(InitialWorld.Create(new(2, 0, 1, 600)));
            await using var engine = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: initial);
            var session = await CropTests.Setup(engine, "bean-seed", initialGrade);
            var target = CropTests.Tile;
            await Apply(engine, new PlantCrop(session, target, 5, 7, 1, 1));
            await CropTests.Next(engine);
            await Travel(engine, session, "Farm");
            if (initialGrade != "quality-fertilizer")
            {
                long epoch = (await Actor(engine, session)).MovementEpoch;
                await Apply(engine, new RemoveFertilizer(session, target, epoch, (await CropTests.Soil(engine)).Version));
                await Grant(engine, 5, "quality-fertilizer");
                await Apply(engine, new ApplyFertilizer(session, target, 5, Backpack(await Snapshot(engine)).Version,
                    epoch, (await CropTests.Soil(engine)).Version));
            }
            for (int i = 1; i < 4; i++) await CropTests.Next(engine);
            var before = await Snapshot(engine);
            var tile = before.Entities!.Soil.Single();
            Require(tile.Crop!.QualityFertilizedDays == (initialGrade == "quality-fertilizer" ? 4 : 3),
                "quality counted days without quality fertilizer");
            Invalid(before with { Entities = before.Entities with { Soil = [tile with
                { Crop = tile.Crop with { QualityFertilizedDays = tile.Crop.FertilizedDays + 1 } }] } });
            await using var restored = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = before });
            var player = await JoinFarm(restored);
            await Travel(restored, player, "Farm");
            var actor = await Actor(restored, player);
            Require(await restored.HarvestFarmAsync(player, actor.MovementEpoch, target, tile.Version, 12),
                "harvest after restart");
            var expected = initialGrade switch
            {
                "quality-fertilizer" => ItemQuality.Gold, "fertilizer" => ItemQuality.Silver, _ => ItemQuality.Normal
            };
            var after = await Snapshot(restored);
            var crop = after.Entities!.Soil.Single();
            Require(Backpack(after).Slots.Contains(new ItemStack("bean", 2, expected)) &&
                crop.Crop is { QualityFertilizedDays: 0, FertilizedDays: 0, GrowthDays: 0 }, "quality or regrowth reset");
            await Apply(restored, new RemoveFertilizer(player, target, actor.MovementEpoch, crop.Version));
            await CropTests.Next(restored);
            await CropTests.Next(restored);
            await Travel(restored, player, "Farm");
            Require(await restored.HarvestFarmAsync(player, (await Actor(restored, player)).MovementEpoch,
                target, (await CropTests.Soil(restored)).Version, 12) &&
                (await Snapshot(restored)).ItemFlows!.Last().Item == new ItemStack("bean", 2),
                "regrowth inherited the previous grade");
        }
    }
}
