using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ChestBatchTests
{
    private static readonly NetVersion Clock = new(2, 5);

    private static byte[] List(int width, int count, params (int Slot, ItemStack? Item)[] changes)
    {
        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Fields(1, 0);
        w.Write(count);
        w.Write(false);
        w.Block(items =>
        {
            items.Fields(width, changes.Select(c => c.Slot).ToArray());
            foreach (var (_, stack) in changes)
            {
                items.Write(true);
                items.Block(b => LobbyProtocol.WriteItem(b, stack, Clock));
            }
        });
        return output.ToArray();
    }

    public static void Run()
    {
        var world = LobbySnapshot.NewFarm();
        var chest = world.Entities!.Chests.Single();
        var inventory = world.Entities.Inventories.Single(i => i.Id == chest.InventoryId);
        var bag = world.Entities.Inventories.Single(i => i.Id == InventoryModel.BackpackId(1));
        var session = Guid.NewGuid();
        var lease = Guid.NewGuid();
        bool Plan(byte[] bytes, out ChestInventoryAction? action) =>
            ChestTransfer.Plan(bytes, Clock, new(chest, inventory, lease), bag, session, out action);

        Check(inventory.Slots.Length == 36 && ChestTransfer.Capacity(inventory) == 40, "fresh capacity");
        var last = List(40, 36, (35, new("wood", 3)));
        Check(Plan(last, out var deposit) && deposit is DepositChestStacks { Moves: [{ From: 0, To: 35, Quantity: 3 }] } &&
            deposit.SessionId == session && deposit.LeaseId == lease, "last visible slot");
        for (int len = 0; len < last.Length; len++)
            Check(!Plan(last[..len], out _), "truncated bulk contents");
        Check(!Plan(List(40, 37, (36, new("wood", 1))), out _) &&
            !Plan(List(40, 36, (37, new("wood", 1))), out _) &&
            !Plan(List(40, 4, (2, new("wood", 7)), (3, new("wood", 7))), out _) &&
            !Plan(List(40, 2, (0, new("stone", 2))), out _), "overflow, double spend or mixed exchange");
        Check(Plan(List(40, 1, (0, inventory.Slots[1]), (1, null)), out var take) &&
            take is WithdrawChestStacks { Stacks: [{ Slot: 0, Quantity: 5 }] }, "compaction withdrew the wrong stack");
        Console.WriteLine("PASS 36-slot chest, bounded multi-stack requests, compaction, truncation and mixed direction rejection");

        var legacy = InitialWorld.Create().Entities!;
        inventory = legacy.Inventories.Single(i => i.Id == chest.InventoryId);
        Check(ChestTransfer.Capacity(inventory) == 10 && Plan(List(10, 3, (2, new("stone", 1))), out _) &&
            !Plan(List(10, 9, (8, new("stone", 1))), out _), "legacy chest limits");
        inventory = inventory with { Slots = inventory.Slots.SetItem(2, new("unmapped", 1)) };
        bag = InventoryModel.EmptyInventory(bag.Id, 40);
        bag = bag with { Slots = bag.Slots.SetItem(36, new("stone", 3)) };
        Check(!Plan(List(10, 3, (2, new("wood", 2))), out _) &&
            !Plan(List(10, 4, (3, new("stone", 3))), out _), "hidden slots changed");
        Check(Plan(List(10, 0, (0, null), (1, null), (2, null)), out var clear) &&
            clear is WithdrawChestStacks { VisibleBackpackSlots: 36, Stacks: [{ Slot: 0 }, { Slot: 1 }] },
            "hidden slot included in clear");
        Console.WriteLine("PASS legacy chest width and unmapped inventory preservation across transfer and clear");
    }
}
