using System.Globalization;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // The engine owns item identities, instance attributes and quantities. Only explicitly
    // mapped entries can be displayed or selected. Omitted slots keep their original index.
    private sealed record ObjectInfo(int Index, string Name, int Category, int Price,
        string Type = "Basic", int Edibility = -300, string? Key = null)
    {
        public string WireId => Key ?? Index.ToString(CultureInfo.InvariantCulture);
    }

    private static readonly Dictionary<string, ObjectInfo> Objects = new(StringComparer.Ordinal)
    {
        ["grass-starter"] = new(297, "Grass Starter", 0, 50, "Crafting"),
        ["tapper"] = new(105, "Tapper", -9, 0, "Crafting"),
        ["ore"] = new(378, "Copper Ore", -15, 5),
        ["berry"] = new(296, "Salmonberry", -79, 5, Edibility: 10),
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
        Objects.Add("cc-178", new(178, "Hay", 0, 0));
        foreach (var (number, name) in new[] { (80, "Quartz"), (86, "Earth Crystal"), (84, "Frozen Tear"),
            (82, "Fire Quartz"), (62, "Aquamarine"), (536, "Frozen Geode") })
        {
            string id = StandardBundles.ItemId(number);
            Objects.Add(id, new(number, name, BundleForage.ByItem[id].Category, ShippingState.Quote(new(id, 1)),
                number == 536 ? "Basic" : "Minerals"));
        }
        foreach (var m in Workshop.Machines)
            Objects.TryAdd(m.ItemId, new(m.Number, m.Name, -9, m.Price, "Crafting"));
        foreach (var product in Workshop.Products.Values)
            Objects.Add(product.ItemId, new(product.Number, product.Name, product.Category, product.Price, product.Type, product.Food));
        foreach (var product in Ranch.Products.Values)
            Objects.Add(product.ItemId, new(product.Number, product.Name, product.Category, product.Price, Edibility: product.Food));
        foreach (var item in TravelingCart.Products)
        {
            if (Objects.ContainsKey(item.ItemId) || MarketCrop.All.Any(c => c.ProductId == item.ItemId)) continue;
            ObjectInfo Product(string name, int category, int food = -300, string type = "Basic") =>
                new(item.Number, name, category, item.BasePrice, type, food);
            Objects.Add(item.ItemId, item.Number switch
            {
                186 => Product("Large Milk", -6, 20), 182 or 174 => Product("Large Egg", -5, 15),
                438 => Product("L. Goat Milk", -6, 35), 440 => Product("Wool", -18),
                442 => Product("Duck Egg", -5, 15), 432 => Product("Truffle Oil", -26, 15),
                428 => Product("Cloth", -26), 426 => Product("Goat Cheese", -26, 50),
                424 => Product("Cheese", -26, 50), 340 => Product("Honey", -26), 344 => Product("Jelly", -26),
                613 => Product("Apple", -79, 15), 634 => Product("Apricot", -79, 15),
                635 => Product("Orange", -79, 15), 636 => Product("Peach", -79, 15),
                637 => Product("Pomegranate", -79, 15), 638 => Product("Cherry", -79, 15),
                156 => Product("Ghostfish", -4, 15, "Fish"),
                715 => Product("Lobster", -4, type: "Fish"), 716 => Product("Crayfish", -4, type: "Fish"),
                717 => Product("Crab", -4, type: "Fish"), 718 => Product("Cockle", -4, type: "Fish"),
                719 => Product("Mussel", -4, type: "Fish"), 720 => Product("Shrimp", -4, type: "Fish"),
                721 => Product("Snail", -4, type: "Fish"), 722 => Product("Periwinkle", -4, type: "Fish"),
                723 => Product("Oyster", -4, type: "Fish"), 372 => Product("Clam", -4, type: "Fish"),
                334 => Product("Copper Bar", -15), 335 => Product("Iron Bar", -15), 336 => Product("Gold Bar", -15),
                337 => Product("Iridium Bar", -15), 787 => Product("Battery Pack", -16), 709 => Product("Hardwood", -16),
                768 => Product("Solar Essence", -28), 769 => Product("Void Essence", -28),
                724 => Product("Maple Syrup", -27, 20), 259 => Product("Fiddlehead Fern", -75, 10),
                430 => Product("Truffle", -17, 5), 228 => Product("Maki Roll", -7, 40, "Cooking"),
                194 => Product("Fried Egg", -7, 20, "Cooking"), 422 => Product("Purple Mushroom", -81, 50),
                392 => Product("Nautilus Shell", -23), 725 => Product("Oak Resin", -27),
                348 => Product("Wine", -26, 20), 446 => Product("Rabbit's Foot", -18),
                397 => Product("Sea Urchin", -23), 421 => Product("Sunflower", -80, 18),
                444 => Product("Duck Feather", -18), 420 => Product("Red Mushroom", -81, -50),
                _ => throw new InvalidOperationException($"Missing stock item {item.Number}")
            });
        }
        Objects.Add("cc-91", new(91, "Banana", -79, 150, Edibility: 30));
        Objects.Add("cc-834", new(834, "Mango", -79, 130, Edibility: 40));
        foreach (var species in Woodlot.Species)
            Objects.Add(species.SeedId, new(species.Number, species.Name, -74, species.Price, "Crafting"));
        foreach (var sapling in Orchard.All)
        {
            var product = Objects[sapling.ProductId];
            Objects.Add(sapling.SeedId, new(sapling.Sapling, product.Name + " Sapling", -74,
                sapling.Price == 0 ? 850 : sapling.Price / 4));
        }
        // A cursor purchase creates a new client object. Its protocol name
        // must match the same item on the server before the bag edit is paired.
        foreach (var crop in MarketCrop.All)
        {
            string name = crop.ProductNumber switch
            {
                190 => "Cauliflower", 192 => "Potato", 254 => "Melon", 256 => "Tomato", 258 => "Blueberry",
                260 => "Hot Pepper", 270 => "Corn", 272 => "Eggplant", 276 => "Pumpkin", 280 => "Yam",
                376 => "Poppy", 262 => "Wheat", 266 => "Red Cabbage",
                248 => "Garlic", 271 => "Unmilled Rice", 250 => "Kale", 591 => "Tulip", 597 => "Blue Jazz",
                264 => "Radish", 304 => "Hops", 593 => "Summer Spangle", 421 => "Sunflower", 398 => "Grape",
                300 => "Amaranth", 274 => "Artichoke", 278 => "Bok Choy", 282 => "Cranberries", 595 => "Fairy Rose",
                _ => throw new InvalidOperationException($"Missing product mapping for {crop.ProductId}")
            };
            int category = crop.ProductNumber switch
            {
                254 or 258 or 260 or 398 or 282 => -79, 376 or 591 or 597 or 593 or 421 or 595 => -80, _ => -75
            };
            string seed = crop.SeedNumber switch
            {
                482 => "Pepper Seeds", 273 => "Rice Shoot", 427 => "Tulip Bulb", 429 => "Jazz Seeds",
                302 => "Hops Starter", 301 => "Grape Starter", 455 => "Spangle Seeds", 493 => "Cranberry Seeds",
                425 => "Fairy Seeds", _ => name + " Seeds"
            };
            Objects.Add(crop.SeedId, new(crop.SeedNumber, seed, -74, crop.SeedNumber == 431 ? 20 : crop.Cost / 2, "Seeds"));
            Objects.Add(crop.ProductId, new(crop.ProductNumber, name, category, crop.SalePrice));
        }
        Objects.Add("cc-770", new(770, "Mixed Seeds", -74, 0, "Seeds"));
        Objects.Add("cc-92", new(92, "Sap", -81, 2));
        Objects.Add("cc-330", new(330, "Clay", -16, 20));
        Objects.Add("cc-881", new(881, "Bone Fragment", -28, 12));
        Objects.Add("cc-851", new(851, "Magma Cap", -81, 400));
        Objects.Add("cc-852", new(852, "Dragon Tooth", -28, 500));
        AddSpecialCrops();
        Objects.TryAdd("cc-396", new(396, "Spice Berry", -79, 80, Edibility: 10));
        Objects.TryAdd("cc-406", new(406, "Wild Plum", -79, 80, Edibility: 10));
        AddArtisanGoods();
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
            or "pickaxe" or "rusty-sword" or "scythe" or "milk-pail" or "shears" or "hat" or "boots" or "ring");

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
        WriteItemArray(w, slots, count, version, minimumCapacity);
    }

    private static void WriteItemArray(BinaryWriter w, IReadOnlyList<ItemStack?> slots, int count, NetVersion version,
        int minimumCapacity = 10)
    {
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
            case "watering-can":
                var grade = FarmToolProfile.For(item);
                Tool(w, item, grade.Type, grade.Name, grade.Sprite, grade.Icon, grade.ItemId);
                if (item.DefinitionId == "watering-can")
                {
                    w.Write(false);
                    w.Write(item.Instance?.Charge ?? 0);
                }
                break;
            case "scythe":
            case "rusty-sword":
                bool scythe = item.DefinitionId == "scythe";
                if (scythe) Tool(w, item, "MeleeWeapon", "Scythe", 47, 47, "47");
                else Tool(w, item, "MeleeWeapon", "Rusty Sword", 0, 0, "0");
                w.Write(3); w.Write(scythe ? 1 : 2); w.Write(scythe ? 3 : 5);
                Zeros(w, 16);
                w.Write(1f); w.Write(0.02f); w.Write(3f);
                w.Write(false); Zeros(w, 8);
                break;
            case "pickaxe":
                Tool(w, item, "Pickaxe", "Pickaxe", 105, 131);
                w.Write(0);
                break;
            case "milk-pail":
                Tool(w, item, "MilkPail", "Milk Pail", 6, 6);
                w.Write(0); // use event
                break;
            case "shears":
                Tool(w, item, "Shears", "Shears", 7, 7);
                w.Write(0);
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

    private static void WriteBasicObject(BinaryWriter w, ItemStack item, Position? forage = null, ObjectInfo? rock = null,
        bool spawned = true, bool flipped = false)
    {
        ObjectInfo obj = rock ?? Objects[item.DefinitionId];
        bool flavored = Workshop.Flavors.TryGetValue(item.DefinitionId, out var good);
        ItemHeader(w, item, flavored ? "Objects.ColoredObject" : "Object", obj.Category, obj.Name, obj.Index, obj.WireId);
        w.Write((float)(forage?.X ?? 0)); w.Write((float)(forage?.Y ?? 0));
        w.Write(0L);
        Text(w, obj.Type);
        w.Write(true); w.Write(true); w.Write(spawned && forage.HasValue && rock == null); Zeros(w, 2); w.Write(true);
        w.Write(0); w.Write(obj.Price); w.Write(obj.Edibility); w.Write(0);
        bool big = obj.Category == -9;
        w.Write(big); w.Write(big); w.Write(big);
        Zeros(w, 2); w.Write(flipped); Zeros(w, 6);
        w.Write(rock == null ? 0 : 1); // remaining hits on a breakable rock
        if (forage is { } tile)
        {
            w.Write((int)tile.X * 64); w.Write((int)tile.Y * 64);
            w.Write(64); w.Write(64);
        }
        else Zeros(w, 16);
        if (good == null) Zeros(w, 8);
        else
        {
            w.Write(true);
            w.Write((short)good.Kind);
            Text(w, good.Parent);
            Zeros(w, 6);
            w.Write(PreserveTint(good.Parent));
            w.Write(false);
        }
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
        ItemHeader(w, item, "Tools." + id, item.DefinitionId == "rusty-sword" ? -98 : -99, name, -1, itemId ?? id);
        w.Write(sprite); w.Write(sprite); w.Write(menu);
        w.Write(false); w.Write(id is "MilkPail" or "Shears" ? -1 : Math.Min(4, item.Instance?.UpgradeLevel ?? 0)); w.Write(0);
        w.Write(id == "FishingRod" ? 2 : 0);
        if (id == "FishingRod") w.Write(0); // two unoccupied attachment references
        ObjectList(w, "StardewValley.Enchantments.BaseEnchantment");
        w.Write(false); w.Write(1f);
        StringList(w);
    }
}
