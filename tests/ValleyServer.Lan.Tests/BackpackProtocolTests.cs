using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class BackpackProtocolTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static byte[] Layout(long id, NetVersion clock, Dictionary<int, ItemStack?> replacements,
        bool changeCursor = false, ItemStack? cursor = null, Position? step = null,
        ItemStack? upgrade = null, int? days = null)
    {
        void Replace(BinaryWriter w, ItemStack? item)
        {
            w.Write(true);
            w.Block(b =>
            {
                if (item != null) LobbyProtocol.WriteItem(b, item, clock);
                else { clock.Write(b); b.Write(""); }
            });
        }
        return LobbyProtocol.Frame(0, w =>
        {
            w.Write(id);
            w.Root(clock, f =>
            {
                if (step is { } tile)
                {
                    f.Fields(NetSchema.Farmer, 1, 39, 40);
                    f.Fields(NetSchema.Position, 0);
                    f.Write((float)tile.X * 64); f.Write((float)tile.Y * 64);
                }
                else if (days.HasValue) f.Fields(NetSchema.Farmer, 39, 104, 105);
                else f.Fields(NetSchema.Farmer, changeCursor ? [39, 42] : [39]);
                f.Write(false);
                f.Block(b =>
                {
                    b.Fields(1, 0);
                    b.Write(12);
                    b.Write(false);
                    b.Block(i =>
                    {
                        i.Fields(20, replacements.Keys.Order().ToArray());
                        foreach (var (slot, stack) in replacements.OrderBy(p => p.Key)) Replace(i, stack);
                    });
                });
                if (step != null) f.Write(3);
                if (changeCursor) Replace(f, cursor);
                if (days is int left) { Replace(f, upgrade); f.Write(left); }
            });
        }, id);
    }

    public static void Run()
    {
        var world = LobbySnapshot.NewFarm();
        var player = world.Players[0];
        var bag = world.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(player.Id));
        var state = new PrivatePlayerState(player.Id, bag, player.Vitals!, player.Skills, player.Equipment, WalletMode.Shared, 0);
        InventoryDelta Decode(byte[] bytes) => FarmerDelta.ReadFrame(bytes, player.Id, 2)?.Items ??
            throw new Exception("missing inventory edit");
        var first = Layout(player.Id, new(5, 1), new() { [1] = null }, true, bag.Slots[1]);
        var second = Layout(player.Id, new(7, 1), new() { [0] = bag.Slots[1], [1] = bag.Slots[0] }, true);
        var drag = new BackpackDraft(state);
        Check(drag.Apply(Decode(first)) && drag.Holding && !drag.TryFinish(Guid.Empty, out _), "committed cursor early");
        Check(drag.Apply(Decode(second)) && !drag.Holding && drag.TryFinish(Guid.Empty, out var swap) &&
            swap is ReorderBackpack { ExpectedVersion: 0, Moves.Length: 2 }, "swap mapping");
        Check(!new BackpackDraft(state).Apply(Decode(Layout(player.Id, new(8, 2), new() { [0] = new("wood", 50) }))),
            "granted items from an untrusted layout");
        var malformed = new InventoryDelta();
        malformed.Replaced[0] = new("wood", ItemQuality.Normal, 8);
        malformed.Counts[9] = 1; // this slot is empty
        var invalid = new BackpackDraft(state);
        Check(!invalid.Apply(malformed) && !invalid.TryWithdrawal(out _, out _) && !invalid.TryFinish(Guid.Empty, out _),
            "partial edit treated as a valid withdrawal");
        var tools = new BackpackDraft(state);
        var replacement = Layout(player.Id, new(9, 2), new() { [2] = bag.Slots[3], [3] = bag.Slots[2] });
        // A tool can set hasBeenInInventory before the first swap.
        int index = replacement.AsSpan().IndexOf("Watering Can"u8);
        replacement[index + "Watering Can"u8.Length + 4] = 1;
        Check(tools.Apply(Decode(replacement)) && tools.TryFinish(Guid.Empty, out var ordered) &&
            ordered is ReorderBackpack { Moves.Length: 2 }, "tool swap");
        for (int len = 0; len < second.Length; len++)
            Check(FarmerDelta.ReadFrame(second.AsSpan(0, len), player.Id, 2) == null, "truncated swap");
        var equip = new InventoryDelta();
        var hat = new ItemStack("hat", 1, Instance: new(Guid.NewGuid()));
        equip.Replaced[9] = null;
        equip.Worn[EquipmentSlot.Hat] = ItemHint.From(hat);
        var dress = new BackpackDraft(state with { Backpack = bag with { Slots = bag.Slots.SetItem(9, hat) } });
        Check(dress.Apply(equip) && dress.TryFinish(Guid.Empty, out var cmd) &&
            cmd is EquipItem { SourceSlot: 9, Slot: EquipmentSlot.Hat }, "equip command");
        Console.WriteLine("PASS cursor staging, swaps, tool flags, equipment mapping and rejection of fabricated stacks");
    }
}
