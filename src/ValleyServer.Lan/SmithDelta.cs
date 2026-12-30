using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Fields 104/105 are a description of what the buyer saw. They can
// neither create an item nor make an existing order ready.
internal sealed record SmithDelta(bool Replaced, ItemHint? Tool, int? Days)
{
    public static bool ValidBag(InventoryState bag, InventoryDelta items) =>
        items.Size == LobbyProtocol.SlotCount(bag) && !items.CursorChanged && items.Worn.Count == 0 &&
        items.RefillSlot == null && items.Rod == null;

    public int? CollectionSlot(InventoryState bag, InventoryDelta items, ToolUpgradeOrder order)
    {
        if (!Replaced || Tool != null || Days is not (null or 0) || !order.Ready || !order.AtBlacksmith ||
            items.Counts.Count != 0 || items.Replaced.Count != 1) return null;
        var (slot, item) = items.Replaced.Single();
        return slot >= 0 && slot < Math.Min(bag.Slots.Length, LobbyProtocol.SlotCount(bag)) &&
            bag.Slots[slot] == null && item == ItemHint.From(order.Tool) ? slot : null;
    }

    public (int Slot, int Row, SmithUpgrade Offer)? Deposit(InventoryState bag, InventoryDelta items)
    {
        if (!Replaced || Days != 2 || Tool is not { Id: "tool" or "watering-can", Quantity: 1 } tool ||
            SmithUpgrade.At(tool.Upgrade) is not { } offer) return null;
        int limit = Math.Min(bag.Slots.Length, LobbyProtocol.SlotCount(bag));
        int source = -1, remaining = SmithUpgrade.BarCount;
        foreach (int slot in items.Replaced.Keys.Concat(items.Counts.Keys))
        {
            if (slot < 0 || slot >= limit || bag.Slots[slot] is not { } before) return null;
            int after = 0;
            if (items.Counts.TryGetValue(slot, out int count))
            {
                if (items.Replaced.ContainsKey(slot) || count <= 0) return null;
                after = count;
            }
            else if (items.Replaced[slot] is { } item)
            {
                if (!item.Matches(before)) return null;
                after = item.Quantity;
            }
            if (before.DefinitionId == tool.Id && before.Instance is { } current)
            {
                if (source >= 0 || after != 0 || current.UpgradeLevel + 1 != tool.Upgrade ||
                    tool.Quality != before.Quality) return null;
                source = slot;
            }
            else
            {
                if (before.DefinitionId != offer.BarId || before.Quality != ItemQuality.Normal ||
                    after >= before.Quantity || before.Quantity - after > remaining) return null;
                remaining -= before.Quantity - after;
            }
        }
        if (source < 0 || remaining != 0) return null;
        // The stock key is a row number among available tools, independent
        // of backpack order. An iridium hoe no longer has an upgrade row.
        int row = 1;
        if (tool.Id == "watering-can")
        {
            var visible = bag.Slots.Take(limit);
            if (visible.Any(s => s is { DefinitionId: "tool", Instance.UpgradeLevel: < 4 })) row++;
            if (visible.Any(s => s?.DefinitionId == "pickaxe")) row++;
        }
        return (source, row, offer);
    }
}
