using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ShopProtocolTests
{
    private static WorldSnapshot Start(int hour, long money, WalletMode mode = WalletMode.Shared)
    {
        var world = LobbySnapshot.NewFarm(mode);
        return world with
        {
            Calendar = world.Calendar with { TimeOfDay = hour },
            Revision = world.Revision + 1,
            Wallet = world.Wallet with
            {
                Version = world.Wallet.Version + 1,
                Gold = world.Wallet.Gold.Add(world.Wallet.GoldOwner(1), money)
            }
        };
    }

    private static byte[] Buy(string text, long to = 0) =>
        LobbyProtocol.Frame(10, w => { w.Write(to); w.Write((short)0); w.Write(text); }, 1);

    private static byte[] Money(int amount, uint sequence = 1) =>
        LobbyProtocol.Frame(13, w => w.Root(new(0, sequence), fields =>
        {
            fields.Fields(NetSchema.Team, 0);
            fields.Write(amount);
        }), 1);

    // The 1.6.15 store sets both hasBeenInInventory and stack, together
    // with the farmer's unrelated activity counter, on the first purchase.
    internal static byte[] StoreStack(long playerId = 1) => LobbyProtocol.Frame(0, w =>
    {
        w.Write(playerId);
        w.Root(new(485, 1), f =>
        {
            f.Fields(NetSchema.Farmer, 39, 74);
            f.Write(false);
            f.Block(b =>
            {
                b.Fields(1, 0);
                b.Write(12);
                b.Write(false);
                b.Block(i =>
                {
                    i.Fields(20, 5);
                    i.Write(false);
                    i.Block(stack =>
                    {
                        stack.Fields(42, 4, 6);
                        stack.Write(true);
                        stack.Write(11);
                    });
                });
            });
            f.Write(7760L);
        });
    }, playerId);

    private static void CheckWallet(byte[] frame, int expected)
    {
        var r = NetReader.Frame(frame, 13, LobbyProtocol.HostId, out _);
        var fields = r.Root(NetSchema.Team, out _);
        Check(fields.Has(0) && fields.Only(0) && r.Int32() == expected && r.End, $"expected wallet change {expected}");
    }

    private static async Task Enter(LanFixture lan)
    {
        lan.Send(1, WorldProtocolTests.Warp(1, "SeedShop", 4, 19, 36));
        await lan.Expect(1, 3, null, true);
        await Until(async () => (await lan.Engine.InspectAsync()).OnlinePlayers.Any(p =>
            p.PlayerId == 1 && p.LocationId == "SeedShop"));
    }

    private static ItemStack? Slot(WorldSnapshot world, int index) =>
        world.Entities!.Inventories.Single(b => b.Id == InventoryModel.BackpackId(1)).Slots[index];

    public static async Task Run()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: Start(1000, 100));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, Buy("!buy 472 1"));
        await Enter(lan);
        var before = (await engine.InspectAsync()).World;
        Check(before.Wallet.Balance(1) == 100 && before.Shop.Purchases.IsEmpty, "off-site purchase");

        // One predicted purchase, sent twice at the same root versions.
        var item = StoreStack();
        Check(FarmerDelta.ReadFrame(item, 1, 1)?.Items?.Counts.GetValueOrDefault(5) == 11,
            "lost seed quantity alongside shop inventory hint");
        lan.Send(1, Money(-20));
        lan.Send(1, item);
        lan.Send(1, Money(-20));
        lan.Send(1, item);
        CheckWallet(await lan.Expect(1, 13, -2, true), 20); // undo only the buyer's local prediction
        await lan.Expect(1, 0, -2, true);
        CheckWallet(await lan.Expect(1, 13, -2, true), -20);
        var after = (await engine.InspectAsync()).World;
        Check(Slot(after, 5) == new ItemStack("turnip-seed", 11) &&
            after.Wallet.Balance(1) == 80 && after.Wallet.Balance(2) == 80 &&
            after.Shop.Purchases is [{ ItemId: "turnip-seed", PlayerId: 1, Quantity: 1 }] &&
            after.ItemFlows!.Count == 1, "shared shop debit, item or duplicate grant");
        CheckWallet(await lan.Expect(2, 13, -2, true), -20);
        Console.WriteLine("PASS SeedShop charges one shared purchase once and updates the other player");

        lan.Send(1, Buy("!buy 473 1"));
        await lan.Expect(1, 0, -2, true);
        lan.Send(1, Buy("!buy 473 1"));
        lan.Send(1, Buy("!buy 472 -1"));
        lan.Send(1, Buy("!buy 472 1", 2));
        lan.Send(1, Buy("!buy 999 1"));
        lan.Send(1, Buy("!buy 472 13"));
        lan.Send(1, Buy("!buy 472 1"));
        await lan.Expect(1, 0, -2, true);
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 60, 17, 32));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Any(p => p.PlayerId == 1 && p.LocationId == "Farm"));
        await lan.Drop(1);
        var saved = (await engine.InspectAsync()).World;
        Check(Slot(saved, 5) == new ItemStack("turnip-seed", 12) &&
              Slot(saved, 6) == new ItemStack("bean-seed", 4) && saved.Wallet.Balance(1) == 0 &&
              saved.Shop.Purchases.Length == 3 && saved.ItemFlows!.Count == 3, "invalid or unfunded shop request");
        InitialWorld.Validate(saved);
        await using var restarted = await ServerEngine.CreateAsync(new Store(), initialWorld: saved);
        await using var next = new LanFixture(restarted);
        await next.Join(1);
        var restored = (await restarted.InspectAsync()).World;
        Check(restored.Wallet.Balance(1) == 0 && restored.Shop.Purchases.Length == 3 &&
              Slot(restored, 5) == new ItemStack("turnip-seed", 12) &&
              Slot(restored, 6) == new ItemStack("bean-seed", 4), "purchase lost after restart");
        Console.WriteLine("PASS SeedShop server pricing, funds, inventory and purchase ledger on reconnect");

        foreach (int hour in new[] { 800, 1000, 1700 })
        {
            await using var separate = await ServerEngine.CreateAsync(new Store(), initialWorld: Start(hour, 60, WalletMode.Separate));
            await using var peer = new LanFixture(separate);
            await peer.Join(1);
            await Enter(peer);
            peer.Send(1, Buy("!buy 473 1"));
            peer.Send(1, WorldProtocolTests.Warp(1, "Town", 44, 57, 36));
            await peer.Expect(1, 3, null, true);
            var state = (await separate.InspectAsync()).World;
            bool open = hour == 1000;
            Check(state.Wallet.Balance(1) == (open ? 0 : 60) && state.Wallet.Balance(2) == 0 &&
                Slot(state, 6) == new ItemStack("bean-seed", open ? 4 : 3) &&
                state.Shop.Purchases.Length == (open ? 1 : 0), "hours or separate wallet");
        }
        Console.WriteLine("PASS SeedShop hours and separate wallet isolation");
    }
}
