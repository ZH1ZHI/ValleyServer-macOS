using ValleyServer.Standalone;

static class TerrainTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<long> Revision(ServerEngine e) => (await e.InspectAsync()).World.Revision;

    public static async Task Growth()
    {
        var store = new MemoryStore { Fail = true };
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await SoilTests.Ready(e);
        var target = new Position(1, 2);
        var seed = new SpreadGrass("Farm", target, await Revision(e));
        Check((await e.SpreadGrassAsync(seed with { Target = new(2, 3) })).Error == ErrorCode.PositionBlocked
            && (await e.SpreadGrassAsync(seed with { Target = new(2, 2) })).Error == ErrorCode.PositionBlocked
            && (await e.SpreadGrassAsync(seed)).Kind == ResultKind.Applied
            && (await e.SpreadGrassAsync(seed)).Error == ErrorCode.StaleEntity, "protected tile and replay");
        Check((await e.ExecuteAsync(new TillSoil(a, target, 3, 0, 0, 1))).Error == ErrorCode.PositionBlocked, "occupancy");
        await e.ExecuteAsync(new TillSoil(a, new(1, 1), 3, 0, 0, 1));
        await e.BeginDayTransitionAsync(new(1));
        var pending = await e.InspectAsync();
        Check(pending.World.Entities!.Resources.Length == 1, "no early spread");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new(pending.Transition!.TransitionId));
        var morning = store.Snapshot!.Entities!;
        Check(morning.Resources.Length == 2 && morning.Resources.Any(n => n.Position == new Position(2, 2))
            && (await e.EventsAsync()).Count(x => x.Payload is GrassSpread { DayId: 2, Added.Length: 1 }) == 1, "skip soil, no cascade");
        await CropTests.Next(e);
        Check(store.Snapshot.Entities!.Resources.Length == 4, "existing grass spreads once each");
    }

    public static async Task Cut()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new ServerOptions { MaxWorldDrops = 1 });
        var a = await SoilTests.Ready(e);
        var target = new Position(1, 2);
        await e.SpreadGrassAsync(new("Farm", target, await Revision(e)));
        var cut = new CutGrass(a, target, 3, 0, 0, 1, await Revision(e));
        Check((await e.ExecuteAsync(cut)).Kind == ResultKind.Applied, "cut");
        var after = (await e.InspectAsync()).World;
        var fiber = after.Entities!.Drops.Single();
        Check(after.Entities.Resources.IsEmpty && fiber.Item == new ItemStack("fiber", 1)
            && (await e.EventsAsync()).Any(x => x.Payload is GrassCut c && c.DropId == fiber.Id), "fiber drop");
        await e.GenerateDebrisAsync(new("Farm", target, ResourceNodeKind.Rock, after.Revision));
        var smash = new BreakResourceNode(a, target, 4, 1, 0, 1, await Revision(e));
        Check((await e.ExecuteAsync(cut with { ExpectedBackpackVersion = 4, ExpectedVitalsVersion = 1 })).Error == ErrorCode.StaleEntity
            && (await e.ExecuteAsync(smash)).Error == ErrorCode.CapacityExceeded && await Revision(e) == smash.ExpectedNodeVersion,
            "replaced node and full drops");
        await e.ExecuteAsync(new PickUpDrop(a, fiber.Id, 5, 1, 0, 4));
        Check((await e.ExecuteAsync(smash with { ExpectedBackpackVersion = 5 })).Kind == ResultKind.Applied, "break");
        var world = (await e.InspectAsync()).World;
        Check(world.Entities!.Drops.Single().Item == new ItemStack("stone", 1)
            && CropTests.Bag(world).Slots[5] == fiber.Item && world.Players[0].Vitals!.Stamina == 266, "pickup and costs");
        InitialWorld.Validate(world);
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "terrain-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            var old = InitialWorld.Create(new(1, 2, 28, 600));
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 28, Entities = old.Entities! with { Resources = default } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                await SoilTests.Ready(e);
                await e.SpreadGrassAsync(new("Farm", new(1, 2), await Revision(e)));
                await e.GenerateDebrisAsync(new("Farm", new(3, 2), ResourceNodeKind.Branch, await Revision(e)));
                await CropTests.Next(e, WeatherKind.Snow);
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var w = (await restored.InspectAsync()).World;
            var nodes = w.Entities!.Resources;
            Check(nodes.Length == 2 && w.Calendar.Season == 3, "dormant grass and saved branch");
            foreach (var bad in new[] { nodes[0], nodes[0] with { Version = 0, Position = new(8, 8) },
                nodes[0] with { Position = new(2, 3) }, nodes[0] with { Position = new(8, 8), Kind = (ResourceNodeKind)99 } })
            {
                try
                {
                    InitialWorld.Validate(w with { Entities = w.Entities with { Resources = nodes.Add(bad) } });
                    throw new Exception("invalid resource accepted");
                }
                catch (InvalidDataException) { }
            }
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
