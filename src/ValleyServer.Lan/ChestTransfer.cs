using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static class ChestTransfer
{
    // Compare the owner's projected list with its candidate changes. Only a single
    // conserved source-to-target transfer is allowed. Slots and stack limits are
    // checked once more inside the engine, with both versions and the active lease.
    public static bool Plan(ReadOnlySpan<byte> payload, NetVersion clock, ChestInventoryBaseline access,
        InventoryState bag, Guid session, out TransferItems? command)
    {
        command = null;
        var inventory = access.Inventory;
        var reader = new NetReader(payload);
        var delta = new InventoryDelta();
        if (!delta.ReadList(ref reader, clock, backpack: false) || delta.Size is not int count ||
            count > inventory.Slots.Length) return false;

        int limit = Math.Min(36, inventory.Slots.Length);
        var actual = inventory.Slots.Take(limit).Select(i => LobbyProtocol.Mapped(i) ? ItemHint.From(i) : null).ToArray();
        var desired = new ItemHint?[count];
        Array.Copy(actual, desired, count);
        foreach (var (slot, hint) in delta.Replaced)
        {
            if (slot >= count && hint != null) return false;
            if (slot < count) desired[slot] = hint;
        }
        foreach (var (slot, quantity) in delta.Counts)
        {
            if (slot >= count || desired[slot] is not { } existing) return false;
            desired[slot] = existing with { Quantity = quantity };
        }
        var changed = new Dictionary<ItemHint, long>();
        void Include(ItemHint? item, int sign)
        {
            if (item == null) return;
            var key = item with { Quantity = 1 };
            changed[key] = changed.GetValueOrDefault(key) + (long)sign * item.Quantity;
        }
        foreach (var item in actual) Include(item, -1);
        foreach (var item in desired) Include(item, 1);
        var edits = changed.Where(pair => pair.Value != 0).ToArray();
        if (edits.Length == 0) return actual.Take(count).SequenceEqual(desired);
        if (edits.Length != 1 || Math.Abs(edits[0].Value) > int.MaxValue) return false;

        var (kind, change) = edits[0];
        bool deposit = change > 0;
        int quantityToMove = (int)Math.Abs(change);
        var source = deposit ? bag : inventory;
        var target = deposit ? inventory : bag;
        int src = -1, dest = -1;
        for (int i = 0; i < Math.Min(36, source.Slots.Length); i++)
        {
            if (source.Slots[i] is { } stack && kind.Matches(stack) && stack.Quantity >= quantityToMove)
            {
                // An incoming chest edit has no backpack slot. If two cans have
                // identical visible fields, reject rather than guess the instance.
                if (deposit && kind.Id == "watering-can")
                {
                    if (src >= 0) return false;
                    src = i;
                    continue;
                }
                src = i;
                if (deposit || i >= desired.Length || desired[i] != actual[i]) break;
            }
        }
        if (src < 0) return false;
        for (int i = 0; i < Math.Min(36, target.Slots.Length); i++)
        {
            var stack = target.Slots[i];
            if (deposit)
            {
                if (i >= desired.Length || desired[i] is not { } wanted ||
                    (stack != null && !kind.Matches(stack)) || wanted with { Quantity = 1 } != kind ||
                    wanted.Quantity - (stack?.Quantity ?? 0) != quantityToMove) continue;
                dest = i;
                break;
            }
            if (stack == null && dest < 0) dest = i;
            if (stack is { Instance: null } && kind.Matches(stack) && stack.Quantity <= 99 - quantityToMove)
            {
                dest = i;
                break;
            }
        }
        if (dest < 0) return false;
        command = new(session, source.Id, src, target.Id, dest, quantityToMove,
            source.Version, target.Version, access.LeaseId);
        return true;
    }
}
