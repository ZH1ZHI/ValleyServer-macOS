using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class RetailTests
{
    internal static WorldSnapshot Farm(long funds, WalletMode mode = WalletMode.Shared, int hour = 1200)
    {
        var world = LobbySnapshot.NewFarm(mode);
        var cash = world.Wallet.Gold;
        if (funds > 0)
            foreach (long id in world.Players.Select(p => world.Wallet.GoldOwner(p.Id)).Distinct())
                cash = cash.Add(id, funds);
        return world with
        {
            Revision = world.Revision + 1,
            Calendar = world.Calendar with { TimeOfDay = hour },
            Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = cash }
        };
    }

    internal static InventoryState Bag(WorldSnapshot world, long id = 1) =>
        world.Entities!.Inventories.Single(b => b.Id == InventoryModel.BackpackId(id));

    internal static WorldSnapshot WithBag(WorldSnapshot world, InventoryState bag)
    {
        var entities = world.Entities!;
        return world with { Entities = entities with { Inventories = entities.Inventories.Replace(Bag(world), bag) } };
    }

    internal static byte[] Chat(long id, string text) =>
        LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write(text); }, id);

    internal static async Task<string> Reply(LanFixture lan, long id)
    {
        var frame = await lan.Expect(id, 10, LobbyProtocol.HostId, true);
        var notice = NetReader.Frame(frame, 10, LobbyProtocol.HostId, out _);
        Check(notice.Int64() == id && notice.Int16() == 0, "retail notice was not private");
        string message = notice.String(512);
        Check(notice.End, "trailing notice");
        return message;
    }

    internal static async Task<string> Order(LanFixture lan, long id, string text)
    {
        lan.Send(id, Chat(id, text));
        return await Reply(lan, id);
    }

    internal static async Task Enter(LanFixture lan, long id, string shop, int x, int y)
    {
        lan.Send(id, WorldProtocolTests.Warp(id, shop, x, y, 36));
        await lan.Expect(id, 3, null, true);
        await Until(async () => (await lan.Engine.InspectAsync()).OnlinePlayers.Any(p => p.PlayerId == id && p.LocationId == shop));
    }

    private static async Task RejectOrders()
    {
        async Task Reject(WorldSnapshot initial, string shop, int x, int y, string text, ErrorCode expected)
        {
            await using var engine = await LobbySnapshot.OpenAsync(new Store(), initial);
            await using var lan = new LanFixture(engine);
            await lan.Join(1);
            await Enter(lan, 1, shop, x, y);
            string reply = await Order(lan, 1, text);
            var after = (await engine.InspectAsync()).World;
            Check(reply.Contains(expected.ToString(), StringComparison.Ordinal) && after.Wallet == initial.Wallet &&
                after.Shop == initial.Shop && Bag(after) == Bag(initial) && after.ItemFlows == initial.ItemFlows,
                $"unexpected {shop} response to {text}, {reply}, expected {expected} with no mutation");
        }
        var start = Farm(1000);
        var bag = Bag(start);
        var full = WithBag(start, bag with { Slots = bag.Slots.SetItem(5, new("turnip-seed", 98))
            .SetItem(9, new("stone", 99)) });
        await Reject(full, "SeedShop", 4, 19, "!buy 472 2", ErrorCode.InventoryFull);
        await Reject(start, "SeedShop", 4, 19, "!sell 472 11", ErrorCode.InsufficientItems);
        await Reject(start, "SeedShop", 4, 19, "!buy 472 13", ErrorCode.PurchaseLimit);
        await Reject(start, "SeedShop", 4, 19, "!buy 472 21", ErrorCode.OutOfStock);
        await Reject(start, "SeedShop", 4, 19, "!buy 368 1", ErrorCode.InvalidPayload);
        await Reject(start, "SeedShop", 4, 19, "!buy 369 1", ErrorCode.InvalidPayload);
        await Reject(start, "SeedShop", 4, 19, "!buy 370 1", ErrorCode.InvalidPayload);
        await Reject(start, "SeedShop", 4, 19, "!buy 479 1", ErrorCode.InvalidPayload);
        await Reject(start, "SeedShop", 4, 19, "!buy 190 1", ErrorCode.InvalidPayload);
        await Reject(full, "SeedShop", 4, 19, "!buy 474 1", ErrorCode.InventoryFull);
        await Reject(start, "SeedShop", 4, 19, "!sell 378 1", ErrorCode.InvalidPayload);
        await Reject(start, "Blacksmith", 8, 15, "!buy 378 1", ErrorCode.OutOfReach);
        await Reject(Farm(1000, hour: 1600), "Blacksmith", 3, 15, "!buy 378 1", ErrorCode.InvalidPhase);
        await Reject(Farm(1000, hour: 850), "FishShop", 5, 6, "!buy 685 1", ErrorCode.InvalidPhase);
        await Reject(Farm(39), "SeedShop", 4, 19, "!buy 472 2", ErrorCode.InsufficientFunds);
        Console.WriteLine("PASS UDP atomic trade refusal for full bag, partial space, funds, stock, level, date, range and time");
    }

    internal static byte[] Counts(uint tick, uint ack, params (int Index, int Quantity)[] slots) =>
        LobbyProtocol.Frame(0, w =>
        {
            w.Write(1L);
            w.Root(new(tick, ack), f =>
            {
                f.Fields(NetSchema.Farmer, 39);
                f.Write(false);
                f.Block(b =>
                {
                    b.Fields(1, 0);
                    b.Write(12);
                    b.Write(false);
                    b.Block(i =>
                    {
                        i.Fields(20, slots.Select(slot => slot.Index).ToArray());
                        foreach (var slot in slots)
                        {
                            i.Write(false);
                            i.Block(stack =>
                            {
                                stack.Fields(42, 6);
                                stack.Write(slot.Quantity);
                            });
                        }
                    });
                });
            });
        }, 1);

    internal static byte[] Credit(int amount, uint sequence) => LobbyProtocol.Frame(13, w =>
        w.Root(new(0, sequence), f => { f.Fields(NetSchema.Team, 0); f.Write(amount); }), 1);

    private static async Task PurchasePairing()
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), Farm(500));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await Enter(lan, 1, "SeedShop", 4, 19);

        async Task<uint> Corrected(int quantity, long gold)
        {
            var frame = await lan.Expect(1, 0, LobbyProtocol.HostId, true);
            var reader = NetReader.Frame(frame, 0, LobbyProtocol.HostId, out _);
            Check(reader.Int64() == 1, "wrong retail buyer");
            reader.Root(NetSchema.Farmer, out var version);
            var world = (await engine.InspectAsync()).World;
            Check(world.Wallet.Balance(1) == gold && Bag(world).Slots[5]?.Quantity == quantity &&
                world.Shop.Purchases.Sum(p => p.Quantity) == quantity - 10,
                "unpaired or mismatched prediction changed the wallet, bag or stock");
            return version.Client;
        }

        lan.Send(1, Counts(11, 1, (5, 11))); // Inventory increases alone are not purchases.
        var ack = await Corrected(10, 500);
        lan.Send(1, Credit(-19, 1));
        lan.Send(1, Counts(12, ack, (5, 11)));
        ack = await Corrected(10, 500);
        lan.Send(1, Counts(13, ack, (5, 11)));
        lan.Send(1, Credit(-20, 2));
        ack = await Corrected(11, 480);

        // Two clicks before the player places the stack on the toolbar.
        lan.Send(1, Credit(-20, 3));
        lan.Send(1, Credit(-20, 4));
        await Task.Delay(720);
        lan.Send(1, Counts(14, ack, (5, 13)));
        ack = await Corrected(13, 440);

        // A new interaction invalidates the held prediction even if the recipient is offline.
        lan.Send(1, Credit(-20, 5));
        var gift = LobbyProtocol.GiftOffer(new(0, 6), 1, 2, new("turnip-seed", 1));
        BitConverter.GetBytes(1L).CopyTo(gift, 1);
        lan.Send(1, gift);
        lan.Send(1, Counts(15, ack, (5, 14)));
        ack = await Corrected(13, 440);
        lan.Send(1, SaleCredit(10, 7, 11));
        lan.Send(1, Counts(16, ack, (5, 12)));
        await Corrected(13, 440);
        Console.WriteLine("PASS purchases require a matching debit, either packet order and delayed cursor placement");
    }

    private static byte[] SaleCredit(int amount, uint sequence, int earnings) => LobbyProtocol.Frame(13, w =>
        w.Root(new(0, sequence), f =>
        {
            f.Fields(NetSchema.Team, 0, 1);
            f.Write(amount);
            f.Write(earnings);
        }), 1);

    private static async Task Menu()
    {
        await PurchasePairing();
        var start = Farm(500);
        var bag = Bag(start);
        start = WithBag(start, bag with { Slots = bag.Slots.SetItem(5, new("turnip-seed", 98))
            .SetItem(9, new("turnip-seed", 1)) });
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), start);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await Enter(lan, 1, "SeedShop", 4, 19);
        lan.Send(1, Credit(-80, 1));
        lan.Send(1, Counts(11, 1, (5, 99), (9, 4)));
        var purchased = await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        static uint Ack(byte[] frame)
        {
            var reader = NetReader.Frame(frame, 0, LobbyProtocol.HostId, out _);
            Check(reader.Int64() == 1, "private retail bag");
            reader.Root(NetSchema.Farmer, out var version);
            return version.Client;
        }
        var first = (await engine.InspectAsync()).World;
        Check(first.Wallet.Balance(1) == 420 && first.Shop.Purchases is [{ Quantity: 4 }],
            "menu purchase split between two stacks");
        lan.Send(1, SaleCredit(20, 2, 20));
        lan.Send(1, Counts(12, Ack(purchased), (5, 98), (9, 3)));
        var sold = await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        Check((await engine.InspectAsync()).World.Wallet.Balance(1) == 440, "wallet-first menu sale");
        lan.Send(1, Counts(13, Ack(sold), (9, 2)));
        lan.Send(1, Credit(10, 3));
        var second = await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        var paid = (await engine.InspectAsync()).World;
        Check(paid.Wallet.Balance(1) == 450 && Bag(paid).Slots[9]?.Quantity == 2 && paid.ItemFlows!.Count == 5,
            "bag-first menu sale");
        lan.Send(1, Counts(14, Ack(second), (5, 97)));
        lan.Send(1, Credit(100000, 4));
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        var rejected = (await engine.InspectAsync()).World;
        Check(rejected.Wallet == paid.Wallet && Bag(rejected) == Bag(paid), "wrong menu sale credit");
        InitialWorld.Validate(rejected);
        Console.WriteLine("PASS UDP multi-slot inventory deltas, both sale packet orders, rejection of incorrect proceeds");
    }

    private static async Task SpringSeeds()
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), Farm(130));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "SeedShop", 4, 19);
        await Enter(lan, 2, "SeedShop", 5, 19);
        await Order(lan, 1, "!buy 474 1 cauliflower");
        Check((await Order(lan, 1, "!buy 474 1 cauliflower")).Contains("Already processed"), "replay");
        await Order(lan, 2, "!buy 475 1 potato");
        var saved = (await engine.InspectAsync()).World;
        Check(saved.Wallet.Balance(1) == 0 && saved.Shop.Purchases.Length == 2 &&
            saved.ItemFlows!.Select(f => f.Retail?.UnitPrice).SequenceEqual(new int?[] { 80, 50 }) &&
            Bag(saved).Slots[9] == new ItemStack("seed-474", 1) &&
            Bag(saved, 2).Slots[9] == new ItemStack("seed-475", 1), "spring seed receipts or buyers");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS two spring seed purchases, repeated order and authoritative shared balance");
    }

    private static async Task SecondYearSupplies()
    {
        var farm = Farm(1000);
        var date = new Calendar(2, 0, 1, 1000);
        var start = farm with
        {
            Revision = 200, Calendar = date, Shop = ShopState.Fresh(date.DayId),
            Entities = farm.Entities! with { Resources = LobbySnapshot.InitialForage(farm.Locations, date, 200) },
            Conditions = DailyConditions.Create(farm.WorldId, date.DayId)
        };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), start);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "SeedShop", 4, 19);
        await Enter(lan, 2, "SeedShop", 5, 19);
        await Order(lan, 1, "!buy 369 5 grade");
        var paid = (await engine.InspectAsync()).World;
        Check(Bag(paid).Slots[9] == new ItemStack("quality-fertilizer", 5) && paid.Wallet.Balance(2) == 250 &&
            paid.ItemFlows!.Single().Retail is { UnitPrice: 150, Quantity: 5 }, "quality fertilizer payment");

        async Task Counter(string id, int quantity, int slot)
        {
            var view = await engine.InspectAsync();
            var current = view.World;
            var actor = view.OnlinePlayers.Single(p => p.PlayerId == 2);
            var order = new BuyItem(actor.SessionId, id, quantity, slot, Bag(current, 2).Version, actor.MovementEpoch,
                date.DayId, current.Shop.Version, current.Wallet.Version);
            Check((await engine.ExecuteAsync(order)).Kind == ResultKind.Applied, "physical store order " + id);
        }
        // The sample town offers retaining soil for vouchers. The physical
        // store uses its own gold price for the very same stack.
        await Counter("retaining-soil", 1, 8);
        await Counter("seed-475", 3, 9);
        var saved = (await engine.InspectAsync()).World;
        Check(saved.Wallet.Balance(1) == 0 && saved.Shop.Purchases.Length == 3 &&
            Bag(saved, 2).Slots[8] == new ItemStack("retaining-soil", 4) &&
            Bag(saved, 2).Slots[9] == new ItemStack("seed-475", 3), "counter currency or quantity");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS year-two quality fertilizer, retaining soil and seed orders use the physical gold price");
    }

    public static async Task Run()
    {
        await RetailRecoveryTests.Run();
        await Menu();
        await RejectOrders();
        await SpringSeeds();
        await SecondYearSupplies();
        var start = Farm(2000);
        start = start with { Calendar = new(1, 0, 15, 1200), Shop = ShopState.Fresh(15),
            Conditions = DailyConditions.Create(start.WorldId, 15) };
        var bag = Bag(start);
        start = WithBag(start, bag with { Slots = bag.Slots.SetItem(5, new("turnip-seed", 98)).SetItem(11, null) });
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), start);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await Enter(lan, 1, "SeedShop", 4, 19);
        await Order(lan, 1, "!buy 472 4");
        var bought = (await engine.InspectAsync()).World;
        Check(bought.Wallet.Balance(1) == 1920 && Bag(bought).Slots[5]?.Quantity == 99 &&
            Bag(bought).Slots[9] == new ItemStack("turnip-seed", 3) && bought.Shop.Purchases is [{ Quantity: 4 }] &&
            bought.ItemFlows!.Count == 2, "bulk purchase must span stacks and debit once");
        InitialWorld.Validate(bought);
        var duplicate = bought.Shop.Purchases[0] with { GrantId = bought.ItemFlows![1].OperationId };
        try
        {
            InitialWorld.Validate(bought with { Shop = bought.Shop with {
                Version = bought.Shop.Version + 1, Purchases = bought.Shop.Purchases.Add(duplicate) } });
            throw new InvalidOperationException("one multi-slot receipt was charged against stock twice");
        }
        catch (InvalidDataException) { }
        await Order(lan, 1, "!sell 472 100");
        var sold = (await engine.InspectAsync()).World;
        Check(sold.Wallet.Balance(1) == 2920 && Bag(sold).Slots[5] == null && Bag(sold).Slots[9]?.Quantity == 2
            && sold.Shop.Purchases.Length == 1 && sold.ItemFlows!.Count == 4, "multi-slot sale");
        InitialWorld.Validate(sold);
        foreach (var altered in new[] {
            sold.ItemFlows![2].Retail! with { WalletVersion = 1 },
            sold.ItemFlows[2].Retail! with { UnitPrice = 100 },
            sold.ItemFlows[2].Retail! with { Quantity = 99 } })
        {
            var broken = sold.ItemFlows.SetItem(2, sold.ItemFlows[2] with { Retail = altered })
                .SetItem(3, sold.ItemFlows[3] with { Retail = altered });
            try
            {
                InitialWorld.Validate(sold with { ItemFlows = broken });
                throw new InvalidOperationException("altered sale receipt was accepted");
            }
            catch (InvalidDataException) { }
        }
        await Order(lan, 1, "!buy 368 1");
        await Order(lan, 1, "!buy 378 2");
        await Enter(lan, 1, "Blacksmith", 3, 15);
        await Order(lan, 1, "!buy 378 2");
        await Order(lan, 1, "!sell 378 1");
        await Enter(lan, 1, "FishShop", 5, 6);
        Check((await Order(lan, 1, "!buy 685 3")).Contains("SkillLevelTooLow"), "bait before fishing level 2");
        await engine.GrantSkillExperienceAsync(new(1, SkillKind.Fishing, 380, 0, "test"));
        await Order(lan, 1, "!buy 685 3");
        await Order(lan, 1, "!sell 685 1");
        var trades = (await engine.InspectAsync()).World;
        int Count(string id) => Bag(trades).Slots.Where(x => x?.DefinitionId == id).Sum(x => x!.Quantity);
        Check(trades.Wallet.Balance(1) == 2661 && Count("fertilizer") == 6 && Count("ore") == 1 &&
            Count("bait") == 2 && trades.Shop.Purchases.Length == 4, "counter prices, assortment or seller credit");
        InitialWorld.Validate(trades);
        Console.WriteLine("PASS UDP three vendor catalogs, bulk buys, multi-slot sales, counter prices and ledger");
    }
}
