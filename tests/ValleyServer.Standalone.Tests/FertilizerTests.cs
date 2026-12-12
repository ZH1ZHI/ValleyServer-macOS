using System.Collections.Immutable;
using ValleyServer.Standalone;

static class FertilizerTests
{
    private static readonly Position Tile = new(1, 2);
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static InventoryState Bag(WorldSnapshot w) => w.Entities!.Inventories.Single(i => i.Id == "player:1");
    private static async Task<Guid> Setup(ServerEngine e, string item = "fertilizer", int count = 1)
    {
        var a = await SoilTests.Ready(e);
        Check((await e.ExecuteAsync(new TillSoil(a, Tile, 3, 0, 0, 1))).Kind == ResultKind.Applied, "till");
        Check((await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new(item, count, ItemQuality.Gold), 4, "sample")))
            .Kind == ResultKind.Applied, "grant");
        return a;
    }

    public static async Task Apply()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Setup(e);
        await e.ExecuteAsync(new SelectActiveItem(a, 5, 5));
        var before = (await e.InspectAsync()).World;
        var request = new ApplyFertilizer(a, Tile, 5, 6, 1, 0);
        Check((await e.ExecuteAsync(request)).Kind == ResultKind.Applied, "apply");
        var w = (await e.InspectAsync()).World;
        var tile = w.Entities!.Soil.Single();
        var flow = w.ItemFlows!.Last();
        Check(tile is { Version: 1, Fertilizer: { PlayerId: 1, AppliedDayId: 1, Kind: FertilizerKind.Basic } }
            && tile.Fertilizer.ConsumptionId == flow.OperationId && flow.Kind == ItemFlowKind.Consume
            && flow.Item == new ItemStack("fertilizer", 1, ItemQuality.Gold) && flow.RuleReference == "fertilize:Farm:1:2"
            && flow.WorldRevision == before.Revision + 1 && w.Revision == flow.WorldRevision
            && Bag(w).Slots[5] is null && Bag(w).ActiveSlot is null, "one consumption");
        var log = await e.EventsAsync();
        Check(log.Single(x => x.Payload is ItemsConsumed).CausationId == log.Single(x => x.Payload is FertilizerApplied).CausationId,
            "shared request");
        Check((await e.ExecuteAsync(request)).Error == ErrorCode.StaleEntity, "replay");
        Check((await e.ExecuteAsync(request with { ExpectedSoilVersion = 1, ExpectedBackpackVersion = 7 })).Error
            == ErrorCode.AlreadyFertilized, "no stacking");
        var remove = new RemoveFertilizer(a, Tile, 1, 1);
        Check((await e.ExecuteAsync(remove)).Kind == ResultKind.Applied
            && (await e.ExecuteAsync(remove)).Error == ErrorCode.StaleEntity
            && (await e.ExecuteAsync(remove with { ExpectedSoilVersion = 2 })).Kind == ResultKind.NoChange, "manual removal");
        var cleared = (await e.InspectAsync()).World;
        Check(cleared.Entities!.Soil.Single() == (tile with { Version = 2, Fertilizer = null })
            && Bag(cleared) == Bag(w) && cleared.ItemFlows == w.ItemFlows && cleared.Revision == w.Revision + 1,
            "preserve soil without refund");
    }

    public static async Task Race()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Setup(e, count: 2);
        var b = await SoilTests.Ready(e, 2);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:2", 5, new("retaining-soil", 2), 3, "sample"));
        var request = new ApplyFertilizer(a, Tile, 5, 5, 1, 0);
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(request with { SourceSlot = 0 })).Error == ErrorCode.InvalidFertilizer
            && (await e.ExecuteAsync(request with { SourceSlot = -1 })).Error == ErrorCode.InvalidSlot
            && (await e.ExecuteAsync(request with { ExpectedMovementEpoch = 0 })).Error == ErrorCode.StaleUpdate
            && (await e.ExecuteAsync(request with { ExpectedBackpackVersion = 4 })).Error == ErrorCode.StaleInventory
            && (await e.ExecuteAsync(request with { Target = new(9, 9) })).Error == ErrorCode.OutOfReach
            && (await e.ExecuteAsync(request with { Target = new(2, 3) })).Error == ErrorCode.InvalidSoil
            && (await e.InspectAsync()).World.Revision == before.Revision, "no mutation on rejection");
        var results = await Task.WhenAll(e.ExecuteAsync(request), e.ExecuteAsync(new ApplyFertilizer(b, Tile, 5, 4, 1, 0)));
        var after = (await e.InspectAsync()).World;
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.StaleEntity)
            && after.ItemFlows!.Count == before.ItemFlows!.Count + 1
            && after.Entities!.Inventories.Where(i => i.Id.StartsWith("player:")).Sum(i => i.Slots[5]!.Quantity) == 3, "one winner");
    }

    public static async Task Clear()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Setup(e);
        await e.ExecuteAsync(new ApplyFertilizer(a, Tile, 5, 5, 1, 0));
        var remove = new RemoveSoil(a, Tile, 6, 1, 0, 1, 1);
        Check((await e.ExecuteAsync(remove with { ExpectedSoilVersion = 0 })).Error == ErrorCode.StaleEntity, "stale removal");
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(remove)).Kind == ResultKind.Applied, "remove");
        var w = (await e.InspectAsync()).World;
        Check(w.Entities!.Soil.IsEmpty && w.Revision == before.Revision + 1 && w.Players[0].Vitals!.Stamina == 266
            && Bag(w).Slots[2]!.Instance!.Durability == 98 && w.ItemFlows == before.ItemFlows, "tool payment only");
        var events = (await e.EventsAsync()).Where(x => x.WorldRevision == w.Revision).Select(x => x.Payload)
            .Where(p => p is FertilizerRemoved or SoilRemoved).ToArray();
        Check(events is [FertilizerRemoved { Reason: FertilizerRemovalReason.SoilRemoved }, SoilRemoved], "cascade");
        await e.SaveAsync();
        await using var restarted = await ServerEngine.CreateAsync(store);
        var b = Guid.NewGuid();
        await restarted.ExecuteAsync(new OpenSession(b));
        await restarted.ExecuteAsync(new JoinPlayer(b, 1));
        Check((await restarted.ExecuteAsync(new TillSoil(b, Tile, 7, 2, 0, 0))).Kind == ResultKind.Applied, "re-till");
        var tile = (await restarted.InspectAsync()).World.Entities!.Soil.Single();
        Check(tile.Version > 1 && (await restarted.ExecuteAsync(new RemoveSoil(b, Tile, 8, 3, 0, 0, 1))).Error == ErrorCode.StaleEntity,
            "old version invalid across restart");
        Check((await e.ExecuteAsync(new PlaceChest(a, 4, Tile, 7))).Kind == ResultKind.Applied, "occupancy released");
    }

    public static async Task Season()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: InitialWorld.Create(new(1, 0, 27, 600)));
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 27, 0));
        var a = await Setup(e, "retaining-soil");
        await e.ExecuteAsync(new ApplyFertilizer(a, Tile, 5, 5, 1, 0));
        var second = new Position(3, 2);
        await e.ExecuteAsync(new TillSoil(a, second, 6, 1, 0, 1));
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new("fertilizer", 1), 7, "sample"));
        await e.ExecuteAsync(new ApplyFertilizer(a, second, 5, 8, 1, 0));
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 27, 0));
        await e.BeginDayTransitionAsync(new(27));
        Check(store.Snapshot!.Entities!.Soil is [{ IsWet: true, Version: 1, Fertilizer.Kind: FertilizerKind.Retaining },
            { IsWet: false, Version: 2, Fertilizer.Kind: FertilizerKind.Basic }], "retain only existing moisture");
        store.Fail = true;
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 28, 0));
        Check((await e.BeginDayTransitionAsync(new(28))).Error == ErrorCode.StorageFailed, "save failed");
        var failed = await e.InspectAsync();
        Check(failed.World.Entities!.Soil.All(t => t.Fertilizer != null)
            && !(await e.EventsAsync()).Any(x => x.Payload is FertilizerRemoved), "draft invisible");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new(failed.Transition!.TransitionId));
        Check(store.Snapshot!.Entities!.Soil is [{ IsWet: false, Version: 2, Fertilizer: null },
            { IsWet: false, Version: 3, Fertilizer: null }], "one revision per tile");
        var log = (await e.EventsAsync()).Where(x => x.CorrelationId == failed.Transition.TransitionId).Select(x => x.Payload)
            .Where(p => p is DayTransitionSaveCompleted or FertilizerRemoved or SoilMoistureChanged or DayStarted).ToArray();
        Check(log is [DayTransitionSaveCompleted, FertilizerRemoved { Reason: FertilizerRemovalReason.SeasonChanged, Changes.Length: 2 },
            SoilMoistureChanged { Changes.Length: 1 }, DayStarted], "one batch after commit");
    }

    public static async Task Persistence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fertilizer-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var old = InitialWorld.Create();
            var oldTile = new SoilTile("Farm", new(5, 5), 1, true, 0);
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 24, Entities = old.Entities! with
                { Soil = [oldTile], ItemDefinitions = old.Entities.ItemDefinitions.Where(d => d.Fertilizer == null).ToImmutableArray() } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                Check((await e.InspectAsync()).World.Entities!.Soil.Single() == oldTile, "preserve old tile");
                var a = await Setup(e);
                await e.ExecuteAsync(new ApplyFertilizer(a, Tile, 5, 5, 1, 0));
                await e.SaveAsync();
            }
            await using var loaded = await ServerEngine.CreateAsync(store);
            var w = (await loaded.InspectAsync()).World;
            var tile = w.Entities!.Soil.First();
            var f = tile.Fertilizer!;
            Check(f.ConsumptionId == w.ItemFlows!.Last().OperationId && w.Entities.Soil.Last() == oldTile, "durable flow");
            foreach (var bad in new[] { f with { ConsumptionId = Guid.NewGuid() }, f with { PlayerId = 2 },
                f with { Kind = FertilizerKind.Retaining }, f with { AppliedDayId = 2 } })
            {
                try
                {
                    InitialWorld.Validate(w with { Entities = w.Entities with { Soil = [tile with { Fertilizer = bad }] } });
                    throw new Exception("bad fertilizer accepted");
                }
                catch (InvalidDataException) { }
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
