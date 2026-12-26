using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;
using static RetailTests;

internal static class CartTests
{
    private static Guid World(long game)
    {
        byte[] bytes = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, game);
        return new(bytes);
    }

    public static Dictionary<string, int> CheckAssortments()
    {
        // Digest of the installed 1.6.15.24356 ShopBuilder, filtered to
        // supported ingredients. The headless game test checks the same dates.
        const string expected = "F87BB6CA4E32C3CAB72F5C723A28B02AB739095A37144EEB452F471CFB475743";
        var trace = new StringBuilder();
        int visits = 0, deals = 0;
        var covered = new HashSet<string>();
        foreach (long game in new long[] { 1, 123456789, 3093651782668433501, long.MaxValue,
                     5736296036823493, 922337203685488538, 43965006731342, 97162964382 })
        {
            for (int day = 1; day <= 448; day++)
            {
                var offers = TravelingCart.Offers(World(game), day);
                if (day % 7 is not (0 or 5))
                {
                    Check(offers.IsEmpty, "cart on non-market day");
                    continue;
                }
                string entries = string.Join(",", offers.Select(o =>
                    FormattableString.Invariant($"{o.Shelf}:{o.ItemId[3..]}:{o.UnitPrice}:{o.Stock}")));
                trace.Append(FormattableString.Invariant($"VISIT {game} {day} {entries}\n"));
                visits++;
                deals += offers.Length;
                foreach (var offer in offers) covered.Add(offer.ItemId);
            }
        }
        Check(visits == 1024 && deals == 2246 && covered.SetEquals(TravelingCart.ByItem.Keys) &&
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trace.ToString()))) == expected,
            "cart shelves, price or quantity differ from the stock client");
        // Separate cumulative audit on one calendar. Never add quantities
        // obtained in different worlds when testing a multi-unit repair.
        return Enumerable.Range(1, 112 * 32).SelectMany(day => TravelingCart.Offers(World(123456789), day))
            .GroupBy(o => o.ItemId).ToDictionary(g => g.Key, g => g.Sum(o => o.Stock));
    }

    internal static WorldSnapshot Market(int day, int hour)
    {
        var start = Farm(5000);
        var date = new Calendar(1, 0, day, hour);
        var world = World(123456789);
        return start with
        {
            WorldId = world, Revision = 200, Calendar = date, Shop = ShopState.Fresh(day),
            Entities = start.Entities! with { Resources = LobbySnapshot.InitialForage(start.Locations, date, 200) },
            Conditions = DailyConditions.Create(world, day)
        };
    }

    private static async Task<Guid> EnterShop(ServerEngine engine, int player, string scene, Position at)
    {
        var session = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(session));
        Check((await engine.ExecuteAsync(new JoinPlayer(session, player))).Kind == ResultKind.Applied &&
            (await engine.ExecuteAsync(new ChangePlayerLocation(session, scene, at, 2, 0))).Kind == ResultKind.Applied,
            "reach shop " + scene);
        return session;
    }

    private static RetailOrder Order(WorldSnapshot world, Guid session, string product, int count,
        int player, CartSelection? cart) => new(session, product, false, count, ItemQuality.Normal,
            [new(9, count)], Bag(world, player).Version, 1) { Cart = cart };

    // The stock client sends the new shelf and the dirty value of that
    // same shelf in one team update when a cursor holds several units.
    private static void FirstPurchase(BinaryWriter w, int left, int updates = 1, int shelf = 6,
        uint tick = 1, int? repeated = null, bool trailing = false)
    {
        w.Fields(1, 0);
        w.Write7BitEncodedInt(1);
        w.Write(false);
        w.Write(ShopStockDelta.CartKey(6));
        new NetVersion(0, 1).Write(w);
        w.Write(left);
        w.Write7BitEncodedInt(updates);
        for (int i = 0; i < updates; i++)
        {
            w.Write(ShopStockDelta.CartKey(shelf));
            new NetVersion(0, tick).Write(w);
            w.Block(value =>
            {
                value.Write(repeated ?? left);
                if (trailing) value.Write(false);
            });
        }
    }

    private static void CheckStockEdits()
    {
        static byte[] Edit(int left = 1, int updates = 1, int shelf = 6, uint tick = 1,
            int? repeated = null, bool trailing = false)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            FirstPurchase(writer, left, updates, shelf, tick, repeated, trailing);
            return stream.ToArray();
        }

        static ShopStockDelta? Read(ReadOnlySpan<byte> data)
        {
            var reader = new NetReader(data);
            var result = ShopStockDelta.Read(ref reader, new(0, 2), "Forest", 1);
            return reader.End ? result : null;
        }

        for (int left = 0; left <= 4; left++)
        {
            var expected = new ShopStockDelta(ShopStockDelta.CartKey(6), NetEdit.Add, new(0, 1), new(6, left));
            Check(Read(Edit(left)) == expected && Read(Edit(left, 0)) == expected, "one shelf edit");
        }
        foreach (var bad in new[] { Edit(shelf: 7), Edit(tick: 2), Edit(repeated: 0), Edit(updates: 2),
                     Edit(trailing: true), Edit(-1), Edit(5) })
            Check(Read(bad) == null, "ambiguous shelf or counter");
        byte[] bytes = Edit();
        for (int i = 0; i < bytes.Length; i++)
            Check(Read(bytes.AsSpan(0, i)) == null, "short cart prediction");
        Console.WriteLine("PASS multi-click cart stock accepts only a matching shelf, creation and remaining count");
    }

    private static async Task MultiClickCart()
    {
        var start = Market(7, 1000);
        var pack = Bag(start);
        start = WithBag(start, pack with { Slots = pack.Slots.SetItem(9, new("cc-421", 1)) });
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), start);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "Forest", 27, 12);
        var money = LobbyProtocol.Frame(13, w => w.Root(new(0, 1), fields =>
        {
            fields.Fields(NetSchema.Team, 0, 35);
            fields.Write(-1280);
            FirstPurchase(fields, 1);
        }), 1);
        lan.Send(1, money);
        await lan.Expect(1, 13, LobbyProtocol.HostId, true);
        var pending = (await engine.InspectAsync()).World;
        Check(pending.Wallet == start.Wallet && pending.ItemFlows!.Count == 0, "charged the cursor");
        var stack = Counts(11, 1, (9, 5));
        lan.Send(1, stack);
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        await lan.Expect(2, 13, LobbyProtocol.HostId, true);
        lan.Send(1, money);
        lan.Send(1, stack);
        // A rejected zero-quantity order on the same ordered connection
        // confirms both replayed messages have reached the host.
        await RetailTests.Order(lan, 1, "!buy 421 0");
        var after = (await engine.InspectAsync()).World;
        Check(after.Wallet.Balance(1) == 3720 && Bag(after).Slots[9] == new ItemStack("cc-421", 5) &&
            Bag(after, 2).Slots[9] == null && after.ItemFlows!.Single().Retail is
                { PlayerId: 1, Shop: "Forest", Quantity: 4, UnitPrice: 320 } &&
            TravelingCart.Sold(after.WorldId, after.Shop) is [{ Shelf: 6, Remaining: 1 }],
            "cart purchase did not settle exactly once");
        InitialWorld.Validate(after);
        Console.WriteLine("PASS one four-unit Traveler cursor, two peers and duplicate packets settle once");
    }

    public static async Task Run()
    {
        CheckStockEdits();
        await MultiClickCart();
        // Two different farmhands submit the same one-unit shelf at once.
        var market = Market(5, 600);
        await using (var server = await LobbySnapshot.OpenAsync(new Store(), market))
        {
            var a = await EnterShop(server, 1, "Forest", new(27, 12));
            var b = await EnterShop(server, 2, "Forest", new(26, 12));
            var request = Order(market, a, "cc-174", 1, 1, new(9, 0));
            foreach (var wrong in new[]
            {
                request with { Cart = new(1, 0) }, request with { Cart = new(9, 4) },
                request with { ItemId = "cc-182" }, request with { Quality = ItemQuality.Gold },
                request with { ItemId = "cc-337" }, request with { Selling = true }
            })
                Check((await server.ExecuteAsync(wrong)).Kind == ResultKind.Rejected, "accepted invalid shelf");
            var results = await Task.WhenAll(server.ExecuteAsync(request),
                server.ExecuteAsync(Order(market, b, "cc-174", 1, 2, new(9, 0))));
            var world = (await server.InspectAsync()).World;
            Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 &&
                results.Count(r => r.Error == ErrorCode.OutOfStock) == 1 && world.Wallet.Balance(1) == 4525 &&
                world.ItemFlows!.Single().Retail is { Shop: "Forest", UnitPrice: 475, Quantity: 1 } &&
                new[] { Bag(world, 1), Bag(world, 2) }.Count(p => p.Slots[9] == new ItemStack("cc-174", 1)) == 1,
                "last shelf did not go to just one buyer");
            foreach (var (session, id) in new[] { (a, 1), (b, 2) })
                Check((await server.GetPrivatePlayerStateAsync(session, id))!.Cart is [{ Shelf: 9, Remaining: 0 }],
                    "buyer and peer remaining stock");
            InitialWorld.Validate(world);
            Console.WriteLine("PASS simultaneous last cart item, wrong shelf, amount, day stock and shared balance");
        }
        var bulk = Market(7, 1950);
        await using (var server = await LobbySnapshot.OpenAsync(new Store(), bulk))
        {
            var a = await EnterShop(server, 1, "Forest", new(27, 12));
            var b = await EnterShop(server, 2, "Forest", new(26, 12));
            var second = Order(bulk, b, "cc-421", 3, 2, new(6, 0));
            Check((await server.ExecuteAsync(Order(bulk, a, "cc-421", 2, 1, new(6, 3)))).Kind == ResultKind.Applied &&
                (await server.ExecuteAsync(second with { Cart = new(6, 2) })).Error == ErrorCode.StaleInventory &&
                (await server.ExecuteAsync(second)).Kind == ResultKind.Applied, "partial shelf");
            var saved = (await server.InspectAsync()).World;
            InitialWorld.Validate(saved);
            Check(saved.Wallet.Balance(1) == 3400 && saved.Shop.Purchases.Length == 2 &&
                saved.Shop.Purchases.Sum(p => p.Quantity) == 5 &&
                TravelingCart.Sold(saved.WorldId, saved.Shop) is [{ Shelf: 6, Remaining: 0 }], "shelf ledger");
            Console.WriteLine("PASS two buyers share five units with stale quantity rejection and durable prices");
        }
        foreach (var (day, time, map, product, x, y, ok) in new[]
        {
            (5, 900, "Forest", "cc-174", 23, 11, false),
            (5, 2000, "Forest", "cc-174", 27, 12, false), (5, 900, "Forest", "cc-174", 69, 2, false),
            (6, 1200, "Forest", "cc-174", 27, 12, false), (3, 900, "AnimalShop", "cc-178", 12, 16, true),
            (2, 900, "AnimalShop", "cc-178", 12, 16, false), (3, 1600, "AnimalShop", "cc-178", 12, 16, false)
        })
        {
            var shop = Market(day, time);
            await using var server = await LobbySnapshot.OpenAsync(new Store(), shop);
            var user = await EnterShop(server, 1, map, new(x, y));
            var result = await server.ExecuteAsync(Order(shop, user, product, map == "Forest" ? 1 : 10, 1, null));
            var world = (await server.InspectAsync()).World;
            Check((result.Kind == ResultKind.Applied) == ok && world.Wallet.Balance(1) == (ok ? 4500 : 5000) &&
                (ok ? Bag(world).Slots[9] == new ItemStack("cc-178", 10) : world.Shop.Purchases.IsEmpty), "counter or hours");
            InitialWorld.Validate(world);
        }
        Console.WriteLine("PASS cart dates, distance, closing time and hay counter schedule");

        await using var ranch = await LobbySnapshot.OpenAsync(new Store(), Market(3, 900));
        var atDesk = await EnterShop(ranch, 1, "AnimalShop", new(13, 14));
        var byDoor = await EnterShop(ranch, 2, "AnimalShop", new(13, 17));
        foreach (var (visitor, id, near, far) in new[] { (atDesk, 1, "Marnie", "Shane"), (byDoor, 2, "Shane", "Marnie") })
        {
            Check((await ranch.ExecuteAsync(new InteractWithResident(visitor, far, 1, 3))).Error == ErrorCode.OutOfReach &&
                (await ranch.ExecuteAsync(new InteractWithResident(visitor, near, 1, 3))).Kind == ResultKind.Applied &&
                (await ranch.GetPrivatePlayerStateAsync(visitor, id))!.Friendships is [{ Name: var talked, Points: 2 }] &&
                talked == near, "ranch interaction addressed the wrong villager");
        }
        InitialWorld.Validate((await ranch.InspectAsync()).World);
        Console.WriteLine("PASS distinct ranch friendships and reach for two players in the same room");
    }
}
