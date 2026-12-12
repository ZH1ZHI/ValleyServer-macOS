using ValleyServer.Standalone;
using static FarmFixture;

static class BackpackTests
{
    public static async Task Reorder()
    {
        var world = InitialWorld.Create();
        var tool = new ItemStack("tool", 1, Instance: new(Guid.NewGuid(), 1, 78));
        world = world with
        {
            Entities = world.Entities! with
            {
                Inventories = [..world.Entities.Inventories.Select(b => b.Id == InventoryModel.BackpackId(1)
                    ? b with { Slots = b.Slots.SetItem(2, tool), ActiveSlot = 2 } : b)]
            }
        };
        await using var engine = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var a = await JoinFarm(engine);
        var b = await JoinFarm(engine, 2);
        await engine.DrainOutboundAsync(a);
        await engine.DrainOutboundAsync(b);

        await RejectWith(engine, new ReorderBackpack(a, 0, [new(0, 3, 7), new(0, 5, 4)]), ErrorCode.InsufficientItems);
        await RejectWith(engine, new ReorderBackpack(a, 0, [new(0, 3, 1), new(3, 6, 1)]), ErrorCode.InsufficientItems);
        await RejectWith(engine, new ReorderBackpack(a, 0, [new(0, 1, 10)]), ErrorCode.IncompatibleStack);
        await RejectWith(engine, new ReorderBackpack(a, 0, [new(0, 0, 1)]), ErrorCode.InvalidPayload);
        await RejectWith(engine, new ReorderBackpack(a, 0, [new(2, 12, 1)]), ErrorCode.InvalidSlot);
        await RejectWith(engine, new ReorderBackpack(a, 0, [new(2, 0, 0)]), ErrorCode.InvalidPayload);
        await RejectWith(engine, new ReorderBackpack(a, 0, default), ErrorCode.InvalidPayload);

        var swap = new ReorderBackpack(a, 0, [new(2, 1, 1), new(1, 2, 5), new(0, 3, 4)]);
        await Apply(engine, swap);
        await RejectWith(engine, swap, ErrorCode.StaleInventory);
        var bag = Backpack(await Snapshot(engine));
        Require(bag.Version == 1 && bag.ActiveSlot == 2 && bag.Slots[0]?.Quantity == 6 && bag.Slots[1] == tool &&
            bag.Slots[2] is { DefinitionId: "stone", Quantity: 5 } && bag.Slots[3]?.Quantity == 4, "layout lost stacks");
        Require((await engine.DrainOutboundAsync(a)).Count(x => x.Payload is EventUpdate { Event.Payload: InventorySorted }) == 1,
            "one layout event");
        Require(!(await engine.DrainOutboundAsync(b)).Any(x => x.Payload is EventUpdate { Event.Payload: InventorySorted }),
            "layout leaked");
        await Apply(engine, new ReorderBackpack(a, 1, [new(3, 0, 4), new(2, 3, 5)]));
        var snapshot = await Snapshot(engine);
        Require(Backpack(snapshot) is { ActiveSlot: null, Version: 2 } merged && merged.Slots[0]?.Quantity == 10 &&
            merged.Slots[1] == tool && merged.Slots[2] == null, "merge or held item");
        InitialWorld.Validate(snapshot);
    }
}
