using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class OrchardTests
{
    // The sapling request contains a new, empty 1.6 terrain feature. A client
    // must not be able to choose its age, contents or season.
    private static byte[] Request(long sender, int days = 28, string seed = "633", int fruit = 0) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(new(0, 500), root =>
            {
                root.Fields(NetSchema.Farm, 19);
                root.Edit(NetEdit.Add, new(0, 490), v => { v.Write(60f); v.Write(18f); }, obj =>
                {
                    obj.Write((byte)0); obj.Write("StardewValley.TerrainFeatures.FruitTree");
                    obj.Write(0); obj.Write(0); obj.Write(true); obj.Write(seed);
                    obj.Write(days); obj.Write(fruit); obj.Write((byte)0);
                    obj.Write("Netcode.NetArray`2"); obj.Write("StardewValley.Item");
                    obj.Write("Netcode.NetRef`1"); obj.Write("StardewValley.Item");
                    obj.Write(10); obj.Write(new byte[20]); obj.Write(0); obj.Write(10f);
                    obj.Write(new byte[13]); obj.Write(1);
                });
            });
        }, sender);

    private static byte[] Shake(string product, bool extra) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false); w.Write("Farm");
        w.Root(new(0, 500), root =>
        {
            root.Fields(NetSchema.Farm, 19, 21);
            root.Edit(NetEdit.Update, default, v => { v.Write(60f); v.Write(18f); }, obj =>
            {
                obj.Write(false);
                obj.Block(feature =>
                {
                    feature.Fields(14, 4);
                    feature.Write(0); feature.Write(true);
                    feature.Block(list =>
                    {
                        list.Write((byte)0); list.Write("Netcode.NetArray`2"); list.Write("StardewValley.Item");
                        list.Write("Netcode.NetRef`1"); list.Write("StardewValley.Item");
                        list.Write(10); list.Write(new byte[20]);
                    });
                });
            });
            var key = Guid.NewGuid();
            root.Edit(NetEdit.Add, new(0, 500), v => v.Write(key.ToByteArray()), obj =>
                LobbyProtocol.WriteDrop(obj, new(key.ToString("N"), "Farm", new(60, 18), new(product, 1), 1)));
            if (extra) root.Write(1);
        });
    }, 1);

    private static async Task WildTrees()
    {
        var w = LobbySnapshot.NewFarm(playerCount: 2);
        var forest = w.Locations.Single(x => x.Id == "Forest");
        foreach (var seed in Woodlot.Seeds.Keys)
            Check(forest.ForageSites.Any(x => x.Reward.DefinitionId == seed) &&
                LobbyProtocol.Mapped(new(seed, 1)), "missing forest seeds or wire mapping " + seed);
        Check(LobbyProtocol.Mapped(new("tapper", 1)), "tapper mapping");
        var first = RetailTests.Bag(w);
        w = w with { Entities = w.Entities! with { Inventories = w.Entities.Inventories.Replace(first,
            first with { Slots = first.Slots.SetItem(9, new("wild-311", 1)).SetItem(10, new("tapper", 1)) }) } };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), w);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        Check((await RetailTests.Order(lan, 1, "!plant pine 59 18")).Contains("Planted"), "plant pine");
        await lan.Expect(2, 6, LobbyProtocol.HostId, true);
        Check((await RetailTests.Order(lan, 1, "!tap 59 18")).Contains("mature"), "tapped young pine");
        Check((await RetailTests.Order(lan, 1, "!plant pine 59 18")).Contains("seed"), "seed spent twice");
        var grown = (await engine.InspectAsync()).World;
        Check(RetailTests.Bag(grown).Slots[10] == new ItemStack("tapper", 1) &&
            grown.Entities!.Trees.Single() is { SeedId: "wild-311", Tap: null }, "immature tree debit");
        InitialWorld.Validate(grown);
        Console.WriteLine("PASS three wild seed sources, shared farm planting and early attachment rejection");
    }

    public static async Task Run()
    {
        await WildTrees();
        Check(OrchardDelta.Read(Shake("cc-613", false), 1) != null &&
            OrchardDelta.Read(Shake("cc-613", true), 1) == null &&
            OrchardDelta.Read(Shake("wood", false), 1) == null, "malformed shake suffix");
        await using (var store = await LobbySnapshot.OpenAsync(new Store(), RetailTests.Farm(10000)))
        await using (var clients = new LanFixture(store))
        {
            await clients.Join(1);
            await clients.Join(2);
            await RetailTests.Enter(clients, 1, "SeedShop", 4, 19);
            await RetailTests.Enter(clients, 2, "SeedShop", 5, 19);
            await RetailTests.Order(clients, 1, "!buy 633 1 apple");
            await RetailTests.Order(clients, 1, "!buy 633 1 apple");
            await RetailTests.Order(clients, 2, "!buy 632 1 pomegranate");
            var paid = (await store.InspectAsync()).World;
            Check(paid.Wallet.Balance(1) == 0 && paid.Shop.Purchases.Length == 2 &&
                paid.ItemFlows!.Select(f => f.Item.DefinitionId).SequenceEqual(["sapling-633", "sapling-632"]),
                "shared sapling charge or repeated purchase");
            InitialWorld.Validate(paid);
            Console.WriteLine("PASS orchard counter shared funds, retry and fruit identities");
        }
        var world = LobbySnapshot.NewFarm(playerCount: 2);
        Check(LobbyProtocol.Mapped(new("sapling-633", 1)) && LobbyProtocol.Mapped(new("cc-834", 1)),
            "client cannot hold or trade the sapling or fruit");
        world = world with { Entities = world.Entities! with
        {
            Inventories = world.Entities.Inventories.Select(b => b.Id.StartsWith("player:")
                ? b with { Slots = b.Slots.SetItem(9, new("sapling-633", 1)) } : b).ToImmutableArray()
        }};
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, Request(1, 0));
        lan.Send(1, Request(1, fruit: 3));
        lan.Send(1, Request(1, seed: "632"));
        lan.Send(1, Request(1));
        lan.Send(1, Request(1));
        lan.Send(2, Request(2));
        await Until(async () => (await engine.InspectAsync()).World.Entities!.Trees.Length == 1);
        var state = (await engine.InspectAsync()).World;
        Check(state.Entities!.Trees.Single() is { Stage: 0, Fruit: 0, SeedId: "sapling-633" } &&
            state.ItemFlows!.Count == 1 && state.ItemFlows[0].Item == new ItemStack("sapling-633", 1),
            "competing placement spent a second seed or trusted prediction");
        InitialWorld.Validate(state);
        Console.WriteLine("PASS fruit tree planting, client age rejection, duplicate UDP and one sapling debit");
    }
}
