using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Match unchanged quantities first, then distribute the surplus deterministically.
// Only source slots are referenced by the resulting commands. Item instances,
// durability and upgrade data always come from the engine.
internal sealed record StackLayout(ImmutableArray<StackMove> Moves,
    Dictionary<int, int> Remaining, Dictionary<int, int> Missing)
{
    internal static StackLayout Plan(InventoryState inventory, int[] slots, IReadOnlyDictionary<int, ItemHint?> desired)
    {
        var available = new Dictionary<int, int>();
        var needed = new Dictionary<int, int>();
        foreach (int i in slots)
        {
            var current = inventory.Slots[i];
            var next = desired[i];
            int keep = current != null && next?.Matches(current) == true ? Math.Min(next.Quantity, current.Quantity) : 0;
            if (current != null && current.Quantity > keep) available.Add(i, current.Quantity - keep);
            if (next != null && next.Quantity > keep) needed.Add(i, next.Quantity - keep);
        }
        var moves = ImmutableArray.CreateBuilder<StackMove>();
        foreach (int to in slots)
        {
            if (!needed.TryGetValue(to, out int missing)) continue;
            foreach (int from in slots)
            {
                if (!available.TryGetValue(from, out int stack) || !desired[to]!.Matches(inventory.Slots[from]!)) continue;
                int count = Math.Min(missing, stack);
                moves.Add(new(from, to, count));
                if (count == stack) available.Remove(from);
                else available[from] = stack - count;
                missing -= count;
                if (missing == 0) break;
            }
            if (missing == 0) needed.Remove(to);
            else needed[to] = missing;
        }
        return new(moves.ToImmutable(), available, needed);
    }
}
