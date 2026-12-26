using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

// A supply audit, separate from menu/transport acceptance. Only count repeatable
// sources exposed to ordinary players. A number in the item registry is not a source.
internal static class FreshFarmSupply
{
    private static readonly string[] Rooms = ["茶水间", "工艺室", "鱼缸", "锅炉房", "金库", "布告栏"];

    public static void Run(bool print = false)
    {
        var farm = LobbySnapshot.NewFarm();
        var definitions = farm.Entities!.ItemDefinitions.ToDictionary(d => d.Id);
        var sites = farm.Locations.Where(l => !l.ForageSites.IsDefaultOrEmpty)
            .SelectMany(l => l.ForageSites.Select(site => (l.Id, Site: site))).ToArray();
        var sources = new Dictionary<string, ItemQuality>();
        foreach (var (map, site) in sites)
        {
            var node = new ResourceNode(map, site.Tile, ResourceNodeKind.Forage, 1, 1);
            if (!LobbyProtocol.VisibleForage(new(node, site.Reward)) || !LobbyProtocol.Mapped(site.Reward)) continue;
            var reward = site.Reward;
            if (!sources.TryGetValue(reward.DefinitionId, out var quality) || reward.Quality > quality)
                sources[reward.DefinitionId] = reward.Quality;
        }
        // Include a retail source only when the host can actually sell its
        // seed in a supported season. Exclude starting inventory and fixtures.
        bool Sold(string id) => ShopOffer.Find(id)?.Available(definitions) == true && LobbyProtocol.Mapped(new(id, 1)) &&
            Enumerable.Range(0, 8).Any(s => RetailCatalog.UnitPrice("SeedShop", id, false, ItemQuality.Normal, 1 + s * 28) > 0);
        foreach (var crop in MarketCrop.All.Where(c => Sold(c.SeedId)))
            sources[crop.SeedId] = ItemQuality.Normal;
        var maximum = Sold("quality-fertilizer") ? ItemQuality.Gold :
            Sold("fertilizer") ? ItemQuality.Silver : ItemQuality.Normal;
        foreach (var seed in definitions.Values.Where(d => d.Crop != null && sources.ContainsKey(d.Id)))
        {
            string id = seed.Crop!.Id;
            if (LobbyProtocol.Mapped(new(id, 1)) && (!sources.TryGetValue(id, out var have) || have < maximum))
                sources[id] = maximum;
        }
        // A stock pole, a compatible map, a legal time and a water tile
        // must all exist. Skill-gated bait is not needed on a Bamboo Pole.
        var water = new Dictionary<string, Position>
        {
            ["Town"] = new(30, 105), ["Mountain"] = new(50, 12), ["Beach"] = new(38, 39),
            ["Woods"] = new(12, 23), ["Desert"] = new(10, 15)
        };
        if (ShopOffer.Find("fishing-rod")?.Available(definitions) == true &&
            RetailCatalog.UnitPrice("FishShop", "fishing-rod", false, ItemQuality.Normal, 1) == 500 &&
            LobbyProtocol.Mapped(new("fishing-rod", 1, Instance: new(Guid.NewGuid()))) &&
            farm.Locations.Any(l => l.Id == "FishShop"))
            foreach (var fish in FishSpecies.All)
            {
                var item = new ItemStack(fish.ItemId, 1);
                if (definitions.ContainsKey(fish.ItemId) && LobbyProtocol.Mapped(item) &&
                    ShippingState.Quote(item) == fish.Price && water.TryGetValue(fish.Location, out var tile) &&
                    farm.Locations.Any(l => l.Id == fish.Location && l.Contains(tile)) &&
                    FishingGround.IsWater(fish.Location, tile) && Enumerable.Range(0, 4).Any(season =>
                        fish.Available(fish.Location, season, fish.Start, WeatherKind.Rain) ||
                        fish.Available(fish.Location, season, fish.Start, WeatherKind.Sunny)))
                    sources[fish.ItemId] = ItemQuality.Normal;
            }
        Check(Enumerable.Range(6, 4).All(id => StandardBundles.Find(id)!.Items.All(Available)) &&
            StandardBundles.Find(10)!.Items.Where(i => !Available(i)).Select(i => i.ObjectId).SequenceEqual([156]),
            "rod catches or missing mine fishing source");
        // Count only observed, dated offers. In particular, a possible
        // single bar is not evidence for a five-bar repair.
        var cartStock = CartTests.CheckAssortments();
        foreach (var (id, total) in cartStock)
        {
            int needed = Math.Max(StandardBundles.BoatCost(TravelingCart.ByItem[id].Number),
                StandardBundles.All.SelectMany(b => b.Items).Where(i => StandardBundles.ItemId(i.ObjectId) == id)
                    .Sum(i => i.Count));
            if (total >= needed && ShopOffer.Find(id)?.Available(definitions) == true &&
                LobbyProtocol.Mapped(new(id, 1)) && farm.Locations.Any(l => l.Id == "Forest"))
                sources.TryAdd(id, ItemQuality.Normal);
        }
        if (ShopOffer.Find("cc-178") is { PerPlayer: >= 10 } hay && hay.Available(definitions) &&
            LobbyProtocol.Mapped(new("cc-178", 10)) && farm.Locations.Any(l => l.Id == "AnimalShop") &&
            RetailCatalog.UnitPrice("AnimalShop", "cc-178", false, ItemQuality.Normal, 3) == 50)
            sources["cc-178"] = ItemQuality.Normal;
        bool Available(StandardIngredient need)
        {
            string id = StandardBundles.ItemId(need.ObjectId);
            return sources.TryGetValue(id, out var quality) && quality >= need.Minimum &&
                definitions[id].MaxStack >= need.Count;
        }

        var materials = StandardBundles.All.Where(b => b.Price == 0).ToArray();
        var vault = StandardBundles.All.Where(b => b.Price > 0).ToArray();
        var parts = StandardBundles.ObjectIds.Select(id => new StandardIngredient(id, StandardBundles.BoatCost(id)))
            .Where(x => x.Count > 0).ToArray();
        Check(materials.Length == 26 && materials.Sum(b => b.Items.Length) == 125 &&
            materials.Sum(b => b.Needed) == 106 && vault.Length == 4 && vault.Sum(b => b.Price) == 42500 &&
            parts.Length == 3, "standard bundle and repair inventory");
        for (int season = 0; season < 4; season++)
        {
            var bundle = StandardBundles.Find(13 + season)!;
            var products = sites.Where(x => x.Site.Season == season && x.Id != "Woods" &&
                BundleForage.ByItem.ContainsKey(x.Site.Reward.DefinitionId)).Select(x => x.Site.Reward).ToArray();
            Check(products.Length == bundle.Needed && bundle.Items.All(need => Available(need) &&
                products.Count(p => p.DefinitionId == StandardBundles.ItemId(need.ObjectId) &&
                    p.Quality >= need.Minimum && p.Quantity == need.Count) == 1) &&
                products.Sum(ShippingState.Quote) == new[] { 195, 230, 250, 417 }[season],
                "seasonal availability, amounts or shipping prices");
        }
        Check(ShippingState.Quote(new("cc-337", 1)) == 1000 && ShippingState.Quote(new("cc-999", 1)) == 0,
            "registry-only items must not become saleable");
        Check(materials.Where(b => b.Room == 1).All(b => b.Items.Count(Available) >= b.Needed) &&
            parts.All(Available), "crafts room or hull supply");
        foreach (var (number, price, amount, place) in new[] { (709, 15, 2, "Woods"), (257, 150, 1, "Woods"),
                     (420, 75, 1, "Woods"), (78, 25, 1, "Mine"), (88, 100, 1, "Desert"), (90, 75, 1, "Desert"),
                     (80, 25, 1, "UndergroundMine1"), (86, 50, 1, "UndergroundMine1"),
                     (84, 75, 1, "UndergroundMine2"), (82, 100, 1, "UndergroundMine2"),
                     (536, 100, 1, "UndergroundMine2"), (62, 180, 1, "UndergroundMine2") })
        {
            var reward = sites.Single(x => x.Id == place &&
                x.Site.Reward.DefinitionId == StandardBundles.ItemId(number)).Site.Reward;
            Check(reward.Quantity == amount && ShippingState.Quote(reward) == price, "bad supply " + number);
        }
        Check(Enumerable.Range(0, 4).All(id => StandardBundles.Find(id)!.Items.All(Available)),
            "seasonal pantry crops lack a source");
        foreach (var bundle in materials)
            Check(bundle.Items.Count(Available) >= bundle.Needed, $"ordinary supply missing for bundle {bundle.Id}");
        if (!print)
        {
            Console.WriteLine("PASS fresh farm supply audit, seasonal bundle quantities, quality and sale prices");
            return;
        }

        static string Format(StandardIngredient item) => item.ObjectId +
            (item.Count == 1 ? "" : "×" + item.Count) + (item.Minimum == ItemQuality.Normal ? "" : " " + item.Minimum);
        string List(IEnumerable<StandardIngredient> items) => string.Join("、", items.Select(Format).DefaultIfEmpty("—"));
        Console.WriteLine("| 包号 | 房间 | 可供槽数 / 需交槽数 | 已有可重复来源 | 尚缺来源或品质的候选项 |");
        Console.WriteLine("|---|---|---|---|---|");
        foreach (var b in StandardBundles.All)
        {
            string prefix = $"| {b.Id} | {Rooms[b.Room]} |";
            if (b.Price > 0) Console.WriteLine($"{prefix} {b.Price}g | 出货结算 | — |");
            else Console.WriteLine($"{prefix} {b.Items.Count(Available)} / {b.Needed} | " +
                $"{List(b.Items.Where(Available))} | {List(b.Items.Where(i => !Available(i)))} |");
        }
        Console.WriteLine($"| 修船 | 船坞 | {parts.Count(Available)} / {parts.Length} | {List(parts.Where(Available))} | " +
            $"{List(parts.Where(i => !Available(i)))} |");
    }
}
