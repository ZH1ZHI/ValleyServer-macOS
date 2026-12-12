using System.Collections.Immutable;
using ValleyServer.Standalone;

static class EquipmentTests
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static InventoryState Bag(WorldSnapshot world) => world.Entities!.Inventories.Single(i => i.Id == "player:1");
    private static PlayerRecord Player(WorldSnapshot world) => world.Players.Single(p => p.Id == 1);
    private static async Task<Guid> Join(ServerEngine e)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, 1))).Kind == ResultKind.Applied, "join");
        return id;
    }
    private static async Task<ItemStack> Grant(ServerEngine e, string item, int slot, long version)
    {
        var request = new GrantItems(Guid.NewGuid(), "player:1", slot, new(item, 1), version, "test");
        Check((await e.GrantItemsAsync(request)).Kind == ResultKind.Applied, "grant");
        Check((await e.GrantItemsAsync(request)).Kind == ResultKind.NoChange, "grant replay");
        return Bag((await e.InspectAsync()).World).Slots[slot]!;
    }

    public static async Task Gear()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var first = await Grant(e, "ring", 2, 0);
        var second = await Grant(e, "ring", 3, 1);
        Check(first.Instance!.Id != second.Instance!.Id, "unique copies");
        var equip = new EquipItem(a, 2, EquipmentSlot.LeftRing, 2);
        Check((await e.ExecuteAsync(equip with { Slot = EquipmentSlot.Boots })).Error == ErrorCode.InvalidSlot, "wrong slot");
        Check((await e.ExecuteAsync(equip with { SessionId = Guid.Empty })).Error == ErrorCode.InvalidSession, "bad session");
        var race = await Task.WhenAll(e.ExecuteAsync(equip), e.ExecuteAsync(equip with { Slot = EquipmentSlot.RightRing }));
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Any(r => r.Error == ErrorCode.StaleInventory), "single owner");
        var w = (await e.InspectAsync()).World;
        var slot = Player(w).Equipment.Single().Key;
        Check(Bag(w).Slots[2] is null && Player(w).Equipment[slot] == first, "equipped outside backpack");
        Check((await e.ExecuteAsync(new UnequipItem(a, slot, 0, 3))).Error == ErrorCode.InventoryFull, "no overwrite");
        await e.ExecuteAsync(new SelectActiveItem(a, 3, 3));
        await e.DrainOutboundAsync(a);
        await e.ExecuteAsync(new EquipItem(a, 3, slot, 4));
        w = (await e.InspectAsync()).World;
        Check(Player(w).Equipment[slot] == second && Bag(w).Slots[3] == first && Bag(w).ActiveSlot is null, "atomic swap clears hand");
        var events = (await e.DrainOutboundAsync(a)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        Check(events.Length == 2 && events[0].Payload is EquipmentChanged change && change.Before == first && change.After == second
            && events[1].Payload is ActiveItemChanged { AfterSlot: null } && events[0].WorldRevision == events[1].WorldRevision, "one revision");
        await e.ExecuteAsync(new UnequipItem(a, slot, 2, 5));
        w = (await e.InspectAsync()).World;
        Check(Player(w).Equipment.IsEmpty && Bag(w).Slots[2] == second && w.ItemFlows!.Count == 2, "unequip preserves instances");
        InitialWorld.Validate(w);
    }

    public static async Task Attributes()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var tool = await Grant(e, "tool", 9, 0);
        await Grant(e, "tool", 5, 1);
        var change = new ChangeItemAttributes("player:1", 9, 2, ItemQuality.Gold, 3, 42);
        Check((await e.ChangeItemAttributesAsync(change with { Durability = 101 })).Error == ErrorCode.InvalidPayload, "invalid durability");
        Check((await e.ChangeItemAttributesAsync(change with { Slot = 0 })).Error == ErrorCode.InvalidPayload, "stack has no upgrade level");
        Check((await e.ChangeItemAttributesAsync(change)).Kind == ResultKind.Applied, "upgrade");
        Check((await e.ChangeItemAttributesAsync(change)).Error == ErrorCode.StaleInventory, "stale mutation");
        var expected = tool with { Quality = ItemQuality.Gold, Instance = tool.Instance! with { UpgradeLevel = 3, Durability = 42 } };
        Check((await e.EventsAsync()).Select(x => x.Payload).OfType<ItemAttributesChanged>().Single().Change.After == expected, "attribute event");
        await e.ExecuteAsync(new SelectActiveItem(a, 9, 3));
        await e.ExecuteAsync(new SortInventory(a, "player:1", 4));
        var bag = Bag((await e.InspectAsync()).World);
        int held = bag.ActiveSlot!.Value;
        Check(held != 9 && bag.Slots[held] == expected && bag.Slots.Count(s => s?.DefinitionId == "tool") == 2, "sort retains exact tool");
        await e.ExecuteAsync(new DropItems(a, held, 1, 5));
        var w = (await e.InspectAsync()).World;
        var drop = w.Entities!.Drops.Single();
        Check(drop.Item == expected && Bag(w).ActiveSlot is null, "drop preserves instance and clears hand");
        await e.ExecuteAsync(new PickUpDrop(a, drop.Id, 8, 1, 0, 6));
        await e.ExecuteAsync(new OpenChest(a, "starter"));
        var lease = (await e.InspectAsync()).ChestAccess.Single();
        await e.ExecuteAsync(new TransferItems(a, "player:1", 8, "chest:starter", 2, 1, 7, 0, lease.LeaseId));
        Check((await e.ChangeItemAttributesAsync(change with { InventoryId = "chest:starter", Slot = 2, ExpectedVersion = 1 })).Error == ErrorCode.ContainerBusy, "lease guarded");
        w = (await e.InspectAsync()).World;
        Check(w.Entities!.Inventories.Single(i => i.Id == "chest:starter").Slots[2] == expected, "chest transfer preserves tool");
        InitialWorld.Validate(w);
    }

    public static async Task Selection()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var select = new SelectActiveItem(a, 0, 0);
        Check((await e.ExecuteAsync(select with { Slot = 12 })).Error == ErrorCode.InvalidSlot, "invalid slot");
        Check((await e.ExecuteAsync(select with { Slot = 2 })).Error == ErrorCode.InsufficientItems, "empty slot");
        await e.ExecuteAsync(select);
        Check((await e.ExecuteAsync(select with { ExpectedBackpackVersion = 1 })).Kind == ResultKind.NoChange, "same hand");
        await e.ExecuteAsync(new TransferItems(a, "player:1", 0, "player:1", 2, 3, 1, 1));
        Check(Bag((await e.InspectAsync()).World).ActiveSlot == 0, "split keeps hand");
        await e.ExecuteAsync(new TransferItems(a, "player:1", 0, "player:1", 2, 7, 2, 2));
        Check(Bag((await e.InspectAsync()).World).ActiveSlot == 2, "merge follows destination");
        await e.ConsumeItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("wood", 10), 3, "recipe"));
        Check(Bag((await e.InspectAsync()).World).ActiveSlot is null, "consumption clears hand");
        await e.ExecuteAsync(new SelectActiveItem(a, 1, 4));
        await e.ExecuteAsync(new SelectActiveItem(a, null, 5));
        var w = (await e.InspectAsync()).World;
        Check(Bag(w) is { ActiveSlot: null, Version: 6 }, "explicit clear");
        InitialWorld.Validate(w);
    }

    public static async Task Persistence()
    {
        string dir = Path.Combine(Path.GetTempPath(), "gear-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var old = InitialWorld.Create();
            var entities = old.Entities!;
            var legacy = entities.Inventories.Select(i => i.Id == "chest:starter"
                ? i with { Slots = i.Slots.SetItem(1, new("tool", 1)) } : i).ToImmutableArray();
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 11, Entities = entities with {
                Inventories = legacy, ItemDefinitions = entities.ItemDefinitions.RemoveAll(d => d.Equipment.HasValue) } });
            ItemStack hat;
            Guid toolId;
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var w = (await e.InspectAsync()).World;
                toolId = w.Entities!.Inventories.Single(i => i.Id == "chest:starter").Slots[1]!.Instance!.Id;
                Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == 1 && Player(w).Equipment.IsEmpty, "upgrade");
                var a = await Join(e);
                hat = await Grant(e, "hat", 2, 0);
                await e.ExecuteAsync(new EquipItem(a, 2, EquipmentSlot.Hat, 1));
                await e.ExecuteAsync(new SelectActiveItem(a, 1, 2));
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var session = await Join(restored);
            var saved = (await restored.DrainOutboundAsync(session)).Select(m => m.Payload).OfType<JoinBaseline>().Single().World;
            Check(Player(saved).Equipment[EquipmentSlot.Hat] == hat && Bag(saved).ActiveSlot == 1, "durable baseline");
            Check(saved.Entities!.Inventories.Single(i => i.Id == "chest:starter").Slots[1]!.Instance!.Id == toolId, "stable id");
            saved = (await restored.InspectAsync()).World;
            InitialWorld.Validate(saved);
            var bag = Bag(saved);
            foreach (var invalid in new[] { bag with { Slots = bag.Slots.SetItem(2, hat) }, bag with { ActiveSlot = 2 },
                bag with { Slots = bag.Slots.SetItem(2, new("tool", 1)) } })
            {
                try { InitialWorld.Validate(saved with { Entities = saved.Entities! with { Inventories = saved.Entities.Inventories.Replace(bag, invalid) } }); }
                catch (InvalidDataException) { continue; }
                throw new Exception("invalid item ownership accepted");
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
