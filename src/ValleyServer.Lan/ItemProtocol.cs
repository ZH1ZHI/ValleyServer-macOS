using System.Globalization;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // The engine owns item identities, instance attributes and quantities. Only explicitly
    // mapped entries can be displayed or selected. Omitted slots keep their original index.
    private sealed record ObjectInfo(int Index, string Name, int Category, int Price,
        string Type = "Basic", int Edibility = -300);

    private static readonly Dictionary<string, ObjectInfo> Objects = new(StringComparer.Ordinal)
    {
        ["ore"] = new(378, "Copper Ore", -15, 5),
        ["bait"] = new(685, "Bait", -21, 1),
        ["wood"] = new(388, "Wood", -16, 2),
        ["fence"] = new(322, "Wood Fence", -8, 1, "Crafting"),
        ["gate"] = new(325, "Gate", -8, 4, "Crafting"),
        ["stone"] = new(390, "Stone", -16, 2),
        ["chest"] = new(130, "Chest", -9, 0, "Crafting"),
        ["sign"] = new(37, "Wood Sign", -9, 5, "Crafting"),
        ["preserver"] = new(15, "Preserves Jar", -9, 50, "Crafting"),
        ["pickled-turnip"] = new(342, "Pickles", -26, 100),
        ["turnip-seed"] = new(472, "Parsnip Seeds", -74, 10, "Seeds"),
        ["turnip"] = new(24, "Parsnip", -75, 35, Edibility: 10),
        ["bean-seed"] = new(473, "Bean Starter", -74, 30, "Seeds"),
        ["bean"] = new(188, "Green Bean", -75, 40, Edibility: 10),
        ["fertilizer"] = new(368, "Basic Fertilizer", -19, 2),
        ["quality-fertilizer"] = new(369, "Quality Fertilizer", -19, 10),
        ["retaining-soil"] = new(370, "Basic Retaining Soil", -19, 4)
    };

    static LobbyProtocol()
    {
        foreach (var fish in FishSpecies.All)
            Objects.Add(fish.ItemId, new(fish.Number, fish.Name, -4, fish.Price, "Fish"));
        // A cursor purchase creates a new client object. Its protocol name
        // must match the same item on the server before the bag edit is paired.
        foreach (var crop in MarketCrop.All)
        {
            string name = crop.ProductNumber switch
            {
                190 => "Cauliflower", 192 => "Potato", 254 => "Melon", 256 => "Tomato", 258 => "Blueberry",
                260 => "Hot Pepper", 270 => "Corn", 272 => "Eggplant", 276 => "Pumpkin", 280 => "Yam",
                376 => "Poppy", 262 => "Wheat", 266 => "Red Cabbage",
                _ => throw new InvalidOperationException($"Missing product mapping for {crop.ProductId}")
            };
            int category = crop.ProductNumber switch { 254 or 258 or 260 => -79, 376 => -80, _ => -75 };
            string seed = crop.SeedNumber == 482 ? "Pepper Seeds" : name + " Seeds";
            Objects.Add(crop.SeedId, new(crop.SeedNumber, seed, -74, crop.Cost / 2, "Seeds"));
            Objects.Add(crop.ProductId, new(crop.ProductNumber, name, category, crop.SalePrice));
        }
        // The installed client localizes these IDs. Use the same base price as
        // the shipping ledger. Quality is transmitted separately.
        foreach (int number in StandardBundles.ObjectIds)
        {
            string id = StandardBundles.ItemId(number);
            if (id.StartsWith("cc-", StringComparison.Ordinal) && !Objects.ContainsKey(id))
            {
                int category = BundleForage.ByItem.TryGetValue(id, out var forage) ? forage.Category : 0;
                Objects.Add(id, new(number, "Offering " + number.ToString(CultureInfo.InvariantCulture),
                    category, ShippingState.Quote(new(id, 1))));
            }
        }
    }

    internal static bool Mapped(ItemStack? item) => item != null &&
        (Objects.ContainsKey(item.DefinitionId) || item.DefinitionId is "tool" or "watering-can" or "fishing-rod"
            or "hat" or "boots" or "ring");

    // 1.6.15 toolbar rows contain 12 items. Leave any excess standalone slots intact on
    // the server. A smaller bag is padded with non-selectable empty cells on the client.
    internal static int SlotCount(InventoryState bag) => Math.Clamp((bag.Slots.Length + 11) / 12, 1, 3) * 12;

    private static void Backpack(BinaryWriter w, InventoryState bag, NetVersion version)
    {
        version.Write(w);
        w.Write("StardewValley.Inventories.Inventory");
        WriteItemList(w, bag.Slots, SlotCount(bag), version);
    }

    private static void WriteItemList(BinaryWriter w, IReadOnlyList<ItemStack?> slots, int count, NetVersion version,
        int minimumCapacity = 10)
    {
        w.Write(count);
        Reference(w, "Netcode.NetArray`2");
        w.Write("StardewValley.Item"); w.Write("Netcode.NetRef`1"); w.Write("StardewValley.Item");
        int capacity = Math.Max(minimumCapacity, (count + 9) / 10 * 10);
        w.Write(capacity);
        for (int i = 0; i < capacity; i++)
            WriteItem(w, i < count && i < slots.Count ? slots[i] : null, version);
    }

    internal static void WriteItem(BinaryWriter w, ItemStack? item, NetVersion version)
    {
        if (item == null || !Mapped(item)) { w.Write((short)0); return; }
        version.Write(w);
        switch (item.DefinitionId)
        {
            case "tool":
                Tool(w, item, "Hoe", "Hoe", 21, 47);
                break;
            case "watering-can":
                Tool(w, item, "WateringCan", "Watering Can", 273, 296);
                w.Write(false); w.Write(item.Instance?.Charge ?? 0);
                break;
            case "fishing-rod":
                Tool(w, item, "FishingRod", "Bamboo Pole", 8, 8, "BambooPole");
                Zeros(w, 9); w.Write(-1);  // idle bobber and cast direction
                Zeros(w, 24);              // no queued events or motion
                break;
            case "hat":
                ItemHeader(w, item, "Objects.Hat", -95, "Cowboy Hat", -1, "0");
                w.Write(true); w.Write(true); w.Write(0);
                break;
            case "boots":
                ItemHeader(w, item, "Objects.Boots", -97, "Sneakers", -1, "504");
                w.Write(1); w.Write(0); w.Write(504); w.Write(50); w.Write(0); w.Write(false);
                break;
            case "ring":
                ItemHeader(w, item, "Objects.Ring", -96, "Small Glow Ring", 516, "516");
                w.Write(100);
                break;
            default:
                WriteBasicObject(w, item);
                break;
        }
    }

    private static void WriteBasicObject(BinaryWriter w, ItemStack item, Position? forage = null)
    {
        ObjectInfo obj = Objects[item.DefinitionId];
        ItemHeader(w, item, "Object", obj.Category, obj.Name, obj.Index, obj.Index.ToString(CultureInfo.InvariantCulture));
        w.Write((float)(forage?.X ?? 0)); w.Write((float)(forage?.Y ?? 0));
        w.Write(0L);
        Text(w, obj.Type);
        w.Write(true); w.Write(true); w.Write(forage.HasValue); Zeros(w, 2); w.Write(true);
        w.Write(0); w.Write(obj.Price); w.Write(obj.Edibility); w.Write(0);
        bool big = obj.Category == -9;
        w.Write(big); w.Write(big); w.Write(big);
        Zeros(w, 13);
        if (forage is { } tile)
        {
            w.Write((int)tile.X * 64); w.Write((int)tile.Y * 64);
            w.Write(64); w.Write(64);
        }
        else Zeros(w, 16);
        Zeros(w, 8);
    }

    private static void ItemHeader(BinaryWriter w, ItemStack item, string type, int category, string name, int index, string id)
    {
        w.Write("StardewValley." + type);
        w.Write(0); w.Write(category); Text(w, name); w.Write(index); w.Write(false); Text(w, id);
        w.Write(item.Quantity); w.Write(item.Quality == ItemQuality.Iridium ? 4 : (int)item.Quality);
        w.Write(false); w.Write(0);
    }

    private static void Tool(BinaryWriter w, ItemStack item, string id, string name, int sprite, int menu,
        string? itemId = null)
    {
        ItemHeader(w, item, "Tools." + id, -99, name, -1, itemId ?? id);
        w.Write(sprite); w.Write(sprite); w.Write(menu);
        w.Write(false); w.Write(Math.Min(4, item.Instance?.UpgradeLevel ?? 0)); w.Write(0);
        w.Write(id == "FishingRod" ? 2 : 0);
        if (id == "FishingRod") w.Write(0); // two unoccupied attachment references
        ObjectList(w, "StardewValley.Enchantments.BaseEnchantment");
        w.Write(false); w.Write(1f);
        StringList(w);
    }
}
