using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A pointer drag can span multiple packets. Keep the tentative layout in the
// connection only. The engine sees a single conserved move when the cursor clears.
internal sealed class BackpackDraft(PrivatePlayerState source)
{
    private readonly Dictionary<int, ItemHint?> proposed = [];
    private readonly Dictionary<EquipmentSlot, ItemHint?> worn = [];
    private ItemHint? cursor;
    private bool complete;
    public long Version => source.Backpack.Version;
    public bool Holding => cursor != null;

    public bool Apply(InventoryDelta input)
    {
        // A valid loss may be one half of a discard. A partial parse must
        // never be interpreted as that loss, even if the first slot fits.
        complete = false;
        var bag = source.Backpack;
        int size = LobbyProtocol.SlotCount(bag);
        bool Valid(int i) => i >= 0 && i < size && i < bag.Slots.Length &&
            (bag.Slots[i] == null || LobbyProtocol.Mapped(bag.Slots[i]));
        if (input.Size.HasValue && input.Size != size) return false;
        foreach (var (slot, item) in input.Replaced)
        {
            if (!Valid(slot)) return false;
            proposed[slot] = item;
        }
        foreach (var (slot, quantity) in input.Counts)
        {
            if (!Valid(slot) || quantity < 1) return false;
            var existing = proposed.GetValueOrDefault(slot, ItemHint.From(bag.Slots[slot]));
            if (existing == null) return false;
            proposed[slot] = existing with { Quantity = quantity };
        }
        foreach (var (slot, item) in input.Worn) worn[slot] = item;
        if (input.CursorChanged) cursor = input.Cursor;
        complete = true;
        return Conserved();
    }

    public static bool MatchesLoss(PrivatePlayerState state, InventoryDelta input, ItemHint expected, out int slot)
    {
        slot = -1;
        if (input.CursorChanged || input.Worn.Count != 0 || input.Size != LobbyProtocol.SlotCount(state.Backpack) ||
            input.Counts.Count + input.Replaced.Count != 1) return false;
        var draft = new BackpackDraft(state);
        return !draft.Apply(input) && draft.TryWithdrawal(out slot, out var item) && item == expected;
    }

    public bool TryWithdrawal(out int slot, out ItemHint? item)
    {
        slot = -1;
        item = null;
        if (!complete || Holding || worn.Count != 0 || proposed.Count != 1) return false;
        var (index, after) = proposed.Single();
        if (source.Backpack.Slots[index] is not { } before || after != null &&
            (!after.Matches(before) || after.Quantity >= before.Quantity)) return false;
        slot = index;
        item = ItemHint.From(before)! with { Quantity = before.Quantity - (after?.Quantity ?? 0) };
        return true;
    }

    private bool Conserved()
    {
        var balance = new Dictionary<ItemHint, long>();
        void Add(ItemHint? hint, int sign)
        {
            if (hint == null) return;
            var key = hint with { Quantity = 1 };
            balance[key] = balance.GetValueOrDefault(key) + (long)sign * hint.Quantity;
        }
        foreach (var (slot, item) in proposed)
        {
            Add(ItemHint.From(source.Backpack.Slots[slot]), 1);
            Add(item, -1);
        }
        foreach (var (slot, item) in worn)
        {
            Add(ItemHint.From(source.Equipment.GetValueOrDefault(slot)), 1);
            Add(item, -1);
        }
        Add(cursor, -1);
        return balance.Values.All(n => n == 0);
    }

    public bool TryFinish(Guid session, out ServerCommand? command)
    {
        command = null;
        if (!complete || Holding || !Conserved()) return false;
        var bag = source.Backpack;
        var slots = proposed.Keys.Where(i => proposed[i] != ItemHint.From(bag.Slots[i])).Order().ToArray();
        var equipment = worn.Keys.Where(i => worn[i] != ItemHint.From(source.Equipment.GetValueOrDefault(i))).ToArray();
        if (equipment.Length != 0)
        {
            if (equipment.Length != 1 || slots.Length != 1) return false;
            var slot = equipment[0];
            int index = slots[0];
            if (ItemHint.From(bag.Slots[index]) != worn[slot] ||
                proposed[index] != ItemHint.From(source.Equipment.GetValueOrDefault(slot))) return false;
            command = worn[slot] == null ? new UnequipItem(session, slot, index, Version)
                : new EquipItem(session, index, slot, Version);
            return true;
        }

        // Keep unchanged quantities at their original positions. Match the remainder
        // deterministically, retaining server instance IDs even for similar tools.
        var available = new Dictionary<int, int>();
        var needed = new Dictionary<int, int>();
        foreach (int i in slots)
        {
            var current = bag.Slots[i];
            var next = proposed[i];
            int keep = current != null && next?.Matches(current) == true ? Math.Min(next.Quantity, current.Quantity) : 0;
            available[i] = (current?.Quantity ?? 0) - keep;
            needed[i] = (next?.Quantity ?? 0) - keep;
        }
        var moves = ImmutableArray.CreateBuilder<StackMove>();
        foreach (int to in slots)
        {
            foreach (int from in slots)
            {
                if (needed[to] == 0) break;
                if (available[from] == 0 || !proposed[to]!.Matches(bag.Slots[from]!)) continue;
                int count = Math.Min(needed[to], available[from]);
                moves.Add(new(from, to, count));
                needed[to] -= count;
                available[from] -= count;
            }
            if (needed[to] != 0) return false;
        }
        if (moves.Count > 0) command = new ReorderBackpack(session, Version, moves.ToImmutable());
        return true;
    }
}
