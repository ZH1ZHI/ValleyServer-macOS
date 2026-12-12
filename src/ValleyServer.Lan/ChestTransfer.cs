using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static class ChestTransfer
{
    internal const int Limit = 36;

    // Preallocate the complete displayable range on every private baseline.
    // A vanilla NetList may otherwise replace its entire array at slot 11.
    internal static int Capacity(InventoryState chest) => (Math.Min(Limit, chest.Slots.Length) + 9) / 10 * 10;

    // Treat one NetList edit as either an internal layout, deposits or withdrawals.
    // A mixed exchange is ambiguous without the cursor and must be corrected.
    public static bool Plan(ReadOnlySpan<byte> payload, NetVersion clock, ChestInventoryBaseline access,
        InventoryState bag, Guid session, out ChestInventoryAction? command)
    {
        command = null;
        var inventory = access.Inventory;
        var reader = new NetReader(payload);
        var delta = new InventoryDelta();
        if (!delta.ReadList(ref reader, clock, backpack: false, Capacity(inventory)) || delta.Size is not int count ||
            count > inventory.Slots.Length) return false;

        int limit = Math.Min(Limit, inventory.Slots.Length);
        var desired = new Dictionary<int, ItemHint?>();
        for (int slot = 0; slot < limit; slot++)
        {
            var stack = inventory.Slots[slot];
            if (stack != null && !LobbyProtocol.Mapped(stack))
            {
                // An invisible server slot must not be spent by shortening the list.
                if (delta.Replaced.GetValueOrDefault(slot) != null || delta.Counts.ContainsKey(slot)) return false;
                continue;
            }
            desired[slot] = slot < count ? ItemHint.From(stack) : null;
        }
        foreach (var (slot, hint) in delta.Replaced)
        {
            if (slot >= count && hint != null) return false;
            if (slot < count && desired.ContainsKey(slot)) desired[slot] = hint;
        }
        foreach (var (slot, quantity) in delta.Counts)
        {
            if (slot >= count || desired.GetValueOrDefault(slot) is not { } existing) return false;
            desired[slot] = existing with { Quantity = quantity };
        }

        var layout = StackLayout.Plan(inventory, desired.Keys.Order().ToArray(), desired);
        string id = access.Chest.Id;
        int visible = Math.Min(bag.Slots.Length, LobbyProtocol.SlotCount(bag));
        if (layout.Missing.Count == 0)
        {
            if (layout.Remaining.Count != 0)
            {
                // The client may compact after removal. Withdraw only the actual
                // deficit and return the canonical order with the new contents.
                var take = layout.Remaining.OrderBy(p => p.Key)
                    .Select(p => new StackWithdrawal(p.Key, p.Value)).ToImmutableArray();
                command = new WithdrawChestStacks(session, id, access.LeaseId, inventory.Version, bag.Version, take, visible);
            }
            else if (!layout.Moves.IsEmpty)
                command = new ReorderChest(session, id, access.LeaseId, inventory.Version, layout.Moves);
            return true;
        }
        if (layout.Remaining.Count != 0 || !layout.Moves.IsEmpty) return false;
        var moves = ImmutableArray.CreateBuilder<StackMove>();
        var available = bag.Slots.Take(visible).Select(s => s?.Quantity ?? 0).ToArray();
        foreach (var (to, amount) in layout.Missing.OrderBy(p => p.Key))
        {
            // Chest edits carry no backpack slot. Even with a matching water
            // level, two otherwise identical cans cannot be distinguished.
            if (desired[to] is { Id: "watering-can" } can &&
                bag.Slots.Take(visible).Count(item => item != null && can.Matches(item)) != 1) return false;
            int missing = amount;
            for (int from = 0; from < visible && missing > 0; from++)
            {
                if (available[from] == 0 || !LobbyProtocol.Mapped(bag.Slots[from]) ||
                    !desired[to]!.Matches(bag.Slots[from]!)) continue;
                int n = Math.Min(available[from], missing);
                moves.Add(new(from, to, n));
                available[from] -= n;
                missing -= n;
            }
            if (missing != 0) return false;
        }
        command = new DepositChestStacks(session, id, access.LeaseId, inventory.Version, bag.Version, moves.ToImmutable());
        return true;
    }
}
