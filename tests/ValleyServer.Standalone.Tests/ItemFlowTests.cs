using ValleyServer.Standalone;

static class ItemFlowTests
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static GrantItems Reward() => new(Guid.NewGuid(), "player:1", 2, new("stone", 3, ItemQuality.Gold), 0, "quest:reward-17");
    private static ConsumeItems Cost(GrantItems grant, int quantity, long version) => new(Guid.NewGuid(), grant.InventoryId,
        grant.Slot, grant.Item with { Quantity = quantity }, version, "recipe:stone-path");
    private static InventoryState Bag(WorldSnapshot w) => w.Entities!.Inventories.Single(i => i.Id == "player:1");

    public static async Task Lifecycle()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var session = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(session));
        await e.ExecuteAsync(new JoinPlayer(session, 1));
        await e.DrainOutboundAsync(session);
        var grant = Reward();
        var before = (await e.InspectAsync()).World;
        Check((await e.GrantItemsAsync(grant)).Kind == ResultKind.Applied, "grant into empty slot");
        Check((await e.GrantItemsAsync(grant with { OperationId = Guid.NewGuid(), ExpectedVersion = 1 })).Kind == ResultKind.Applied, "grant merges matching stack");
        Check((await e.ConsumeItemsAsync(Cost(grant, 2, 2))).Kind == ResultKind.Applied, "partial cost");
        Check((await e.ConsumeItemsAsync(Cost(grant, 4, 3))).Kind == ResultKind.Applied, "exact cost");
        var after = (await e.InspectAsync()).World;
        Check(before.ItemFlows!.Count == 0 && Bag(before).Version == 0, "immutable previous snapshot");
        Check(after.Revision == before.Revision + 4 && Bag(after).Version == 4 && Bag(after).Slots[2] is null, "four atomic revisions");
        var flows = after.ItemFlows!;
        Check(flows.Count == 4 && flows[0].OperationId == grant.OperationId && flows[0].RuleReference == grant.Source
            && flows[0].Change == new SlotChange(grant.InventoryId, 2, null, grant.Item), "grant provenance");
        Check(flows[2].Kind == ItemFlowKind.Consume && flows[2].RuleReference == "recipe:stone-path"
            && flows[2].Item == new ItemStack("stone", 2, ItemQuality.Gold) && flows[2].Change.Before!.Quantity == 6
            && flows[2].Change.After!.Quantity == 4 && flows[2].InventoryVersion == new InventoryVersion("player:1", 2, 3), "consume provenance");
        var updates = (await e.DrainOutboundAsync(session)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        Check(updates.Length == 4 && updates[0].Payload is ItemsGranted g && g.Flow == flows[0]
            && updates[3].Payload is ItemsConsumed c && c.Flow == flows[3] && updates[3].WorldRevision == flows[3].WorldRevision, "facts replicated");
        InitialWorld.Validate(after);
    }

    public static async Task Failures()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var g = Reward();
        var before = (await e.InspectAsync()).World;
        foreach (var (request, error) in new (GrantItems, ErrorCode)[] {
            (g with { OperationId = Guid.Empty }, ErrorCode.InvalidPayload), (g with { Source = " " }, ErrorCode.InvalidPayload),
            (g with { Item = new("unknown", 1) }, ErrorCode.InvalidPayload), (g with { Item = new("wood", 0) }, ErrorCode.InvalidPayload),
            (g with { Item = new("wood", 1, (ItemQuality)90) }, ErrorCode.InvalidPayload), (g with { InventoryId = "missing" }, ErrorCode.InvalidContainer),
            (g with { Slot = -1 }, ErrorCode.InvalidSlot), (g with { Slot = 0 }, ErrorCode.IncompatibleStack),
            (g with { Slot = 1 }, ErrorCode.IncompatibleStack), (g with { ExpectedVersion = 1 }, ErrorCode.StaleInventory),
            (g with { Item = new("wood", int.MaxValue), Slot = 0 }, ErrorCode.InventoryFull) })
            Check((await e.GrantItemsAsync(request)).Error == error, "reject grant " + error);
        var cost = Cost(g, 1, 0);
        Check((await e.ConsumeItemsAsync(cost)).Error == ErrorCode.InsufficientItems, "empty slot");
        Check((await e.ConsumeItemsAsync(cost with { Slot = 0, Item = new("wood", 11) })).Error == ErrorCode.InsufficientItems, "short stack");
        Check((await e.ConsumeItemsAsync(cost with { Slot = 1 })).Error == ErrorCode.IncompatibleStack, "quality mismatch");
        Check((await e.ConsumeItemsAsync(cost with { Destination = "" })).Error == ErrorCode.InvalidPayload, "missing destination");
        var after = (await e.InspectAsync()).World;
        Check(after.Revision == before.Revision && Bag(after) == Bag(before) && after.ItemFlows!.Count == 0 && (await e.EventsAsync()) is [{ Payload: WorldCreated }], "rejected without side effects");
        Check((await e.GrantItemsAsync(g)).Kind == ResultKind.Applied, "rejected id can be corrected");
        var session = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(session)); await e.ExecuteAsync(new JoinPlayer(session, 1));
        await e.ExecuteAsync(new OpenChest(session, "starter"));
        var chestGrant = g with { OperationId = Guid.NewGuid(), InventoryId = "chest:starter" };
        Check((await e.GrantItemsAsync(chestGrant)).Error == ErrorCode.ContainerBusy, "active lease respected");
        await e.ExecuteAsync(new LeavePlayer(session));
        Check((await e.GrantItemsAsync(chestGrant)).Kind == ResultKind.Applied, "closed chest accepts reward");
    }

    public static async Task Retries()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var g = Reward();
        var duplicate = await Task.WhenAll(e.GrantItemsAsync(g), e.GrantItemsAsync(g));
        Check(duplicate.Count(r => r.Kind == ResultKind.Applied) == 1 && duplicate.Any(r => r.Kind == ResultKind.NoChange), "one grant per operation");
        var c = Cost(g, 2, 1);
        var race = await Task.WhenAll(e.ConsumeItemsAsync(c), e.ConsumeItemsAsync(c with { OperationId = Guid.NewGuid() }));
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Any(r => r.Error == ErrorCode.StaleInventory), "only one consume");
        Check((await e.GrantItemsAsync(g with { ExpectedVersion = 2 })).Error == ErrorCode.InvalidPayload, "ID conflict");
        Check((await e.ConsumeItemsAsync(c with { OperationId = g.OperationId })).Error == ErrorCode.InvalidPayload, "cross-kind conflict");
        var world = (await e.InspectAsync()).World;
        Check(world.ItemFlows!.Count == 2 && Bag(world).Slots[2]!.Quantity == 1, "no duplicate stock or audit entries");
    }

    public static async Task Persistence()
    {
        string dir = Path.Combine(Path.GetTempPath(), "valley-item-flows-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var old = InitialWorld.Create();
            var drop = new WorldDropState("old", "Cabin", new(2, 2), new("stone", 1), 1, 4, 12, new(2, 2));
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 5, ItemFlows = null, Entities = old.Entities! with { Drops = [drop] } });
            var g = Reward(); var c = Cost(g, 1, 1);
            await using (var first = await ServerEngine.CreateAsync(store))
            {
                var w = (await first.InspectAsync()).World;
                Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == old.Revision + 1 && w.ItemFlows!.Count == 0
                    && w.Entities!.Drops.Single() == drop, "v5 upgrade preserves claims and creates empty history");
                await first.GrantItemsAsync(g); await first.ConsumeItemsAsync(c); await first.SaveAsync();
            }
            await using var second = await ServerEngine.CreateAsync(store);
            var restored = (await second.InspectAsync()).World;
            Check(restored.ItemFlows!.Count == 2 && Bag(restored).Slots[2]!.Quantity == 2, "durable state");
            Check((await second.GrantItemsAsync(g)).Kind == ResultKind.NoChange && (await second.ConsumeItemsAsync(c)).Kind == ResultKind.NoChange, "durable replay");
            var firstFlow = restored.ItemFlows[0];
            foreach (var bad in new[] { firstFlow with { OperationId = restored.ItemFlows[1].OperationId },
                firstFlow with { Item = firstFlow.Item with { Quantity = 1 } }, firstFlow with { RuleReference = "" },
                firstFlow with { WorldRevision = restored.Revision + 1 } })
            {
                try { InitialWorld.Validate(restored with { ItemFlows = restored.ItemFlows.SetItem(0, bad) }); throw new Exception("invalid history accepted"); }
                catch (InvalidDataException) { }
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
