using ValleyServer.Standalone;

static class EntityChangeTests
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private static async Task<Guid> Join(ServerEngine engine, long player = 1)
    {
        var session = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(session));
        Check((await engine.ExecuteAsync(new JoinPlayer(session, player))).Kind == ResultKind.Applied, "join");
        return session;
    }

    private static async Task<WorldDropState> Drop(ServerEngine e, Guid session)
    {
        await e.ExecuteAsync(new DropItems(session, 0, 3, 0));
        return (await e.InspectAsync()).World.Entities!.Drops.Single();
    }

    public static async Task Color()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var b = await Join(e, 2);
        var paint = new ChangeChestAppearance(a, "starter", 0, 0);
        await e.ExecuteAsync(new OpenChest(a, "starter"));
        var before = await e.InspectAsync();
        var lease = before.ChestAccess.Single();
        await e.DrainOutboundAsync(b);
        Check((await e.ExecuteAsync(paint)).Error == ErrorCode.AccessDenied, "lease required");
        Check((await e.ExecuteAsync(paint with { SessionId = b, ChestLeaseId = lease.LeaseId })).Error == ErrorCode.ContainerBusy, "foreign lease");
        paint = paint with { ChestLeaseId = lease.LeaseId };
        foreach (int invalid in new[] { -1, 0x1000000 })
            Check((await e.ExecuteAsync(paint with { ColorRgb = invalid })).Error == ErrorCode.InvalidPayload, "invalid color");
        Check((await e.ExecuteAsync(paint)).Kind == ResultKind.Applied, "black is distinct from default");
        var after = await e.InspectAsync();
        Check(after.World.Revision == before.World.Revision + 1 && after.ChestAccess.Single() == lease
            && after.World.Entities!.Inventories.SequenceEqual(before.World.Entities!.Inventories), "only appearance changed");
        Check((await e.DrainOutboundAsync(b)).Single().Payload is EventUpdate
            { Event.Payload: ChestAppearanceChanged { PlayerId: 1, Before.ColorRgb: null, After.ColorRgb: 0, After.Version: 1 } }, "appearance replication");
        await e.ExecuteAsync(new CloseChest(a, "starter", lease.LeaseId));
        paint = paint with { ExpectedChestVersion = 1 };
        Check((await e.ExecuteAsync(paint)).Error == ErrorCode.AccessDenied, "stale lease");
        paint = paint with { ChestLeaseId = null };
        Check((await e.ExecuteAsync(paint)).Kind == ResultKind.NoChange, "same color");
        Check((await e.ExecuteAsync(paint with { ColorRgb = null })).Kind == ResultKind.Applied, "reset");
        paint = paint with { ExpectedChestVersion = 2, ColorRgb = 0xffffff };
        var race = await Task.WhenAll(e.ExecuteAsync(paint), e.ExecuteAsync(paint with { SessionId = b, ColorRgb = 1 }));
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Any(r => r.Error == ErrorCode.StaleEntity), "one color wins");
        Check((await e.ExecuteAsync(new MoveChest(a, "starter", new(1, 2), 2))).Error == ErrorCode.StaleEntity, "old move rejected");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(3, 3), 2, 0));
        Check((await e.ExecuteAsync(paint with { ExpectedChestVersion = 3 })).Error == ErrorCode.OutOfReach, "different scene");
    }

    public static async Task Relocation()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var b = await Join(e, 2);
        var d = await Drop(e, a);
        await e.ExecuteAsync(new SetDropClaim(a, d.Id, 0, true));
        var before = (await e.InspectAsync()).World;
        var original = before.Entities!.Drops.Single();
        await e.DrainOutboundAsync(b);
        var move = new MoveWorldDrop(d.Id, new(9.25, 8), 1);
        foreach (var invalid in new Position[] { new(-1, 2), new(16, 0), new(0, double.NaN), new(double.PositiveInfinity, 0) })
            Check((await e.MoveWorldDropAsync(move with { Position = invalid })).Error == ErrorCode.InvalidPayload, "bad coordinates");
        Check((await e.MoveWorldDropAsync(move with { Position = d.Position })).Kind == ResultKind.NoChange, "same position");
        Check((await e.MoveWorldDropAsync(move)).Kind == ResultKind.Applied, "relocate");
        var after = (await e.InspectAsync()).World;
        var moved = after.Entities!.Drops.Single();
        Check(moved == (original with { Position = move.Position, Version = 2 }) && after.Revision == before.Revision + 1, "preserve deadlines, source and stack");
        Check((await e.DrainOutboundAsync(b)).Single().Payload is EventUpdate { Event.Payload: WorldDropPositionChanged change }
            && change.Before == original && change.After == moved, "replicated positions");
        Check((await e.MoveWorldDropAsync(move)).Error == ErrorCode.StaleEntity, "old move");
        var pickup = new PickUpDrop(a, d.Id, 0, 1, 2, 1);
        Check((await e.ExecuteAsync(pickup)).Error == ErrorCode.OutOfReach, "old position unreachable");
        await e.ExecuteAsync(new ApplyPlayerMovement(a, move.Position, 2, 0, 0));
        Check((await e.ExecuteAsync(pickup)).Kind == ResultKind.Applied, "pickup at destination");
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(14)));
        Check((await e.InspectAsync()).World.Entities!.Drops.Single() is { Claim: null, Version: 4, Item.Quantity: 2 }, "claim timeout preserved");
    }

    public static async Task Race()
    {
        foreach (bool moveFirst in new[] { true, false })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore());
            var a = await Join(e);
            var d = await Drop(e, a);
            Task<CommandResult> Move() => e.MoveWorldDropAsync(new(d.Id, new(8, 8), 0));
            Task<CommandResult> Pick() => e.ExecuteAsync(new PickUpDrop(a, d.Id, 0, 3, 0, 1));
            var results = moveFirst ? await Task.WhenAll(Move(), Pick()) : await Task.WhenAll(Pick(), Move());
            Check(results[0].Kind == ResultKind.Applied && results[1].Error == (moveFirst ? ErrorCode.StaleEntity : ErrorCode.InvalidDrop), "one commit");
            var entities = (await e.InspectAsync()).World.Entities!;
            Check(entities.Inventories.Single(i => i.Id == "player:1").Slots[0]!.Quantity
                + entities.Drops.Sum(x => x.Item.Quantity) == 10, "wood conserved");
        }
    }

    public static async Task Persistence()
    {
        string dir = Path.Combine(Path.GetTempPath(), "valley-entity-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var legacy = InitialWorld.Create() with { SchemaVersion = 7 };
            await store.WriteAsync(Guid.NewGuid(), legacy);
            await using (var first = await ServerEngine.CreateAsync(store))
            {
                var w = (await first.InspectAsync()).World;
                Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == 1 && w.Entities!.Chests.Single().ColorRgb is null, "default color migration");
                var a = await Join(first);
                var d = await Drop(first, a);
                await first.MoveWorldDropAsync(new(d.Id, new(4.5, 5), 0));
                await first.ExecuteAsync(new ChangeChestAppearance(a, "starter", 0x123456, 0));
                await first.ResizeContainerAsync(new("starter", 12, 1, 0));
                await first.ExecuteAsync(new MoveChest(a, "starter", new(1, 2), 2));
            }
            await using var second = await ServerEngine.CreateAsync(store);
            var session = await Join(second);
            var baseline = (await second.DrainOutboundAsync(session)).Select(m => m.Payload).OfType<JoinBaseline>().Single();
            var entities = baseline.World.Entities!;
            var chest = entities.Chests.Single();
            Check(chest.ColorRgb == 0x123456 && chest.Version == 3 && entities.Drops.Single().Position == new Position(4.5, 5), "baseline restored");
            try
            {
                var stored = (await second.InspectAsync()).World;
                InitialWorld.Validate(stored with { Entities = stored.Entities! with { Chests = [chest with { ColorRgb = -1 }] } });
                throw new Exception("invalid persisted color accepted");
            }
            catch (InvalidDataException) { }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
