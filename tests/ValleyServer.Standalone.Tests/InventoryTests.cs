using System.Collections.Immutable;
using ValleyServer.Standalone;

static class InventoryTests
{
    private static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    private static async Task<Guid> Connect(ServerEngine server, long player = 1)
    {
        var id = Guid.NewGuid();
        await server.ExecuteAsync(new OpenSession(id));
        Check((await server.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        await server.DrainOutboundAsync(id);
        return id;
    }
    private static InventoryState Inventory(ServerView view, string id) => view.World.Entities!.Inventories.Single(i => i.Id == id);
    private static int Total(ServerView view, string definition = "wood") => view.World.Entities!.Inventories
        .SelectMany(i => i.Slots).Where(s => s?.DefinitionId == definition).Sum(s => s!.Quantity);
    private static async Task<TransferItems> Request(ServerEngine server, Guid session, string source, int from, string target, int to, int amount)
    {
        var view = await server.InspectAsync();
        return new(session, source, from, target, to, amount, Inventory(view, source).Version,
            Inventory(view, target).Version, view.ChestAccess.FirstOrDefault(l => l.SessionId == session)?.LeaseId);
    }
    public static async Task Bulk()
    {
        await using var engine = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(engine);
        var b = await Connect(engine, 2);
        await FarmFixture.Apply(engine, new OpenChest(a, "starter"));
        var access = (await engine.GetOpenChestAsync(a))!;
        var lease = access.LeaseId;
        var initial = await engine.InspectAsync();
        var hoe = access.Inventory.Slots[1];
        var deposit = new DepositChestStacks(a, "starter", lease, 0, 0,
            [new(0, 0, 4), new(1, 2, 3), new(0, 3, 2)]);
        await FarmFixture.RejectWith(engine, deposit with { SessionId = b }, ErrorCode.AccessDenied);
        await FarmFixture.RejectWith(engine, deposit with { LeaseId = Guid.NewGuid() }, ErrorCode.AccessDenied);
        await FarmFixture.RejectWith(engine, deposit with { ExpectedBackpackVersion = 1 }, ErrorCode.StaleInventory);
        await FarmFixture.RejectWith(engine, deposit with { Moves = [new(0, 0, 4), new(0, 3, 7)] }, ErrorCode.InsufficientItems);
        await FarmFixture.RejectWith(engine, deposit with { Moves = [new(0, 0, 4), new(1, 0, 1)] }, ErrorCode.IncompatibleStack);
        await FarmFixture.RejectWith(engine, deposit with { Moves = [new(0, 0, 4), new(1, 99, 1)] }, ErrorCode.InvalidSlot);
        Check(!(await engine.EventsAsync()).Any(e => e.Payload is ItemsTransferred) &&
            (await engine.GetOpenChestAsync(a))!.Inventory == access.Inventory, "rejected edit applied partially");

        var results = await Task.WhenAll(engine.ExecuteAsync(deposit), engine.ExecuteAsync(deposit));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 &&
            results.Count(r => r.Error == ErrorCode.StaleInventory) == 1, "bulk replay");
        var facts = (await engine.EventsAsync()).Where(e => e.Payload is ItemsTransferred).ToArray();
        var current = await engine.InspectAsync();
        Check(current.World.Revision == initial.World.Revision + 1 && facts.Length == 3 &&
            facts.All(e => e.WorldRevision == current.World.Revision && e.CausationId == facts[0].CausationId) &&
            Inventory(current, "player:1").Slots[0]?.Quantity == 4 && Inventory(current, "player:1").Slots[1]?.Quantity == 2 &&
            Inventory(current, access.Inventory.Id).Version == 3 && Total(initial) == Total(current), "atomic transfer");
        var external = (await engine.DrainOutboundAsync(b)).Select(e => e.Payload).OfType<EventUpdate>()
            .Select(e => e.Event.Payload).OfType<ItemsTransferred>();
        Check(external.All(e => e.Changes.All(c => c.InventoryId == access.Inventory.Id) &&
            e.Versions.All(v => v.InventoryId == access.Inventory.Id)), "other player's bag was exposed");
        var layout = new ReorderChest(a, "starter", lease, 3, [new(1, 0, 1), new(0, 1, 9), new(3, 1, 2)]);
        await FarmFixture.RejectWith(engine, layout with { Moves = [new(1, 0, 1), new(1, 2, 1)] }, ErrorCode.InsufficientItems);
        await FarmFixture.Apply(engine, layout);
        var sorted = (await engine.GetOpenChestAsync(a))!.Inventory;
        Check(sorted.Version == 4 && sorted.Slots[0] == hoe && sorted.Slots[1]?.Quantity == 11 &&
            sorted.Slots[3] == null, "instance identity or merge");
        var take = new WithdrawChestStacks(a, "starter", lease, 4, 3, [new(1, 11), new(2, 3), new(0, 1)], 2);
        await FarmFixture.RejectWith(engine, take, ErrorCode.InventoryFull);
        await FarmFixture.RejectWith(engine, take with { Stacks = [new(1, 1), new(1, 1)] }, ErrorCode.InvalidPayload);
        await FarmFixture.RejectWith(engine, take with { Stacks = [new(1, 1), new(2, 0)] }, ErrorCode.InvalidPayload);
        Check((await engine.GetOpenChestAsync(a))!.Inventory == sorted, "failed take changed stock");
        await FarmFixture.Apply(engine, new CloseChest(a, "starter", lease));
        await FarmFixture.Apply(engine, new OpenChest(a, "starter"));
        await FarmFixture.RejectWith(engine, take with { VisibleBackpackSlots = 12 }, ErrorCode.AccessDenied);
        await FarmFixture.Apply(engine, take with { VisibleBackpackSlots = 12,
            LeaseId = (await engine.GetOpenChestAsync(a))!.LeaseId });
        var end = await engine.InspectAsync();
        var bag = Inventory(end, "player:1");
        Check(bag.Slots[0]?.Quantity == 15 && bag.Slots[1]?.Quantity == 5 && bag.Slots[2] == hoe &&
            Inventory(end, sorted.Id).Slots.All(s => s == null) && Total(end) == Total(initial) &&
            end.World.ItemFlows!.Count == 0, "invalid batch outcome");
        InitialWorld.Validate(end.World);
    }

    public static async Task Transfer()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Connect(server);
        var beforeOpen = await server.InspectAsync();
        await server.ExecuteAsync(new OpenChest(id, "starter"));
        Check((await server.InspectAsync()).World.Revision == beforeOpen.World.Revision, "opening does not dirty business state");
        var request = await Request(server, id, "player:1", 0, "chest:starter", 0, 4);
        var before = await server.InspectAsync();
        Check((await server.ExecuteAsync(request)).Kind == ResultKind.Applied, "deposit");
        var after = await server.InspectAsync();
        Check(Total(before) == Total(after), "quantity conserved");
        Check(Inventory(after, "player:1").Slots[0]!.Quantity == 6 && Inventory(after, "chest:starter").Slots[0]!.Quantity == 9, "both sides updated");
        Check(after.World.Revision == before.World.Revision + 1, "one world commit");
        Check((await server.ExecuteAsync(request)).Error == ErrorCode.StaleInventory, "replayed transfer rejected");
        Check(Inventory(before, "player:1").Slots[0]!.Quantity == 10, "old view immutable");
        await server.ExecuteAsync(await Request(server, id, "player:1", 0, "player:1", 2, 3));
        var split = await server.InspectAsync();
        Check(Inventory(split, "player:1").Version == 2, "same inventory version increments once");
        await server.ExecuteAsync(await Request(server, id, "player:1", 2, "player:1", 0, 3));
        Check(Inventory(await server.InspectAsync(), "player:1").Slots[2] is null, "empty stacks represented by null");
        await server.ExecuteAsync(await Request(server, id, "chest:starter", 1, "player:1", 3, 1));
        Check(Inventory(await server.InspectAsync(), "chest:starter").Slots[1] is null, "withdraw entire stack");
        var transfer = (await server.EventsAsync()).Select(e => e.Payload).OfType<ItemsTransferred>().First();
        Check(transfer.Changes.Length == 2 && transfer.Versions.Length == 2, "event contains atomic slot changes and versions");
        var output = await server.DrainOutboundAsync(id);
        Check(output[0].Payload is ChestInventoryBaseline, "open baseline before transfer events");
    }
    public static async Task Rejections()
    {
        var world = InitialWorld.Create();
        var entities = world.Entities!;
        var chest = entities.Inventories.Single(i => i.Id == "chest:starter");
        world = world with { Entities = entities with { Inventories = entities.Inventories.Replace(chest,
            chest with { Slots = chest.Slots.SetItem(0, new("wood", 98)).SetItem(2, new("wood", 1, ItemQuality.Gold)) }) } };
        await using var server = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var id = await Connect(server);
        var locked = await Request(server, id, "player:1", 0, "chest:starter", 0, 1);
        Check((await server.ExecuteAsync(locked)).Error == ErrorCode.AccessDenied, "opening required");
        await server.ExecuteAsync(new OpenChest(id, "starter"));
        var request = await Request(server, id, "player:1", 0, "chest:starter", 0, 2);
        var before = await server.InspectAsync();
        var cases = new (TransferItems, ErrorCode)[]
        {
            (request, ErrorCode.InventoryFull),
            (request with { Quantity = 0 }, ErrorCode.InvalidPayload),
            (request with { Quantity = -1 }, ErrorCode.InvalidPayload),
            (request with { Quantity = 100 }, ErrorCode.InsufficientItems),
            (request with { SourceSlot = -1 }, ErrorCode.InvalidSlot),
            (request with { TargetSlot = 999 }, ErrorCode.InvalidSlot),
            (request with { SourceSlot = 11 }, ErrorCode.InsufficientItems),
            (request with { TargetSlot = 1 }, ErrorCode.IncompatibleStack),
            (request with { TargetSlot = 2 }, ErrorCode.IncompatibleStack),
            (request with { SourceInventoryId = "player:2" }, ErrorCode.AccessDenied),
            (request with { ChestLeaseId = Guid.NewGuid() }, ErrorCode.AccessDenied)
        };
        foreach (var (command, error) in cases) Check((await server.ExecuteAsync(command)).Error == error, "rejected with " + error);
        var after = await server.InspectAsync();
        Check(before.World.Revision == after.World.Revision && Total(before) == Total(after), "rejections preserve state");
        Check(!(await server.EventsAsync()).Any(e => e.Payload is ItemsTransferred), "no false transfer event");
    }
    public static async Task TransferRace()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Connect(server);
        await server.ExecuteAsync(new OpenChest(id, "starter"));
        var request = await Request(server, id, "player:1", 0, "chest:starter", 0, 3);
        var before = await server.InspectAsync();
        var results = await Task.WhenAll(server.ExecuteAsync(request), server.ExecuteAsync(request));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1
            && results.Count(r => r.Error == ErrorCode.StaleInventory) == 1, "one commit for same expected versions");
        var after = await server.InspectAsync();
        Check(Total(before) == Total(after) && after.World.Revision == before.World.Revision + 1, "single conservative transaction");
        var sameSlot = await Request(server, id, "player:1", 0, "player:1", 0, 1);
        Check((await server.ExecuteAsync(sameSlot)).Kind == ResultKind.NoChange, "same slot has no effect");
        Check((await server.InspectAsync()).World.Revision == after.World.Revision, "same slot doesn't dirty state");
    }
    public static async Task Leases()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(server); var b = await Connect(server, 2);
        var results = await Task.WhenAll(server.ExecuteAsync(new OpenChest(a, "starter")), server.ExecuteAsync(new OpenChest(b, "starter")));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Count(r => r.Error == ErrorCode.ContainerBusy) == 1, "exclusive open");
        var lease = (await server.InspectAsync()).ChestAccess.Single();
        var winner = lease.SessionId;
        Check((await server.ExecuteAsync(new OpenChest(winner, "starter"))).Kind == ResultKind.NoChange, "duplicate open");
        var staleTransfer = await Request(server, winner, winner == a ? "player:1" : "player:2", 0, "chest:starter", 0, 1);
        await server.ExecuteAsync(new CloseChest(winner, "starter", lease.LeaseId));
        await server.ExecuteAsync(new OpenChest(winner, "starter"));
        Check((await server.ExecuteAsync(new CloseChest(winner, "starter", lease.LeaseId))).Error == ErrorCode.AccessDenied, "old close cannot release new lease");
        Check((await server.ExecuteAsync(staleTransfer)).Error == ErrorCode.AccessDenied, "old transfer cannot use new lease even if version unchanged");
    }
    public static async Task Cleanup()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Connect(server);
        await server.ExecuteAsync(new OpenChest(id, "starter"));
        await server.ExecuteAsync(new ApplyPlayerMovement(id, new(10, 10), 2, 0, 0));
        Check((await server.InspectAsync()).ChestAccess.Length == 0, "moving away releases lock");
        Check((await server.ExecuteAsync(new OpenChest(id, "starter"))).Error == ErrorCode.OutOfReach, "distance checked");
        await server.ExecuteAsync(new ApplyPlayerMovement(id, new(2, 2), 2, 1, 0));
        await server.ExecuteAsync(new OpenChest(id, "starter"));
        await server.ExecuteAsync(new ChangePlayerLocation(id, "Farm", new(3, 3), 2, 0));
        Check((await server.InspectAsync()).ChestAccess.Length == 0, "warp releases lock");
        Check((await server.ExecuteAsync(new OpenChest(id, "starter"))).Error == ErrorCode.OutOfReach, "same coordinates in other map denied");
        await server.ExecuteAsync(new ChangePlayerLocation(id, "Cabin", new(2, 2), 2, 1));
        await server.ExecuteAsync(new OpenChest(id, "starter"));
        await server.ExecuteAsync(new LeavePlayer(id));
        var fresh = await Connect(server);
        await server.ExecuteAsync(new OpenChest(fresh, "starter"));
        await server.ExecuteAsync(new LeavePlayer(id));
        Check((await server.InspectAsync()).ChestAccess.Single().SessionId == fresh, "stale disconnect cannot release new lease");
    }
    public static async Task Lifecycle()
    {
        await using (var server = await ServerEngine.CreateAsync(new MemoryStore(), new() { OutboundCapacity = 2 }))
        {
            var id = await Connect(server);
            await server.ExecuteAsync(new OpenChest(id, "starter")); // fills output
            await server.ExecuteAsync(new ApplyPlayerMovement(id, new(2.5, 2), 2, 0, 0));
            Check((await server.InspectAsync()).ChestAccess.Length == 0, "overflow disconnect releases lock");
        }
        var world = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using (var server = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world))
        {
            var id = await Connect(server);
            await server.ExecuteAsync(new OpenChest(id, "starter"));
            await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
            Check((await server.InspectAsync()).ChestAccess.Length == 0, "day boundary releases lock");
            Check((await server.ExecuteAsync(new OpenChest(id, "starter"))).Error == ErrorCode.InvalidPhase, "cannot reopen during transition");
        }
    }
    public static async Task Persistence()
    {
        var gate = new GateStore();
        var server = await ServerEngine.CreateAsync(gate);
        var id = await Connect(server);
        await server.ExecuteAsync(new OpenChest(id, "starter"));
        var save = server.SaveAsync(); var job = await gate.Next();
        await server.ExecuteAsync(await Request(server, id, "player:1", 0, "chest:starter", 0, 4));
        Check(job.Snapshot.Entities!.Inventories.Single(i => i.Id == "player:1").Slots[0]!.Quantity == 10, "save isolation");
        job.Finish.TrySetResult(); await save;
        Check((await server.InspectAsync()).Save.Dirty, "later transfer remains dirty");
        var stop = server.ShutdownAsync(); var final = await gate.Next();
        Check((await server.InspectAsync()).ChestAccess.Length == 0, "shutdown releases lock");
        final.Finish.TrySetResult(); await stop; await server.DisposeAsync();
        string folder = Path.Combine(Path.GetTempPath(), "valley-items-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(folder);
            await store.WriteAsync(Guid.NewGuid(), final.Snapshot);
            await using var restarted = await ServerEngine.CreateAsync(store);
            var view = await restarted.InspectAsync();
            Check(view.ChestAccess.Length == 0, "leases never restored");
            Check(Inventory(view, "player:1").Slots[0]!.Quantity == 6 && Inventory(view, "chest:starter").Slots[0]!.Quantity == 9, "inventory persisted");
            var rejoined = await Connect(restarted);
            Check((await restarted.ExecuteAsync(new OpenChest(rejoined, "starter"))).Kind == ResultKind.Applied, "reopen after restart");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
    public static async Task Migration()
    {
        var legacy = InitialWorld.Create() with { SchemaVersion = 1, Entities = null, Revision = 8 };
        var store = new MemoryStore { Snapshot = legacy };
        await using var server = await ServerEngine.CreateAsync(store);
        var view = await server.InspectAsync();
        Check(view.World.SchemaVersion == InitialWorld.CurrentSchema && view.World.Revision == 9 && view.Save.Dirty, "migration changes version and marks dirty");
        Check(view.World.Entities!.Chests.Length == 0 && view.World.Entities.Inventories.All(i => i.Slots.All(s => s is null)), "migration grants no items");
        await server.SaveAsync();
        Check(store.Snapshot!.SchemaVersion == InitialWorld.CurrentSchema, "writes upgraded schema");
    }
    public static Task Validation()
    {
        var world = InitialWorld.Create(); var entities = world.Entities!;
        var inventory = entities.Inventories[0];
        var invalid = new[]
        {
            world with { Entities = null },
            world with { Entities = entities with { Inventories = entities.Inventories.RemoveAt(0) } },
            world with { Entities = entities with { Chests = entities.Chests.Add(entities.Chests[0] with { Id = "duplicate-tile" }) } },
            world with { Entities = entities with { Inventories = entities.Inventories.SetItem(0, inventory with { Slots = inventory.Slots.SetItem(0, new("wood", 100)) }) } },
            world with { Entities = entities with { Inventories = entities.Inventories.SetItem(0, inventory with { Slots = inventory.Slots.SetItem(0, new("missing", 1)) }) } },
            world with { Entities = entities with { Inventories = entities.Inventories.SetItem(0, inventory with { Slots = inventory.Slots.SetItem(0, new("wood", 1, (ItemQuality)99)) }) } },
            world with { Entities = entities with { Inventories = entities.Inventories.Add(InventoryModel.EmptyInventory("orphan")) } }
        };
        foreach (var snapshot in invalid)
        {
            try { InitialWorld.Validate(snapshot); throw new Exception("invalid graph accepted"); }
            catch (InvalidDataException) { }
        }
        return Task.CompletedTask;
    }
}
