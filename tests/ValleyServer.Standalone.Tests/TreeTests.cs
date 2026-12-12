using System.Collections.Immutable;
using ValleyServer.Standalone;

static class TreeTests
{
    private static readonly Position Target = new(1, 2);
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<TreeState> Tree(ServerEngine e) => (await e.InspectAsync()).World.Entities!.Trees.Single();
    private static async Task<Guid> Plant(ServerEngine e, string seed = "apple-sapling", string location = "Farm")
    {
        var a = await SoilTests.Ready(e, location: location);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new(seed, 1), 3, "test"));
        Check((await e.ExecuteAsync(new PlantTree(a, Target, 5, 4, 1))).Kind == ResultKind.Applied, "plant");
        return a;
    }

    private static async Task<long> Return(ServerEngine e, Guid a)
    {
        var epoch = (await e.InspectAsync()).OnlinePlayers.Single().MovementEpoch;
        Check((await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, epoch))).Kind == ResultKind.Applied, "return");
        return epoch + 1;
    }

    public static async Task Guards()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await SoilTests.Ready(e);
        var b = await SoilTests.Ready(e, 2);
        foreach (int id in new[] { 1, 2 })
            await e.GrantItemsAsync(new(Guid.NewGuid(), $"player:{id}", 5, new("acorn", 1), 3, "test"));
        var request = new PlantTree(a, Target, 5, 4, 1);
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(request with { SourceSlot = 0 })).Error == ErrorCode.InvalidSeed
            && (await e.ExecuteAsync(request with { Target = new(2, 3) })).Error == ErrorCode.PositionBlocked
            && (await e.ExecuteAsync(request with { Target = new(8, 2) })).Error == ErrorCode.OutOfReach
            && (await e.ExecuteAsync(request with { ExpectedMovementEpoch = 0 })).Error == ErrorCode.StaleUpdate, "guards");
        var race = await Task.WhenAll(e.ExecuteAsync(request), e.ExecuteAsync(request with { SessionId = b }));
        var after = (await e.InspectAsync()).World;
        var tree = await Tree(e);
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Any(r => r.Error == ErrorCode.PositionBlocked)
            && after.Revision == before.Revision + 1 && after.ItemFlows!.Last().OperationId == tree.Id
            && after.ItemFlows!.Last().Kind == ItemFlowKind.Consume, "atomic seed");
        long version = CropTests.Bag(after).Version;
        Check((await e.ExecuteAsync(new PlaceChest(a, 4, Target, version))).Error == ErrorCode.PositionBlocked
            && (await e.ExecuteAsync(new TillSoil(a, Target, version, 0, 0, 1))).Error == ErrorCode.PositionBlocked
            && (await e.ExecuteAsync(new ShakeTree(a, Target, 5, version, 1, tree.Version))).Error == ErrorCode.TreeNotMature, "occupancy");
    }

    public static async Task Fruit()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Plant(e);
        for (int i = 0; i < 3; i++) await CropTests.Next(e);
        Check((await Tree(e)) is { IsMature: true, Fruit: 0 }, "maturity");
        store.Fail = true;
        Check((await e.BeginDayTransitionAsync(new(4))).Error == ErrorCode.StorageFailed
            && (await Tree(e)).Fruit == 0 && !(await e.EventsAsync()).Any(x => x.Payload is FruitProduced), "hidden fruit");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId));
        Check(store.Snapshot!.Entities!.Trees.Single().Fruit == 1, "one fruit");
        for (int i = 0; i < 3; i++) await CropTests.Next(e);
        var epoch = await Return(e, a);
        var tree = await Tree(e);
        var shake = new ShakeTree(a, Target, 5, 5, epoch, tree.Version);
        Check(tree.Fruit == 3 && (await e.ExecuteAsync(shake with { TargetSlot = 0 })).Error == ErrorCode.IncompatibleStack
            && await Tree(e) == tree, "cap and full bag");
        var race = await Task.WhenAll(e.ExecuteAsync(shake), e.ExecuteAsync(shake));
        var w = (await e.InspectAsync()).World;
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && CropTests.Bag(w).Slots[5] == new ItemStack("apple", 3)
            && w.Players[0].Activity.Entry(CollectionKind.Harvested, "apple")!.Count == 3 && (await Tree(e)).Fruit == 0, "one harvest");
        var facts = (await e.EventsAsync()).Select(x => x.Payload);
        Check(facts.OfType<TreeGrowthAdvanced>().Count() == 3 && facts.OfType<FruitProduced>().Count() == 3
            && facts.OfType<FruitHarvested>().Single().GrantId == facts.OfType<TreeShaken>().Single().GrantId, "events");
        InitialWorld.Validate(w);
    }

    public static async Task Season()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: InitialWorld.Create(new(1, 0, 25, 600)));
        await e.CreateLocationAsync(new("Grove", 12, 12, WeatherRegion.Farm));
        await Plant(e, location: "Grove");
        for (int i = 0; i < 4; i++) await CropTests.Next(e);
        var grove = (await e.InspectAsync()).World.Locations.Single(l => l.Id == "Grove");
        Check((await Tree(e)) is { Stage: 3, Fruit: 0 } && (await e.RetireLocationAsync(new("Grove", grove.InstanceId!.Value)))
            .Error == ErrorCode.LocationBusy, "inactive tree grows, no summer apple, location pinned");
    }

    public static async Task Chop()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new ServerOptions { MaxWorldDrops = 1 });
        var a = await Plant(e, "acorn");
        for (int i = 0; i < 3; i++) await CropTests.Next(e);
        long epoch = await Return(e, a);
        var shake = new ShakeTree(a, Target, 5, 5, epoch, (await Tree(e)).Version);
        Check((await e.ExecuteAsync(shake)).Kind == ResultKind.Applied
            && (await e.ExecuteAsync(shake with { ExpectedTreeVersion = (await Tree(e)).Version, ExpectedBackpackVersion = 6 })).Kind == ResultKind.NoChange,
            "once a day");
        await e.ExecuteAsync(new DropItems(a, 5, 1, 6));
        await e.ExecuteAsync(new BeginToolCharge(a, 7, 0));
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(500)));
        var first = new ChopTree(a, Target, 7, 0, 2, epoch, (await Tree(e)).Version);
        Check((await e.ExecuteAsync(first)).Kind == ResultKind.Applied && (await Tree(e)).Health == 1, "charged damage");
        var last = new ChopTree(a, Target, 8, 1, 3, epoch, (await Tree(e)).Version);
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(last)).Error == ErrorCode.CapacityExceeded
            && (await e.InspectAsync()).World.Revision == before.Revision, "no payment if no drop space");
        await e.CleanupDropAsync(new(before.Entities!.Drops.Single().Id, 0));
        await e.ExecuteAsync(last);
        var after = (await e.InspectAsync()).World;
        Check(after.Entities!.Trees.IsEmpty && after.Entities.Drops.Single().Item == new ItemStack("wood", 3)
            && CropTests.Bag(after).Slots[2]!.Instance!.Durability == 98 && after.Players[0].Vitals!.Stamina == 265
            && (await e.ExecuteAsync(new PlaceChest(a, 4, Target, 9))).Kind == ResultKind.Applied, "wood, costs and release");
        InitialWorld.Validate(after);
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "tree-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            var old = InitialWorld.Create();
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 27, Entities = old.Entities! with
                { Trees = default, ItemDefinitions = old.Entities.ItemDefinitions.Where(d => d.Tree == null && d.Id != "apple").ToImmutableArray() } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await Plant(e);
                await e.ExecuteAsync(new ChopTree(a, Target, 5, 0, 0, 1, (await Tree(e)).Version));
                for (int i = 0; i < 4; i++) await CropTests.Next(e);
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var w = (await restored.InspectAsync()).World;
            var tree = await Tree(restored);
            Check(tree is { Fruit: 1, Health: 2, Stage: 3 }, "restored");
            foreach (var bad in new[] { tree with { Fruit = 4 }, tree with { Id = Guid.NewGuid() }, tree with { Stage = 2 },
                tree with { Position = new(2, 3) }, tree with { Health = 0 } })
            {
                try
                {
                    InitialWorld.Validate(w with { Entities = w.Entities! with { Trees = [bad] } });
                    throw new Exception("invalid tree accepted");
                }
                catch (InvalidDataException) { }
            }
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
