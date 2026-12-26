using ValleyServer.Lan;
using ValleyServer.Standalone;
using static RetailTests;
using static TestClients;

internal static class RanchStockTests
{
    private static void WriteStock(BinaryWriter w, string key, NetVersion creation, int left = 0)
    {
        w.Fields(1, 0);
        w.Edit(NetEdit.Add, creation, k => k.Write(key), value => value.Write(left));
    }

    private static void Shape()
    {
        static byte[] Stock(string key, NetVersion version, int left = 0)
        {
            using var mem = new MemoryStream();
            using var w = new BinaryWriter(mem);
            WriteStock(w, key, version, left);
            return mem.ToArray();
        }
        static ShopStockDelta? Read(ReadOnlySpan<byte> data, string location = "AnimalShop")
        {
            var r = new NetReader(data);
            var change = ShopStockDelta.Read(ref r, new(2, 3), location, 2);
            return r.End ? change : null;
        }
        const string pail = "AnimalShop/2/(T)MilkPail";
        var creation = new NetVersion(1, 3);
        var bytes = Stock(pail, creation);
        Check(Read(bytes) == new ShopStockDelta(pail, NetEdit.Add, creation, Tool: "milk-pail") &&
            Read(Stock("AnimalShop/2/(T)Shears", creation)) is { Tool: "shears" }, "tool stock keys");
        for (int i = 0; i < bytes.Length; i++)
            Check(Read(bytes.AsSpan(0, i)) == null, "truncated tool stock");
        Check(Read(bytes, "Forest") == null && Read(Stock("AnimalShop/1/(T)MilkPail", creation)) == null &&
            Read(Stock("AnimalShop/Global/(T)MilkPail", creation)) == null &&
            Read(Stock("AnimalShop/2/(O)178", creation)) == null &&
            Read(Stock(pail, default)) == null && Read(Stock(pail, new(3, 3))) == null &&
            Read(Stock(pail, new(2, 4))) == null && Read(Stock(pail, creation, 1)) == null &&
            Read(Stock(pail, creation, -1)) == null, "untrusted limit, key or version");
        Console.WriteLine("PASS per-player ranch limits check buyer, merchant, product and stock version");
    }

    private static async Task Purchase(bool bagFirst, string product, int price = 1000)
    {
        var initial = HerdTests.Setup(new(Guid.NewGuid(), BuildingKind.Coop, new(60, 40), 1, 1, null));
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), initial);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "AnimalShop", 12, 16);
        var payment = LobbyProtocol.Frame(13, w => w.Root(new(0, 1), fields =>
        {
            fields.Fields(NetSchema.Team, 0, 35);
            fields.Write(-price);
            WriteStock(fields, "AnimalShop/1/(T)MilkPail", new(0, 1));
        }), 1);
        var inventory = BackpackProtocolTests.Layout(1, new(11, 1), new()
        {
            [9] = new(product, 1, Instance: new(Guid.NewGuid()))
        });
        if (bagFirst) lan.Send(1, inventory);
        lan.Send(1, payment);
        if (!bagFirst)
        {
            await lan.Expect(1, 13, LobbyProtocol.HostId, true);
            var cursor = (await engine.InspectAsync()).World;
            Check(cursor.Wallet == initial.Wallet && cursor.Shop == initial.Shop &&
                Bag(cursor) == Bag(initial), "stock prediction alone charged buyer");
            lan.Send(1, inventory);
        }
        lan.Send(1, payment);
        lan.Send(1, inventory);
        await Order(lan, 1, "!ranch");
        var world = (await engine.InspectAsync()).World;
        if (product == "milk-pail" && price == 1000)
        {
            Check(world.Wallet.Balance(1) == 14000 &&
                world.Shop.Purchases.Single() is { PlayerId: 1, ItemId: "milk-pail", Quantity: 1 } &&
                world.ItemFlows!.Single().Retail is { UnitPrice: 1000, PlayerId: 1 } &&
                Bag(world).Slots[9] is { DefinitionId: "milk-pail", Instance: not null } &&
                Bag(world, 2) == Bag(initial, 2), "one purchase, one charge and one personal tool");
        }
        else Check(world.Wallet == initial.Wallet && world.ItemFlows == initial.ItemFlows &&
            world.Shop == initial.Shop && Bag(world) == Bag(initial), "mismatched payment or tool committed");
        InitialWorld.Validate(world);
    }

    public static async Task Run()
    {
        Shape();
        foreach (bool first in new[] { true, false })
        {
            await Purchase(first, "milk-pail");
            await Purchase(first, "shears");
            await Purchase(first, "milk-pail", 999);
        }
        Console.WriteLine("PASS ranch purchase both root orders, replay, same-price substitution and wrong debit");
    }
}
