using ValleyServer.Standalone;
using static CropTests;

static class HarvestTests
{
    private static async Task<HarvestCrop> ReturnToFarm(ServerEngine e, Guid a)
    {
        var view = await e.InspectAsync();
        var epoch = view.OnlinePlayers.Single().MovementEpoch;
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, epoch));
        return new(a, Tile, 5, Bag(view.World).Version, epoch + 1, view.World.Entities!.Soil.Single().Version);
    }

    public static async Task Single()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Setup(e, fertilizer: "fertilizer");
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 7, 1, 1));
        CropTests.Check((await e.ExecuteAsync(new HarvestCrop(a, Tile, 5, 8, 1, 2))).Error == ErrorCode.CropNotMature, "early");
        for (int i = 0; i < 3; i++) await Next(e);
        var harvest = await ReturnToFarm(e, a);
        var before = (await e.InspectAsync()).World;
        CropTests.Check((await e.ExecuteAsync(harvest with { TargetSlot = 0 })).Error == ErrorCode.IncompatibleStack, "occupied");
        var race = await Task.WhenAll(e.ExecuteAsync(harvest), e.ExecuteAsync(harvest));
        var w = (await e.InspectAsync()).World;
        CropTests.Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && w.Revision == before.Revision + 1
            && w.Entities!.Soil.Single() is { Crop: null, Fertilizer.Kind: FertilizerKind.Basic }
            && Bag(w).Slots[5] == new ItemStack("turnip", 1, ItemQuality.Silver)
            && w.Players[0].Activity.Entry(CollectionKind.Harvested, "turnip") is { Count: 1, BestQuality: ItemQuality.Silver },
            "one harvest, silver, preserve fertilizer");
        var fact = (await e.EventsAsync()).Select(x => x.Payload).OfType<CropHarvested>().Single();
        CropTests.Check(w.ItemFlows!.Last().OperationId == fact.GrantId && fact.Produce == Bag(w).Slots[5], "grant link");
        InitialWorld.Validate(w);
    }

    public static async Task Regrowth()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Setup(e, "bean-seed");
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 5, 1, 0));
        for (int i = 0; i < 4; i++) await Next(e);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new("bean", 98), 6, "test"));
        var harvest = await ReturnToFarm(e, a);
        CropTests.Check((await e.ExecuteAsync(harvest)).Error == ErrorCode.InventoryFull
            && (await Soil(e)).Crop!.IsMature && Bag((await e.InspectAsync()).World).Slots[5]!.Quantity == 98, "no partial yield");
        CropTests.Check((await e.ExecuteAsync(harvest with { TargetSlot = 6 })).Kind == ResultKind.Applied, "pick two");
        CropTests.Check((await Soil(e)).Crop is { LastHarvestDayId: 5, GrowthDays: 0, IsMature: false }, "regrowing");
        await Next(e);
        CropTests.Check((await Soil(e)).Crop is { GrowthDays: 1, IsMature: false }, "regrowth day one");
        await Next(e);
        CropTests.Check((await Soil(e)).Crop is { MaturedDayId: 7 }, "second maturity");
        await e.ExecuteAsync((await ReturnToFarm(e, a)) with { TargetSlot = 6 });
        var w = (await e.InspectAsync()).World;
        CropTests.Check(Bag(w).Slots[6]!.Quantity == 4 && w.Players[0].Activity.Counter(PlayerStat.ItemsHarvested).Value == 4
            && (await e.EventsAsync()).Count(x => x.Payload is CropRegrowthStarted) == 2, "repeat harvest");
        InitialWorld.Validate(w);
    }

    public static async Task Withering()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: InitialWorld.Create(new(1, 0, 28, 600)));
        var a = await Setup(e, fertilizer: "fertilizer");
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 7, 1, 1));
        await Next(e, WeatherKind.Sunny);
        CropTests.Check((await Soil(e)) is { Version: 3, IsWet: false, Fertilizer: null,
            Crop: { WitheredDayId: 29, GrowthDays: 0, IsMature: false } }, "wither before growth, single revision");
        await Next(e);
        var log = await e.EventsAsync();
        CropTests.Check(log.Count(x => x.Payload is CropWithered) == 1
            && !log.Any(x => x.Payload is CropGrowthAdvanced or CropMatured), "no more growth");
        var harvest = await ReturnToFarm(e, a);
        CropTests.Check((await e.ExecuteAsync(harvest)).Kind == ResultKind.Rejected, "no withered yield");
        var clear = new RemoveCrop(a, Tile, harvest.ExpectedMovementEpoch, harvest.ExpectedSoilVersion);
        var before = (await e.InspectAsync()).World;
        CropTests.Check((await e.ExecuteAsync(clear)).Kind == ResultKind.Applied
            && (await e.ExecuteAsync(clear)).Error == ErrorCode.StaleEntity
            && (await Soil(e)) is { IsWet: true, Crop: null }
            && (await e.InspectAsync()).World.ItemFlows == before.ItemFlows, "clear crop only");
    }

    public static async Task CrossSeason()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: InitialWorld.Create(new(1, 0, 28, 600)));
        var a = await Setup(e, "bean-seed", "fertilizer");
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 7, 1, 1));
        await Next(e);
        CropTests.Check((await Soil(e)) is { Fertilizer: null, Crop: { GrowthDays: 1, FertilizedDays: 1, IsWithered: false } },
            "closing fertilizer counted before expiry");
        for (int i = 0; i < 3; i++) await Next(e);
        var request = await ReturnToFarm(e, a);
        await e.ExecuteAsync(request);
        CropTests.Check(Bag((await e.InspectAsync()).World).Slots[5] is { Quantity: 2, Quality: ItemQuality.Normal },
            "partial fertilization");
    }
}
