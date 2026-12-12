using System.Collections.Immutable;
using ValleyServer.Standalone;

static class GiantCropTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }

    public static async Task Square()
    {
        var store = new MemoryStore();
        var w = InitialWorld.Create();
        var tiles = Enumerable.Range(0, 12).Select(i => new SoilTile("Farm", new(5 + i % 4, 5 + i / 4), 1, true, 0)).ToImmutableArray();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: w with { Entities = w.Entities! with { Soil = tiles } });
        var a = await SoilTests.Ready(e);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new("turnip-seed", 12), 3, "test"));
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(6.5, 6), 2, 1));
        for (int i = 0; i < 12; i++)
            Check((await e.ExecuteAsync(new PlantCrop(a, tiles[i].Position, 5, 4+i, 2, 0))).Kind == ResultKind.Applied, "plant");
        await CropTests.Next(e);
        await CropTests.Next(e);
        store.Fail = true;
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 3, 0));
        await e.BeginDayTransitionAsync(new(3));
        var pending = await e.InspectAsync();
        Check(pending.World.Entities!.Soil.All(t => t.Giant == null) && !(await e.EventsAsync()).Any(x => x.Payload is GiantCropFormed),
            "no early giant");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new(pending.Transition!.TransitionId));
        var giant = store.Snapshot!.Entities!.Soil.Where(t => t.Giant != null).ToArray();
        Check(giant.Length == 9 && giant.All(t => t.Giant == giant[0].Giant && t.Version == 4 && t.Position.X <= 7)
            && (await e.EventsAsync()).Count(x => x.Payload is GiantCropFormed { Tiles.Length: 9 }) == 1, "leftmost square, single revision");
        var saved = store.Snapshot;
        try
        {
            InitialWorld.Validate(saved with { Entities = saved.Entities with { Soil = saved.Entities.Soil.RemoveAt(0) } });
            throw new Exception("partial footprint accepted");
        }
        catch (InvalidDataException) { }
        await using var reloaded = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = saved });
        var b = Guid.NewGuid();
        await reloaded.ExecuteAsync(new OpenSession(b));
        await reloaded.ExecuteAsync(new JoinPlayer(b, 1));
        await reloaded.ExecuteAsync(new ChangePlayerLocation(b, "Farm", new(6, 6), 2, 0));
        var target = new Position(7, 6);
        Check((await reloaded.ExecuteAsync(new RemoveCrop(b, target, 1, 4))).Error == ErrorCode.CropPresent, "protect square");
        var harvest = new HarvestCrop(b, target, 0, 16, 1, 4);
        Check((await reloaded.ExecuteAsync(harvest)).Error == ErrorCode.IncompatibleStack
            && (await reloaded.InspectAsync()).World.Entities!.Soil.Count(t => t.Giant != null) == 9, "no partial harvest");
        harvest = harvest with { TargetSlot = 5 };
        var results = await Task.WhenAll(reloaded.ExecuteAsync(harvest), reloaded.ExecuteAsync(harvest with { Target = new(5, 5) }));
        var after = (await reloaded.InspectAsync()).World;
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && CropTests.Bag(after).Slots[5] == new ItemStack("turnip", 12)
            && after.Entities!.Soil.Count(t => t.Crop != null) == 3 && after.Entities.Soil.All(t => t.Giant == null)
            && after.Players[0].Activity.Counter(PlayerStat.ItemsHarvested).Value == 12
            && (await reloaded.EventsAsync()).Count(x => x.Payload is GiantCropHarvested) == 1, "atomic harvest");
        InitialWorld.Validate(after);
    }
}
