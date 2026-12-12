using ValleyServer.Standalone;

static class LayoutTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static InventoryState Inv(WorldSnapshot w, string id) => w.Entities!.Inventories.Single(i => i.Id == id);
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var session = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(session));
        Check((await e.ExecuteAsync(new JoinPlayer(session, player))).Kind == ResultKind.Applied, "join");
        await e.DrainOutboundAsync(session);
        return session;
    }

    public static async Task Backpack()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var before = (await e.InspectAsync()).World;
        var bag = Inv(before, "player:1");
        foreach (int invalid in new[] { -1, 0, 1025, int.MaxValue })
            Check((await e.ResizeInventoryAsync(new(1, invalid, 0))).Error == ErrorCode.InvalidPayload, "capacity bounds");
        Check((await e.ResizeInventoryAsync(new(99, 5, 0))).Error == ErrorCode.InvalidContainer, "unknown player");
        Check((await e.ResizeInventoryAsync(new(1, 4, 0))).Error == ErrorCode.InventoryFull, "occupied trailing slot");
        Check((await e.ResizeInventoryAsync(new(1, 12, 0))).Kind == ResultKind.NoChange, "identical capacity");
        Check((await e.EventsAsync()) is [{ Payload: WorldCreated }] && (await e.InspectAsync()).World.Revision == before.Revision, "no failed commit");
        Check((await e.ResizeInventoryAsync(new(1, 1024, 0))).Kind == ResultKind.Applied, "expand offline");
        var expanded = Inv((await e.InspectAsync()).World, bag.Id);
        Check(expanded.Slots.Take(12).SequenceEqual(bag.Slots) && expanded.Slots.Skip(12).All(s => s is null), "unchanged slots plus empty space");
        var races = await Task.WhenAll(e.ResizeInventoryAsync(new(1, 5, 1)), e.ResizeInventoryAsync(new(1, 6, 1)));
        Check(races.Count(r => r.Kind == ResultKind.Applied) == 1 && races.Any(r => r.Error == ErrorCode.StaleInventory), "one resize wins");
        var after = (await e.InspectAsync()).World;
        Check(Inv(after, bag.Id).Version == 2 && Inv(after, bag.Id).Slots[4] == bag.Slots[4] && expanded.Slots.Length == 1024, "safe shrink and immutable snapshot");
        Check(after.ItemFlows!.Count == 0 && (await e.EventsAsync()).Count(ev => ev.Payload is InventoryCapacityChanged) == 2, "layout facts only");
    }

    public static async Task Sorting()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e); var b = await Join(e, 2);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 10, new("wood", 95), 0, "test"));
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 6, new("wood", 2, ItemQuality.Gold), 1, "test"));
        var previous = (await e.InspectAsync()).World;
        var request = new SortInventory(a, "player:1", 2);
        Check((await e.ExecuteAsync(request with { SessionId = b })).Error == ErrorCode.AccessDenied, "other player cannot sort bag");
        Check((await e.ExecuteAsync(request with { SessionId = Guid.Empty })).Error == ErrorCode.InvalidSession, "session required");
        Check((await e.ExecuteAsync(request)).Kind == ResultKind.Applied, "sort");
        var after = (await e.InspectAsync()).World;
        var expected = new ItemStack[] { new("chest", 2), new("stone", 5), new("wood", 99), new("wood", 6), new("wood", 2, ItemQuality.Gold) };
        var slots = Inv(after, "player:1").Slots;
        Check(slots.Take(5).SequenceEqual(expected) && slots.Skip(5).All(s => s is null) && slots.Length == 12, "ordinal order, quality and stack limits");
        Check(after.Revision == previous.Revision + 1 && after.ItemFlows!.Count == previous.ItemFlows!.Count, "single layout transaction");
        Check((await e.ExecuteAsync(request)).Error == ErrorCode.StaleInventory, "stale sort");
        Check((await e.ExecuteAsync(new DropItems(a, 0, 1, 2))).Error == ErrorCode.StaleInventory, "old slot action invalidated");
        Check((await e.ExecuteAsync(request with { ExpectedInventoryVersion = 3 })).Kind == ResultKind.NoChange, "second sort no-op");
        Check((await e.ResizeInventoryAsync(new(1, 5, 3))).Kind == ResultKind.Applied, "packed inventory can shrink");
        Check((await e.EventsAsync()).Select(x => x.Payload).OfType<InventorySorted>().Single() is { PreviousVersion: 2, Inventory.Version: 3 }, "sort event");
    }

    public static async Task Container()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e); var b = await Join(e, 2);
        var resize = new ResizeContainer("starter", 4, 0, 0);
        await e.ExecuteAsync(new OpenChest(a, "starter"));
        var lease = (await e.InspectAsync()).ChestAccess.Single();
        Check((await e.ResizeContainerAsync(resize)).Error == ErrorCode.ContainerBusy, "resize requires closed chest");
        var sort = new SortInventory(a, "chest:starter", 0, lease.LeaseId);
        Check((await e.ExecuteAsync(sort with { SessionId = b })).Error == ErrorCode.AccessDenied, "lease bound to session");
        Check((await e.ExecuteAsync(sort with { ChestLeaseId = null })).Error == ErrorCode.AccessDenied, "lease required");
        Check((await e.ExecuteAsync(sort)).Kind == ResultKind.Applied, "lease holder sorts");
        await e.ExecuteAsync(new CloseChest(a, "starter", lease.LeaseId));
        Check((await e.ExecuteAsync(sort)).Error == ErrorCode.AccessDenied, "closed lease rejected");
        Check((await e.ResizeContainerAsync(resize)).Error == ErrorCode.StaleInventory, "old inventory version");
        Check((await e.ResizeContainerAsync(resize with { ExpectedInventoryVersion = 1, ExpectedChestVersion = 5 })).Error == ErrorCode.StaleEntity, "old entity version");
        Check((await e.ResizeContainerAsync(resize with { ExpectedInventoryVersion = 1, Capacity = 1 })).Error == ErrorCode.InventoryFull, "unsafe chest shrink");
        await e.DrainOutboundAsync(b);
        Check((await e.ResizeContainerAsync(resize with { ExpectedInventoryVersion = 1 })).Kind == ResultKind.Applied, "closed chest shrinks");
        var facts = (await e.DrainOutboundAsync(b)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        Check(facts.Length == 2 && facts[0].Payload is InventoryCapacityChanged { PreviousCapacity: 8, Capacity: 4, Version.After: 2 }
            && facts[1].Payload is ContainerCapacityChanged { Before.Version: 0, After.Version: 1, ReturnDefinition.ChestCapacity: 4 }
            && facts[0].WorldRevision == facts[1].WorldRevision && facts[0].CausationId == facts[1].CausationId, "inventory and entity facts share commit");
        Check((await e.ResizeContainerAsync(new("starter", 8, 1, 2))).Kind == ResultKind.Applied, "restore base capacity");
        var world = (await e.InspectAsync()).World;
        Check(world.Entities!.Chests.Single().ReturnItem!.DefinitionId == "chest", "base item restored");
        await e.ResizeContainerAsync(new("starter", 4, 2, 3));
        Check((await e.InspectAsync()).World.Entities!.ItemDefinitions.Count(d => d.BaseChestId == "chest") == 1, "variant reused");
    }

    public static async Task Persistence()
    {
        string path = Path.Combine(Path.GetTempPath(), "valley-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            // A real ledger entry at slot 11 remains historical even after shrinking the bag below that slot.
            await using (var old = await ServerEngine.CreateAsync(new MemoryStore()))
            {
                var grant = new GrantItems(Guid.NewGuid(), "player:1", 11, new("stone", 2), 0, "fixture");
                await old.GrantItemsAsync(grant);
                await old.ConsumeItemsAsync(new(Guid.NewGuid(), grant.InventoryId, 11, grant.Item, 1, "fixture"));
                await store.WriteAsync(Guid.NewGuid(), (await old.InspectAsync()).World with { SchemaVersion = 6 });
            }
            string chestId;
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var migrated = (await e.InspectAsync()).World;
                Check(migrated.SchemaVersion == InitialWorld.CurrentSchema && migrated.ItemFlows!.Count == 2 && migrated.ItemFlows[0].Change.Slot == 11, "v6 history preserved");
                await e.ResizeInventoryAsync(new(1, 5, 2));
                var a = await Join(e);
                await e.ExecuteAsync(new PlaceChest(a, 4, new(1, 2), 3));
                chestId = (await e.InspectAsync()).World.Entities!.Chests.Single(c => c.Id != "starter").Id;
                Check((await e.ResizeContainerAsync(new(chestId, 16, 0, 0))).Kind == ResultKind.Applied, "resize only one chest");
            }
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var w = (await e.InspectAsync()).World;
                var chest = w.Entities!.Chests.Single(c => c.Id == chestId);
                Check(Inv(w, chest.InventoryId).Slots.Length == 16 && Inv(w, "chest:starter").Slots.Length == 8
                    && Inv(w, "player:1").Slots.Length == 5 && w.ItemFlows!.Count == 2, "durable independent layouts");
                var a = await Join(e);
                Check((await e.ExecuteAsync(new RemoveChest(a, chestId, 2, 1, 1, 4))).Kind == ResultKind.Applied, "pack resized chest");
                Check((await e.ExecuteAsync(new PlaceChest(a, 2, new(1, 2), 5))).Kind == ResultKind.Applied, "place packed chest");
                w = (await e.InspectAsync()).World;
                Check(Inv(w, w.Entities!.Chests.Single(c => c.Id != "starter").InventoryId).Slots.Length == 16, "capacity survives packing");
                InitialWorld.Validate(w);
            }
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
