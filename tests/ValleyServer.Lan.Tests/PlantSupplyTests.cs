using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;
using static RetailTests;

internal static class PlantSupplyTests
{
    private sealed class Save(WorldSnapshot initial) : ISnapshotStore
    {
        internal WorldSnapshot Current = initial;
        public Task<WorldSnapshot?> LoadAsync() => Task.FromResult<WorldSnapshot?>(Current);
        public Task WriteAsync(Guid id, WorldSnapshot updated)
        {
            InitialWorld.Validate(updated);
            Current = updated;
            return Task.CompletedTask;
        }
    }

    private static async Task Upgrade(WorldSnapshot farm)
    {
        foreach (int capacity in new[] { 6, 9 })
        {
            var original = FarmToolTests.LegacyCan(farm, capacity);
            var legacy = new Save(original);
            await LobbySnapshot.ExtendMapsAsync(legacy);
            Check(legacy.Current == original, "map-only extension changed starter cans");
            await LobbySnapshot.ExtendMapsAsync(legacy, supplies: true);
            var extended = legacy.Current;
            Check(extended.Entities!.ItemDefinitions.Single(item => item.Id == "watering-can").WaterCapacity ==
                    (capacity == 6 ? 40 : capacity) && extended.Entities.Inventories == original.Entities!.Inventories &&
                    extended.Revision == original.Revision + (capacity == 6 ? 1 : 0),
                    "change only sample capacity, preserve charges, IDs and custom cans");
            await LobbySnapshot.ExtendMapsAsync(legacy, supplies: true);
            Check(extended == legacy.Current, "can extension should run once");
        }
        var island = farm.Locations.Single(l => l.Id == "IslandSouth");
        ForageSite custom = new(new(19, 29), new("wood", 3));
        var old = farm with
        {
            Locations = farm.Locations.Replace(island, island with { ForageSites = [custom] }),
            Entities = farm.Entities! with { Resources = farm.Entities.Resources.RemoveAll(r => r.LocationId == "IslandSouth") }
        };
        var store = new Save(old);
        await LobbySnapshot.ExtendMapsAsync(store);
        Check(store.Current == old, "ordinary map extension changed existing sites");
        await LobbySnapshot.ExtendMapsAsync(store, supplies: true);
        var saved = store.Current;
        var sites = saved.Locations.Single(l => l.Id == "IslandSouth").ForageSites;
        Check(saved.WorldId == old.WorldId && saved.Revision == old.Revision + 1 &&
            sites.Length == 4 && sites[0] == custom && sites.Any(s => s.Reward.DefinitionId == "cc-852") &&
            saved.Entities!.Resources == old.Entities!.Resources, "lost world state or duplicated a tile");
        await LobbySnapshot.ExtendMapsAsync(store, supplies: true);
        Check(saved == store.Current, "second supply migration rewrote save");
        Console.WriteLine("PASS additive optional farm supply upgrade leaves custom nodes and live resources alone");

        var forest = farm.Locations.Single(l => l.Id == "Forest");
        var previous = forest with { ForageSites = forest.ForageSites.RemoveAll(s => Woodlot.Seeds.ContainsKey(s.Reward.DefinitionId)) };
        var older = farm with
        {
            Locations = farm.Locations.Replace(forest, previous),
            Entities = farm.Entities! with
            {
                ItemDefinitions = farm.Entities.ItemDefinitions.RemoveAll(d => d.Tree == TreeKind.Wild || d.Id == "tapper"),
                Resources = farm.Entities.Resources.RemoveAll(r => r.LocationId == "Forest" &&
                    !previous.ForageSites.Any(x => x.Tile == r.Position))
            }
        };
        InitialWorld.Validate(older);
        store = new Save(older);
        await LobbySnapshot.ExtendMapsAsync(store, supplies: true);
        saved = store.Current;
        Check(saved.Entities!.ItemDefinitions.Any(d => d.Id == "tapper") &&
            Woodlot.Seeds.Keys.All(id => saved.Locations.Single(l => l.Id == "Forest").ForageSites
                .Count(s => s.Reward.DefinitionId == id) == 1), "old farm lacks tapper or tree seeds");
        await LobbySnapshot.ExtendMapsAsync(store, supplies: true);
        Check(saved == store.Current && saved.Entities!.Inventories == older.Entities.Inventories &&
            saved.Entities.Resources == older.Entities.Resources, "woodlot upgrade rewrote save or live resources");
        Console.WriteLine("PASS old world tree seed upgrade, existing inventory, active nodes and idempotence");
    }

    public static async Task Run()
    {
        foreach (var (day, scene, x, y, seed, price) in new[]
            { (5, "Forest", 27, 12, 347, 1000), (13, "Town", 43, 58, 745, 100) })
        {
            var fair = CartTests.Market(day, 1200);
            await using var host = await LobbySnapshot.OpenAsync(new Store(), fair);
            await using var pairs = new LanFixture(host);
            await pairs.Join(1);
            await Enter(pairs, 1, scene, x, y);
            string command = $"!buy {seed} 1 purchase";
            string reply = await Order(pairs, 1, command);
            Check(reply.Contains("Purchased"), $"seed {seed} could not be purchased. {reply}");
            Check((await Order(pairs, 1, command)).Contains("Already processed"), "purchase replay");
            var after = (await host.InspectAsync()).World;
            Check(Bag(after).Slots[9]?.DefinitionId == $"seed-{seed}" && after.Wallet.Gold[0] == 5000 - price,
                "sale amount");
            InitialWorld.Validate(after);
        }
        var farm = Farm(2000);
        InitialWorld.Validate(farm);
        await Upgrade(farm);
        var sites = farm.Locations.Where(l => !l.ForageSites.IsDefaultOrEmpty)
            .SelectMany(l => l.ForageSites.Select(site => (l.Id, Site: site))).ToArray();
        foreach (var crop in SpecialCrop.All)
        {
            Check(LobbyProtocol.Mapped(new(crop.SeedId, 1)) && LobbyProtocol.Mapped(new(crop.ProductId, 1)),
                $"wire mapping for {crop.Seed}");
            if (!crop.Seed.EndsWith("Seeds", StringComparison.Ordinal)) continue;
            var site = sites.SingleOrDefault(s => s.Site.Reward.DefinitionId == crop.SeedId);
            Check(site.Site != null && site.Site.Season == crop.Seasons.Single() &&
                LobbyProtocol.VisibleForage(new(new(site.Id, site.Site.Tile, ResourceNodeKind.Forage, 1, 1), site.Site.Reward)),
                $"seasonal pickup for {crop.Seed}");
        }
        foreach (string key in new[] { "cc-881", "cc-851", "cc-852", "cc-719" })
            Check(sites.Any(s => s.Id == "IslandSouth" && s.Site.Reward.DefinitionId == key &&
                LobbyProtocol.Mapped(s.Site.Reward)), $"island material {key}");

        await using (var engine = await LobbySnapshot.OpenAsync(new Store(), farm))
        {
            await using var lan = new LanFixture(engine);
            await lan.Join(1);
            lan.Send(1, WorldProtocolTests.Warp(1, "SandyHouse", 2, 7, 36));
            await lan.Expect(1, 3, null, true);
            Check((await engine.InspectAsync()).OnlinePlayers.Single().LocationId == "Farm", "Oasis travel bypass");
        }
        farm = farm with { TeamFlags = farm.TeamFlags.Add(TravelProgress.Practice, new(TravelProgress.Enabled, 1, "test")) };
        var bag = Bag(farm);
        farm = WithBag(farm, bag with { Slots = bag.Slots.SetItem(9, new("cc-852", 5)) });
        await using (var engine = await LobbySnapshot.OpenAsync(new Store(), farm))
        {
            await using var lan = new LanFixture(engine);
            await lan.Join(1);
            await Enter(lan, 1, "Desert", 6, 52);
            await Enter(lan, 1, "SandyHouse", 2, 7);
            Check((await Order(lan, 1, "!buy 478 1")).Contains("InventoryFull"), "full backpack charged");
            await Enter(lan, 1, "Desert", 6, 52);
            Check((await Order(lan, 1, "!trade 69")).Contains("InvalidLocation"), "island trade outside island");
            await Enter(lan, 1, "IslandSouth", 21, 41);
            Check((await Order(lan, 1, "!trade 69")).Contains("sapling-69"), "banana trade");
            string retry = await Order(lan, 1, "!trade 69");
            Check(retry.Contains("InsufficientItems") || retry.Contains("StaleInventory"), $"trade retry returned {retry}");
            var after = (await engine.InspectAsync()).World;
            Check(Bag(after).Slots[9] is { DefinitionId: "sapling-69", Quantity: 1 } &&
                after.Wallet.Gold[0] == 2000, "exchange not atomic");
            InitialWorld.Validate(after);
        }
        Console.WriteLine("PASS seasonal seeds, Oasis travel, full bag, island barter and retry");
    }
}
