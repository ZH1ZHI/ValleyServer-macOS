using System.Collections.Immutable;
using System.Text.Json;
using ValleyServer.Standalone;

static class ChestTests
{
    private static void Check(bool condition, string reason) { if (!condition) throw new Exception(reason); }
    private static async Task<Guid> Connect(ServerEngine server, long playerId = 1, bool drain = true)
    {
        Guid id = Guid.NewGuid();
        await server.ExecuteAsync(new OpenSession(id));
        Check((await server.ExecuteAsync(new JoinPlayer(id, playerId))).Kind == ResultKind.Applied, "join");
        if (drain) await server.DrainOutboundAsync(id);
        return id;
    }
    private static InventoryState Inventory(ServerView view, string id = "player:1") => view.World.Entities!.Inventories.Single(i => i.Id == id);
    private static ChestState Chest(ServerView view, string id) => view.World.Entities!.Chests.Single(c => c.Id == id);
    private static int ChestUnits(ServerView view) => view.World.Entities!.Chests.Length
        + view.World.Entities.Inventories.SelectMany(i => i.Slots).Where(s => s?.DefinitionId == "chest").Sum(s => s!.Quantity);
    private static string Snapshot(ServerView view) => JsonSerializer.Serialize(view.World);
    private static async Task<ChestState> Place(ServerEngine server, Guid session, Position? position = null)
    {
        var before = await server.InspectAsync();
        Check((await server.ExecuteAsync(new PlaceChest(session, 4, position ?? new(1, 2), Inventory(before).Version))).Kind == ResultKind.Applied, "place");
        return (await server.InspectAsync()).World.Entities!.Chests.Single(c => !before.World.Entities!.Chests.Any(old => old.Id == c.Id));
    }
    private static RemoveChest Remove(ServerView view, Guid session, string id, int target = 4)
    {
        var chest = Chest(view, id);
        return new(session, id, target, chest.Version, Inventory(view, chest.InventoryId).Version, Inventory(view).Version);
    }
    private static async Task<CommandResult> Transfer(ServerEngine server, Guid session, string sourceId, int sourceSlot, string targetId, int targetSlot, int amount)
    {
        var view = await server.InspectAsync();
        return await server.ExecuteAsync(new TransferItems(session, sourceId, sourceSlot, targetId, targetSlot, amount,
            Inventory(view, sourceId).Version, Inventory(view, targetId).Version,
            view.ChestAccess.Single(l => l.SessionId == session).LeaseId));
    }
    private static async Task Close(ServerEngine server, Guid session, string id)
    {
        var lease = (await server.InspectAsync()).ChestAccess.Single(l => l.ChestId == id);
        await server.ExecuteAsync(new CloseChest(session, id, lease.LeaseId));
    }
    public static async Task ToolInteraction()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var session = await Connect(server);
        var chest = await Place(server, session);
        long epoch = (await server.InspectAsync()).OnlinePlayers.Single().MovementEpoch;
        var hit = new HitChest(session, chest.Id, chest.Version, epoch, 12);
        Check((await server.ExecuteAsync(hit)).Error == ErrorCode.InvalidTool, "require active tool");
        await server.ExecuteAsync(new OpenChest(session, "starter"));
        Check((await Transfer(server, session, "chest:starter", 1, "player:1", 2, 1)).Kind == ResultKind.Applied, "take tool");
        await Close(server, session, "starter");
        await server.ExecuteAsync(new SelectActiveItem(session, 2, Inventory(await server.InspectAsync()).Version));
        Check((await server.ExecuteAsync(hit with { ExpectedMovementEpoch = epoch + 1 })).Error == ErrorCode.StaleUpdate, "epoch");
        Check((await server.ExecuteAsync(hit with { VisibleSlots = 2 })).Error == ErrorCode.InvalidTool, "hidden tool");
        await server.ExecuteAsync(new OpenChest(session, chest.Id));
        Check((await Transfer(server, session, "player:1", 0, chest.InventoryId, 0, 3)).Kind == ResultKind.Applied, "fill chest");
        Check((await server.ExecuteAsync(hit)).Error == ErrorCode.ContainerBusy, "locked chest");
        await Close(server, session, chest.Id);
        var before = await server.InspectAsync();
        Check((await server.ExecuteAsync(hit with { AllowPush = false })).Error == ErrorCode.PositionBlocked,
            "cannot push into furniture");
        Check((await server.ExecuteAsync(hit)).Kind == ResultKind.Applied, "push");
        var after = await server.InspectAsync();
        Check(Chest(after, chest.Id).Position == new Position(0, 2)
            && Inventory(after, chest.InventoryId) == Inventory(before, chest.InventoryId), "push one tile, preserve items");
        Check((await server.ExecuteAsync(hit)).Error == ErrorCode.StaleEntity, "reject push replay");
        Check((await server.ExecuteAsync(hit with { ExpectedChestVersion = 1 })).Error == ErrorCode.OutOfReach, "remote chest");
        var empty = await Place(server, session);
        Check((await server.ExecuteAsync(hit with { ChestId = empty.Id })).Kind == ResultKind.Applied, "recover empty chest");
        after = await server.InspectAsync();
        Check(Inventory(after).Slots.Any(i => i is { DefinitionId: "chest", Quantity: 1 })
            && ChestUnits(after) == ChestUnits(before) && !after.World.Entities!.Chests.Any(c => c.Id == empty.Id), "conserved");
        InitialWorld.Validate(after.World);
    }

    public static async Task Placement()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Connect(server);
        var before = await server.InspectAsync();
        var chest = await Place(server, id);
        var after = await server.InspectAsync();
        Check(Inventory(after).Slots[4]!.Quantity == 1 && Inventory(after).Version == Inventory(before).Version + 1, "one item deducted");
        Check(chest.Version == 0 && chest.ReturnItem == new ItemStack("chest", 1), "entity metadata");
        Check(Inventory(after, chest.InventoryId).Slots.Length == 8 && Inventory(after, chest.InventoryId).Slots.All(s => s is null), "empty inventory created");
        Check(after.World.Revision == before.World.Revision + 1 && ChestUnits(before) == ChestUnits(after), "atomic conserved transaction");
        Check(Inventory(before).Slots[4]!.Quantity == 2, "prior snapshot unchanged");
        var evt = (await server.EventsAsync()).Single(e => e.Payload is ChestPlaced);
        var payload = (ChestPlaced)evt.Payload;
        Check(payload.Chest == chest && payload.ConsumedItem.Before!.Quantity == 2 && payload.ConsumedItem.After!.Quantity == 1, "complete event");
        Check((await server.DrainOutboundAsync(id)).Single().Payload is EventUpdate { Event.Payload: ChestPlaced }, "one synchronization fact");
        InitialWorld.Validate(after.World);
    }
    public static async Task PlacementRejections()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Connect(server); await Connect(server, 2);
        var before = await server.InspectAsync();
        var request = new PlaceChest(id, 4, new(1, 2), Inventory(before).Version);
        var cases = new (PlaceChest, ErrorCode)[]
        {
            (request with { Position = new(3, 3) }, ErrorCode.PositionBlocked),
            (request with { Position = new(2, 2) }, ErrorCode.PositionBlocked),
            (request with { Position = new(3, 2) }, ErrorCode.PositionBlocked),
            (request with { Position = new(1.2, 2) }, ErrorCode.InvalidPayload),
            (request with { Position = new(double.NaN, 2) }, ErrorCode.InvalidPayload),
            (request with { Position = new(double.PositiveInfinity, 2) }, ErrorCode.InvalidPayload),
            (request with { Position = new(-1, 2) }, ErrorCode.InvalidPayload),
            (request with { Position = new(16, 2) }, ErrorCode.InvalidPayload),
            (request with { Position = new(10, 10) }, ErrorCode.OutOfReach),
            (request with { SourceSlot = 0 }, ErrorCode.NotPlaceable),
            (request with { SourceSlot = 11 }, ErrorCode.InsufficientItems),
            (request with { SourceSlot = 12 }, ErrorCode.InvalidSlot),
            (request with { SourceSlot = -1 }, ErrorCode.InvalidSlot),
            (request with { ExpectedBackpackVersion = -1 }, ErrorCode.StaleInventory),
            (request with { SessionId = Guid.NewGuid() }, ErrorCode.InvalidSession)
        };
        foreach (var (command, code) in cases) Check((await server.ExecuteAsync(command)).Error == code, "reject " + code);
        Check(Snapshot(before) == Snapshot(await server.InspectAsync()), "all rejections preserve world");
        Check(!(await server.EventsAsync()).Any(e => e.Payload is ChestPlaced), "no false success");
    }
    public static async Task PlacementRace()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(server); var b = await Connect(server, 2);
        var request = new PlaceChest(a, 4, new(2, 3), 0);
        var results = await Task.WhenAll(server.ExecuteAsync(request), server.ExecuteAsync(request with { SessionId = b }));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Count(r => r.Error == ErrorCode.PositionBlocked) == 1, "same tile reserved once");
        Check((await server.InspectAsync()).World.Entities!.Chests.Count(c => c.Position == new Position(2, 3)) == 1, "unique entity");
        var result = await server.ExecuteAsync(request);
        Check(result.Kind == ResultKind.Rejected, "duplicate request cannot create another chest");
        var view = await server.InspectAsync();
        Check(ChestUnits(view) == 5, "placement race conserves chest items");
    }
    public static async Task Movement()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Connect(server);
        var chest = await Place(server, id);
        await server.ExecuteAsync(new OpenChest(id, chest.Id));
        await Transfer(server, id, "player:1", 0, chest.InventoryId, 0, 4);
        await Close(server, id, chest.Id);
        var before = await server.InspectAsync();
        var move = new MoveChest(id, chest.Id, new(1, 3), 0);
        Check((await server.ExecuteAsync(move)).Kind == ResultKind.Applied, "move closed full box");
        var after = await server.InspectAsync();
        var moved = Chest(after, chest.Id);
        Check(moved.Version == 1 && moved.Position == new Position(1, 3) && moved.InventoryId == chest.InventoryId, "identity and entity version");
        Check(Inventory(before, chest.InventoryId) == Inventory(after, chest.InventoryId), "contents and inventory version preserved");
        Check((await server.ExecuteAsync(move)).Error == ErrorCode.StaleEntity, "old move rejected");
        Check((await server.ExecuteAsync(move with { ExpectedChestVersion = 1 })).Kind == ResultKind.NoChange, "same location no-op");
        Check((await server.ExecuteAsync(move with { ExpectedChestVersion = 1, Position = new(3, 3) })).Error == ErrorCode.PositionBlocked, "occupied target rejected");
        Check((await server.ExecuteAsync(move with { ExpectedChestVersion = 1, Position = new(1.5, 3) })).Error == ErrorCode.InvalidPayload, "fractional target rejected");
        var replacement = await Place(server, id, chest.Position);
        Check(replacement.Id != chest.Id, "old occupancy freed");
        Check((await server.EventsAsync()).Count(e => e.Payload is ChestMoved) == 1, "one move event");
    }
    public static async Task Access()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(server); var b = await Connect(server, 2);
        var chest = await Place(server, a, new(2, 3));
        await server.ExecuteAsync(new OpenChest(b, chest.Id));
        var before = await server.InspectAsync();
        Check((await server.ExecuteAsync(new MoveChest(a, chest.Id, new(1, 3), 0))).Error == ErrorCode.ContainerBusy, "other player's lease prevents movement");
        Check((await server.ExecuteAsync(Remove(before, a, chest.Id))).Error == ErrorCode.ContainerBusy, "other player's lease prevents removal");
        Check((await server.ExecuteAsync(new MoveChest(b, chest.Id, new(4, 3), 0))).Error == ErrorCode.ContainerBusy, "own lease also prevents movement");
        Check(Snapshot(before) == Snapshot(await server.InspectAsync()), "lease rejection unchanged");
        await server.ExecuteAsync(new LeavePlayer(b));
        Check((await server.InspectAsync()).ChestAccess.Length == 0, "lease released by disconnect");
        await server.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 0));
        Check((await server.ExecuteAsync(new MoveChest(a, chest.Id, new(1, 3), 0))).Error == ErrorCode.OutOfReach, "cross-map movement denied");
        Check((await server.ExecuteAsync(Remove(await server.InspectAsync(), a, chest.Id))).Error == ErrorCode.OutOfReach, "cross-map removal denied");
        await server.ExecuteAsync(new ChangePlayerLocation(a, "Cabin", new(2, 2), 2, 1));
        await server.ExecuteAsync(new AdvanceSimulation(TimeSpan.Zero));
        Check((await server.ExecuteAsync(new MoveChest(a, chest.Id, new(1, 3), 0))).Kind == ResultKind.Applied, "closed chest accessible after holder leaves");
    }
    public static async Task Removal()
    {
        var world = InitialWorld.Create();
        var backpack = world.Entities!.Inventories[0];
        world = world with { Entities = world.Entities with { Inventories = world.Entities.Inventories.SetItem(0,
            backpack with { Slots = backpack.Slots.SetItem(4, new("chest", 1, ItemQuality.Gold)) }) } };
        await using var server = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var id = await Connect(server);
        var chest = await Place(server, id);
        Check(Inventory(await server.InspectAsync()).Slots[4] is null, "whole stack removed on place");
        var before = await server.InspectAsync();
        var request = Remove(before, id, chest.Id);
        Check((await server.ExecuteAsync(request)).Kind == ResultKind.Applied, "remove empty chest");
        var after = await server.InspectAsync();
        Check(after.World.Entities!.Chests.All(c => c.Id != chest.Id) && after.World.Entities.Inventories.All(i => i.Id != chest.InventoryId), "no orphan inventory");
        Check(Inventory(after).Slots[4] == new ItemStack("chest", 1, ItemQuality.Gold), "exact quality returned");
        Check(after.World.Revision == before.World.Revision + 1, "single removal commit");
        Check((await server.ExecuteAsync(request)).Error == ErrorCode.InvalidContainer, "removal replay rejected");
        Check((await server.ExecuteAsync(new OpenChest(id, chest.Id))).Error == ErrorCode.InvalidContainer, "removed object unavailable");
        var replacement = await Place(server, id, chest.Position);
        Check(replacement.Id != chest.Id && replacement.InventoryId != chest.InventoryId, "entity IDs never reused");
        Check(Inventory(await server.InspectAsync(), replacement.InventoryId).Slots.Length == 8, "replaced box capacity retained");
        Check((await server.ExecuteAsync(new MoveChest(id, chest.Id, new(1, 3), 0))).Error == ErrorCode.InvalidContainer, "old command cannot reach replacement");
        var removed = (await server.EventsAsync()).Select(e => e.Payload).OfType<ChestRemoved>().Single();
        Check(removed.RemovalVersion == 1 && removed.ReturnedItem.After!.Quality == ItemQuality.Gold, "removal event self-contained");
    }
    public static async Task RemovalRejections()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Connect(server);
        var chest = await Place(server, id);
        var before = await server.InspectAsync();
        var request = Remove(before, id, chest.Id);
        var cases = new (RemoveChest, ErrorCode)[]
        {
            (request with { TargetSlot = 0 }, ErrorCode.IncompatibleStack),
            (request with { TargetSlot = 12 }, ErrorCode.InvalidSlot),
            (request with { ExpectedChestVersion = -1 }, ErrorCode.StaleEntity),
            (request with { ExpectedChestInventoryVersion = -1 }, ErrorCode.StaleInventory),
            (request with { ExpectedBackpackVersion = -1 }, ErrorCode.StaleInventory)
        };
        foreach (var (command, error) in cases) Check((await server.ExecuteAsync(command)).Error == error, "reject " + error);
        Check(Snapshot(before) == Snapshot(await server.InspectAsync()), "failed returns preserve box and inventory");
        Check((await server.ExecuteAsync(Remove(before, id, "starter"))).Error == ErrorCode.ContainerNotEmpty, "nonempty starter cannot be removed");
        await server.ExecuteAsync(new OpenChest(id, chest.Id));
        await Transfer(server, id, "player:1", 0, chest.InventoryId, 0, 1);
        await Transfer(server, id, chest.InventoryId, 0, "player:1", 0, 1);
        await Close(server, id, chest.Id);
        // Empty again, but an old inventory version is still stale.
        var current = await server.InspectAsync();
        var staleContents = Remove(current, id, chest.Id) with { ExpectedChestInventoryVersion = 0 };
        Check((await server.ExecuteAsync(staleContents)).Error == ErrorCode.StaleInventory, "empty-again is not the same version");
        Check(!(await server.EventsAsync()).Any(e => e.Payload is ChestRemoved), "no removal success events");
        var full = InitialWorld.Create();
        var bag = full.Entities!.Inventories[0];
        var box = full.Entities.Chests[0];
        var contents = full.Entities.Inventories.Single(i => i.Id == box.InventoryId);
        full = full with { Entities = full.Entities with { Inventories = full.Entities.Inventories.Replace(bag,
            bag with { Slots = bag.Slots.SetItem(4, new("chest", 99)) }).Replace(contents,
            contents with { Slots = Enumerable.Repeat<ItemStack?>(null, contents.Slots.Length).ToImmutableArray() }) } };
        await using var fullServer = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: full);
        var fullId = await Connect(fullServer);
        var fullBefore = await fullServer.InspectAsync();
        Check((await fullServer.ExecuteAsync(Remove(fullBefore, fullId, "starter"))).Error == ErrorCode.InventoryFull, "full return slot rejects");
        Check(Snapshot(fullBefore) == Snapshot(await fullServer.InspectAsync()), "no silent destruction on failed refund");
    }
    public static async Task RemovalRace()
    {
        await using var server = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(server); var b = await Connect(server, 2);
        var chest = await Place(server, a, new(2, 3));
        var before = await server.InspectAsync();
        var removeA = Remove(before, a, chest.Id);
        var removeB = removeA with { SessionId = b, ExpectedBackpackVersion = Inventory(before, "player:2").Version };
        var results = await Task.WhenAll(server.ExecuteAsync(removeA), server.ExecuteAsync(removeB));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1, "only one refund");
        Check(ChestUnits(before) == ChestUnits(await server.InspectAsync()), "refund race conservative");
        Check((await server.EventsAsync()).Count(e => e.Payload is ChestRemoved) == 1, "one removal event");
        chest = await Place(server, a, new(2, 3));
        var requests = await Task.WhenAll(server.ExecuteAsync(new MoveChest(a, chest.Id, new(1, 3), 0)),
            server.ExecuteAsync(new MoveChest(b, chest.Id, new(4, 3), 0)));
        Check(requests.Count(r => r.Kind == ResultKind.Applied) == 1 && requests.Count(r => r.Error == ErrorCode.StaleEntity) == 1, "one move for same version");
    }
    public static async Task Persistence()
    {
        var store = new GateStore(); var server = await ServerEngine.CreateAsync(store);
        var id = await Connect(server); var chest = await Place(server, id);
        var saving = server.SaveAsync(); var job = await store.Next();
        await server.ExecuteAsync(new MoveChest(id, chest.Id, new(1, 3), 0));
        Check(job.Snapshot.Entities!.Chests.Single(c => c.Id == chest.Id).Position == new Position(1, 2), "save detached from later movement");
        job.Finish.TrySetResult(); await saving;
        Check((await server.InspectAsync()).Save.Dirty, "later movement dirty");
        var shutdown = server.ShutdownAsync(); var final = await store.Next();
        final.Finish.TrySetResult(); await shutdown; await server.DisposeAsync();
        string folder = Path.Combine(Path.GetTempPath(), "valley-chest-place-" + Guid.NewGuid().ToString("N"));
        try
        {
            var disk = new FileSnapshotStore(folder);
            await disk.WriteAsync(Guid.NewGuid(), final.Snapshot);
            await using (var loaded = await ServerEngine.CreateAsync(disk))
            {
                var fresh = await Connect(loaded, drain: false);
                var view = await loaded.InspectAsync();
                Check(Chest(view, chest.Id).Version == 1 && Chest(view, chest.Id).Position == new Position(1, 3), "moved entity restored");
                var outbound = await loaded.DrainOutboundAsync(fresh);
                var baseline = outbound.Select(m => m.Payload).OfType<JoinBaseline>().Single();
                Check(baseline.World.Entities!.Chests.Single(c => c.Id == chest.Id).Position == new Position(1, 3), "rejoin baseline reflects moved entity");
                Check((await loaded.ExecuteAsync(new PlaceChest(fresh, 4, new(1, 3), Inventory(view).Version))).Error == ErrorCode.PositionBlocked, "occupancy rebuilt");
                await loaded.ExecuteAsync(Remove(view, fresh, chest.Id));
                await loaded.SaveAsync();
            }
            await using var afterRemoval = await ServerEngine.CreateAsync(disk);
            var rejoined = await Connect(afterRemoval);
            var restored = await afterRemoval.InspectAsync();
            Check(restored.World.Entities!.Chests.All(c => c.Id != chest.Id) && restored.World.Entities.Inventories.All(i => i.Id != chest.InventoryId), "removed entity doesn't resurrect");
            var replacement = await Place(afterRemoval, rejoined, new(1, 3));
            Check(replacement.Id != chest.Id, "free tile after recovery");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
    public static async Task Migration()
    {
        var original = InitialWorld.Create();
        var entities = original.Entities!;
        var definitions = entities.ItemDefinitions.Select(d => d with { ChestCapacity = null }).ToImmutableArray()
            .Add(new("legacy-chest-4", "Existing custom item", 10));
        var legacy = original with { SchemaVersion = 2, Revision = 12, Entities = entities with
        { ItemDefinitions = definitions, Chests = entities.Chests.Select(c => c with { ReturnItem = null, Version = 0 }).ToImmutableArray(),
            Inventories = entities.Inventories.Select(i => i.Id == "chest:starter" ? i with { Slots = i.Slots.Take(4).ToImmutableArray() } : i).ToImmutableArray() } };
        InitialWorld.Validate(legacy);
        string folder = Path.Combine(Path.GetTempPath(), "valley-chest-migrate-" + Guid.NewGuid().ToString("N"));
        try
        {
            var disk = new FileSnapshotStore(folder);
            await disk.WriteAsync(Guid.NewGuid(), legacy);
            await using (var server = await ServerEngine.CreateAsync(disk))
            {
                var view = await server.InspectAsync();
                Check(view.World.SchemaVersion == InitialWorld.CurrentSchema && view.World.Revision == 13 && view.Save.Dirty, "upgrade one revision");
                var chest = Chest(view, "starter");
                Check(chest.ReturnItem!.DefinitionId == "legacy-chest-4-1", "no definition collision");
                Check(Inventory(view, chest.InventoryId).Slots.SequenceEqual(legacy.Entities!.Inventories.Single(i => i.Id == chest.InventoryId).Slots), "contents preserved");
                Check(Inventory(view).Slots.SequenceEqual(entities.Inventories[0].Slots), "migration grants no packed items");
                var id = await Connect(server);
                await server.ExecuteAsync(new OpenChest(id, "starter"));
                await Transfer(server, id, chest.InventoryId, 0, "player:1", 0, 5);
                await Transfer(server, id, chest.InventoryId, 1, "player:1", 2, 1);
                await Close(server, id, "starter");
                await server.ExecuteAsync(Remove(await server.InspectAsync(), id, "starter", 3));
                var bag = Inventory(await server.InspectAsync());
                Check(bag.Slots[3]!.DefinitionId == "legacy-chest-4-1", "legacy box recoverable");
                Check((await server.ExecuteAsync(new PlaceChest(id, 3, new(3, 3), bag.Version))).Kind == ResultKind.Applied, "legacy capacity can be placed again");
                var placed = (await server.InspectAsync()).World.Entities!.Chests.Single();
                Check(Inventory(await server.InspectAsync(), placed.InventoryId).Slots.Length == 4, "non-default capacity survives dismantling and replacement");
            }
            var persisted = await disk.LoadAsync();
            Check(persisted!.SchemaVersion == InitialWorld.CurrentSchema && InventoryModel.Upgrade(persisted).Revision == persisted.Revision, "no repeated migration");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
    public static Task Validation()
    {
        var world = InitialWorld.Create(); var entities = world.Entities!; var chest = entities.Chests[0];
        var cases = new[]
        {
            chest with { ReturnItem = null }, chest with { Version = -1 },
            chest with { ReturnItem = new("wood", 1) }, chest with { ReturnItem = new("chest", 2) },
            chest with { ReturnItem = new("chest", 1, (ItemQuality)99) }
        };
        foreach (var bad in cases)
        {
            try { InitialWorld.Validate(world with { Entities = entities with { Chests = [bad] } }); throw new Exception("invalid metadata accepted"); }
            catch (InvalidDataException) { }
        }
        var changed = entities.ItemDefinitions.Select(d => d.Id == "chest" ? d with { ChestCapacity = 9 } : d).ToImmutableArray();
        try { InitialWorld.Validate(world with { Entities = entities with { ItemDefinitions = changed } }); throw new Exception("capacity mismatch accepted"); }
        catch (InvalidDataException) { }
        return Task.CompletedTask;
    }
}
