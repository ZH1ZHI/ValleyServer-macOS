using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A descriptor can only identify something already in a server slot. Even valid
// descriptors cannot introduce attributes, consume a stack or grant a new item.
internal sealed record ItemHint(string Id, ItemQuality Quality, int Quantity, int Upgrade = 0, int? Charge = null)
{
    public static ItemHint? From(ItemStack? stack) => stack == null ? null :
        new(stack.DefinitionId, stack.Quality, stack.Quantity, Math.Min(4, stack.Instance?.UpgradeLevel ?? 0),
            stack.DefinitionId == "watering-can" ? stack.Instance?.Charge : null);

    public bool Matches(ItemStack stack) => this with { Quantity = stack.Quantity } == From(stack);
}

internal sealed class InventoryDelta
{
    public RodDelta? Rod { get; private set; }
    public int? RefillSlot { get; private set; }
    public int? RefillCapacity { get; private set; }
    public int? Size { get; private set; }
    public Dictionary<int, ItemHint?> Replaced { get; } = [];
    public Dictionary<int, int> Counts { get; } = [];
    public Dictionary<EquipmentSlot, ItemHint?> Worn { get; } = [];
    public bool CursorChanged { get; set; }
    public ItemHint? Cursor { get; set; }
    public bool Empty => !CursorChanged && Replaced.Count == 0 && Counts.Count == 0 && Worn.Count == 0;

    public bool ReadItems(ref NetReader r, NetVersion version)
    {
        bool replace = r.Boolean();
        var inventory = r.Block();
        return !replace && ReadList(ref inventory, version, backpack: true);
    }

    public bool ReadList(ref NetReader inventory, NetVersion version, bool backpack, int minimumCapacity = 10)
    {
        if (!inventory.Fields(1).Has(0)) return false;
        int count = inventory.Int32();
        if ((backpack ? count is not (12 or 24 or 36) : count is < 0 or > 36) || inventory.Boolean()) return false;
        Size = count;
        var items = inventory.Block();
        int capacity = Math.Max(minimumCapacity, (count + 9) / 10 * 10);
        var indices = items.Fields(capacity);
        for (int i = 0; i < capacity; i++)
        {
            if (!indices.Has(i)) continue;
            if (backpack && i >= count) return false;
            bool replacement = items.Boolean();
            var body = items.Block();
            if (replacement)
            {
                if (!LobbyProtocol.ReadHint(ref body, version, out var hint)) return false;
                Replaced.Add(i, hint);
            }
            else if (!ReadItemEdit(ref body, i, backpack)) return false;
            if (!body.End) return false;
        }
        return items.End && inventory.End;
    }

    // The game updates rendering fields when the active slot changes. They have
    // no gameplay authority. A full can is only a request to use a water source.
    private bool ReadItemEdit(ref NetReader body, int slot, bool backpack)
    {
        int type = body.Byte();
        if (type is 21 or 22 or 23)
        {
            var attributes = body.Take(3);
            if (attributes is [16, 0, 0]) body.Boolean();
            else if (backpack && type == 23 && attributes is [0 or 16, 0, 64])
            {
                if (attributes[0] != 0) body.Boolean();
                int capacity = body.Int32();
                if (RefillSlot.HasValue || capacity != SmithUpgrade.BaseWater &&
                    !SmithUpgrade.Tiers.Any(tier => SmithUpgrade.CanCapacity(tier.Tier) == capacity)) return false;
                RefillCapacity = capacity;
                RefillSlot = slot;
            }
            else return false;
        }
        else if (type == 30 && backpack && Rod == null)
        {
            Rod = RodDelta.Read(ref body, slot);
            if (Rod == null) return false;
        }
        else if (type is 42 or 44)
        {
            var flags = body.Take(6);
            if (flags is not [0 or 16 or 64 or 80, 0 or 4, 0, 0, 0 or 4, 0]) return false;
            if ((flags[0] & 16) != 0) body.Boolean(); // hasBeenInInventory, cosmetic only
            if ((flags[0] & 64) != 0)
            {
                int quantity = body.Int32();
                if (quantity < 1) return false;
                Counts.Add(slot, quantity);
            }
            if (flags[1] != 0) { body.Single(); body.Single(); }
            if (flags[4] != 0) body.Take(16);
        }
        else return false;
        return body.End;
    }

    public static bool ReadRef(ref NetReader r, NetVersion version, out ItemHint? hint)
    {
        bool replace = r.Boolean();
        var item = r.Block();
        hint = null;
        return replace && LobbyProtocol.ReadHint(ref item, version, out hint) && item.End;
    }
}

internal static partial class LobbyProtocol
{
    internal static bool ReadHint(ref NetReader item, NetVersion version, out ItemHint? hint)
    {
        hint = null;
        var created = item.Version();
        if (created.Host > version.Host || created.Client > version.Client) return false;
        string type = item.String(80);
        if (type.Length == 0) return item.End;
        int length = item.Left;
        if (item.Int32() != 0) return false;
        int category = item.Int32();
        if (!item.Boolean()) return false;
        string name = item.String(64);
        item.Int32(); // Sprite index
        item.Boolean(); // hasBeenInInventory is a local display flag.
        if (!item.Boolean()) return false;
        string id = item.String(32);
        int quantity = item.Int32();
        int quality = item.Int32();
        if (quantity < 1 || quality is not (0 or 1 or 2 or 4) || item.Boolean() || item.Int32() != 0) return false;
        int suffix = item.Left;
        var grade = FarmToolProfile.Identify(type, id, name, length);
        string? definition = (type, id) switch
        {
            _ when grade != null && category == -99 && quantity == 1 => grade.Definition,
            ("StardewValley.Tools.MeleeWeapon", "47") when length == 338 && category == -99 &&
                name == "Scythe" && quantity == 1 && quality == 0 => "scythe",
            ("StardewValley.Tools.MeleeWeapon", "0") when length == 342 && category == -98 &&
                name == "Rusty Sword" && quantity == 1 && quality == 0 => "rusty-sword",
            ("StardewValley.Tools.Pickaxe", "Pickaxe") when length == 299 && category == -99 &&
                name == "Pickaxe" && quantity == 1 && quality == 0 => "pickaxe",
            ("StardewValley.Tools.MilkPail", "MilkPail") when length == 302 && category == -99 &&
                name == "Milk Pail" && quantity == 1 && quality == 0 => "milk-pail",
            ("StardewValley.Tools.Shears", "Shears") when length == 297 && category == -99 &&
                name == "Shears" && quantity == 1 && quality == 0 => "shears",
            ("StardewValley.Tools.FishingRod", "BambooPole") when length == 343 && category == -99 &&
                name == "Bamboo Pole" && quantity == 1 && quality == 0 => "fishing-rod",
            ("StardewValley.Objects.Hat", "0") when length == 47 => "hat",
            ("StardewValley.Objects.Boots", "504") when length == 62 => "boots",
            ("StardewValley.Objects.Ring", "516") when length == 52 => "ring",
            ("StardewValley.Object", "340") when category == -26 && name == "Wild Honey" &&
                suffix == 90 && WildHoney(ref item) => "cc-340",
            ("StardewValley.Objects.ColoredObject", _) => ReadPreserve(ref item, category, name, id),
            ("StardewValley.Object", _) => Objects.FirstOrDefault(x =>
                x.Value.WireId == id && !Workshop.Flavors.ContainsKey(x.Key) &&
                x.Value.Category == category && x.Value.Name == name && x.Value.Type.Length + 80 == suffix).Key,
            _ => null
        };
        if (definition == null) return false;
        int upgrade = 0;
        if (definition is "tool" or "pickaxe" or "rusty-sword" or "scythe" or "watering-can" or "fishing-rod")
        {
            item.Take(13);
            upgrade = item.Int32();
            if (upgrade is < 0 or > 4 || grade != null && grade.Level != upgrade) return false;
            if (definition is ("fishing-rod" or "rusty-sword" or "scythe") && upgrade != 0) return false;
        }
        // The last field identifies the requested can. Only a server-owned instance
        // with that water level can be transferred, and this never sets its charge.
        int? charge = null;
        if (definition == "watering-can")
        {
            item.Take(item.Left - sizeof(int));
            charge = item.Int32();
            if (charge < 0) return false;
        }
        else item.Take(item.Left);
        hint = new(definition, quality == 4 ? ItemQuality.Iridium : (ItemQuality)quality, quantity, upgrade, charge);
        return item.End;
    }
}
