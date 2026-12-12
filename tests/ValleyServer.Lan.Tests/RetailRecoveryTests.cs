using System.Collections.Immutable;
using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static RetailTests;
using static TestClients;

internal static class RetailRecoveryTests
{
    private static void Send(NetClient client, long id, string text)
    {
        var message = client.CreateMessage();
        message.Write(Chat(id, text));
        client.SendMessage(message, NetDeliveryMethod.ReliableOrdered);
    }

    private static async Task<string> ReadReply(NetClient client, long id)
    {
        for (int i = 0; i < 64; i++)
        {
            var packet = await Receive(client, NetIncomingMessageType.Data);
            var bytes = packet.ReadBytes(packet.LengthBytes);
            client.Recycle(packet);
            if (bytes[0] != 10) continue;
            var reader = NetReader.Frame(bytes, 10, LobbyProtocol.HostId, out _);
            Check(reader.Int64() == id && reader.Int16() == 0, "order acknowledgement leaked to another buyer");
            return reader.String(512);
        }
        throw new InvalidOperationException("retail acknowledgement missing");
    }

    private static void Verify(WorldSnapshot world, WalletMode mode, long winner, int beans)
    {
        int Count(long id, string product) => Bag(world, id).Slots.Where(x => x?.DefinitionId == product).Sum(x => x!.Quantity);
        Check(world.Wallet.Mode == mode && world.Shop.Purchases.Length == (beans == 0 ? 3 : 4) &&
            world.ItemFlows!.Count == 3 + beans && world.Shop.Remaining(ShopOffer.Find("turnip-seed")!) == 0 &&
            world.Shop.Purchases.Sum(p => p.Quantity) == (beans == 0 ? 20 : 21), "stock or receipt count changed");
        var receipts = world.ItemFlows!.Select(f => f.Retail!).ToArray();
        Check(receipts.Count(r => r.RequestId == "reserve") == 2 &&
            receipts.Single(r => r.RequestId == "last").PlayerId == winner &&
            receipts.Count(r => r.RequestId == "lost" && r.PlayerId == winner) == (beans > 0 ? 1 : 0) &&
            receipts.Count(r => r.RequestId == "sale" && r.PlayerId == winner) == (beans == 2 ? 1 : 0),
            "stored request ledger changed");
        int cost = beans switch { 0 => 0, 1 => 60, _ => 30 };
        foreach (long id in new[] { 1L, 2L })
        {
            int bought = (id == 1 ? 10 : 9) + (id == winner ? 1 : 0);
            int debit = mode == WalletMode.Shared ? 400 + cost : 20 * bought + (id == winner ? cost : 0);
            Check(world.Wallet.Balance(id) == 2000 - debit &&
                Count(id, "turnip-seed") == 10 + bought &&
                Count(id, "bean-seed") == 3 + (beans == 1 && id == winner ? 1 : 0), "money and goods diverged");
        }
        InitialWorld.Validate(world);
    }

    private static async Task Race(string path, WalletMode mode)
    {
        var initial = Farm(2000, mode);
        initial = initial with
        {
            Players = initial.Players.Select(p => p with
            {
                ResumeLocationId = "SeedShop", ResumePosition = new(3 + p.Id, 19.25)
            }).ToImmutableArray()
        };
        var store = new FileSnapshotStore(path);
        await store.WriteAsync(Guid.NewGuid(), initial);
        long winner = 0;
        // Run real servers with periodic autosave disabled. Kill only the child
        // created by this test, before it can do a graceful shutdown save.
        for (int pass = 0; pass < 3; pass++)
        {
            using var server = PersistenceTests.Launch(path, 0);
            NetClient? one = null, two = null;
            try
            {
                int port = await PersistenceTests.Ready(server);
                var snapshot = (await store.LoadAsync())!;
                if (pass == 0)
                {
                    one = await PersistenceTests.Join(port, snapshot, 1);
                    two = await PersistenceTests.Join(port, snapshot, 2);
                    async Task<string[]> RaceOrders(string left, string right)
                    {
                        Send(one, 1, left);
                        Send(two, 2, right);
                        return await Task.WhenAll(ReadReply(one, 1), ReadReply(two, 2));
                    }
                    var reserved = await RaceOrders("!buy 472 10 reserve", "!buy 472 9 reserve");
                    Check(reserved.All(r => r.StartsWith("Purchased", StringComparison.Ordinal)),
                        "per-player request namespace " + string.Join(", ", reserved));
                    var last = await RaceOrders("!buy 472 1 last", "!buy 472 1 last");
                    Check(last.Count(r => r.StartsWith("Purchased", StringComparison.Ordinal)) == 1 &&
                        last.Count(r => r.Contains("OutOfStock")) == 1, "last unit granted incorrectly");
                    winner = last[0].Contains("OutOfStock") ? 2 : 1;
                    Verify((await store.LoadAsync())!, mode, winner, 0);
                    // Disconnect without reading the acknowledgement.
                    var client = winner == 1 ? one : two;
                    Send(client, winner, "!buy 473 1 lost");
                    await Until(async () => (await store.LoadAsync())!.Shop.Purchases.Length == 4);
                    client.Disconnect("reply not read");
                    Verify((await store.LoadAsync())!, mode, winner, 1);
                }
                else
                {
                    Verify(snapshot, mode, winner, pass);
                    one = await PersistenceTests.Join(port, snapshot, winner);
                    async Task Expect(string command, string result)
                    {
                        Send(one, winner, command);
                        string notice = await ReadReply(one, winner);
                        Check(notice.Contains(result), $"unexpected reply to {command}, {notice}");
                    }
                    await Expect("!buy 472 1 last", "Already processed");
                    await Expect("!buy 473 1 lost", "Already processed");
                    await Expect("!buy 473 2 lost", "InvalidPayload");
                    await Expect("!sell 473 1 lost", "InvalidPayload");
                    await Expect("!sell 473 1 sale", pass == 1 ? "Sold" : "Already processed");
                    Verify((await store.LoadAsync())!, mode, winner, 2);
                }
            }
            finally
            {
                await PersistenceTests.StopTestServer(server);
                one?.Shutdown("test complete");
                two?.Shutdown("test complete");
            }
        }
        Console.WriteLine($"PASS UDP {mode} wallet race, last unit, lost reply, two abrupt restarts, buy/sale replay");
    }

    private static byte[] Prediction(long id, WalletMode mode, int amount) =>
        LobbyProtocol.Frame(13, w => w.Root(new(0, 1), f =>
        {
            if (mode == WalletMode.Shared)
            {
                if (amount > 0) f.Fields(NetSchema.Team, 0, 1);
                else f.Fields(NetSchema.Team, 0);
                f.Write(amount);
                if (amount > 0) f.Write(amount);
                return;
            }
            if (amount > 0)
            {
                f.Fields(NetSchema.Team, 1, 17);
                f.Write(amount);
            }
            else f.Fields(NetSchema.Team, 17);
            f.Edit(NetEdit.Update, default, key => key.Write(id), entry =>
            {
                entry.Write(false);
                entry.Block(value => value.Write(amount));
            });
        }), id);

    private static async Task MenuRecovery(string path, WalletMode mode)
    {
        var initial = Farm(100, mode);
        initial = initial with { Players = initial.Players.SetItem(0, initial.Players[0] with
            { ResumeLocationId = "SeedShop", ResumePosition = new(4, 19.25) }) };
        var store = new FileSnapshotStore(path);
        await store.WriteAsync(Guid.NewGuid(), initial);

        void VerifyMenu(WorldSnapshot snapshot, int count)
        {
            long gold = count == 1 ? 80 : 90;
            Check(snapshot.Wallet.Balance(1) == gold && snapshot.Wallet.Balance(2) ==
                (mode == WalletMode.Shared ? gold : 100) && Bag(snapshot).Slots[5]?.Quantity == (count == 1 ? 11 : 10) &&
                snapshot.Shop.Purchases is [{ Quantity: 1 }] && snapshot.ItemFlows!.Count == count &&
                snapshot.ItemFlows.All(f => f.Retail is { RequestId: null }), "menu settlement absent or torn");
            InitialWorld.Validate(snapshot);
        }

        for (int pass = 0; pass < 3; pass++)
        {
            using var server = PersistenceTests.Launch(path, 0);
            NetClient? client = null;
            try
            {
                int port = await PersistenceTests.Ready(server);
                var snapshot = (await store.LoadAsync())!;
                if (pass > 0) VerifyMenu(snapshot, pass);
                if (pass == 2) break;
                client = await PersistenceTests.Join(port, snapshot);
                foreach (var bytes in new[] { Prediction(1, mode, pass == 0 ? -20 : 10),
                    pass == 0 ? ShopProtocolTests.StoreStack() : Counts(11, 1, (5, 10)) })
                {
                    var packet = client.CreateMessage();
                    packet.Write(bytes);
                    client.SendMessage(packet, NetDeliveryMethod.ReliableOrdered);
                }
                // The first private bag update must already refer to a committed snapshot.
                byte type;
                do
                {
                    var update = await Receive(client, NetIncomingMessageType.Data);
                    type = update.ReadByte();
                    client.Recycle(update);
                } while (type != 0);
                VerifyMenu((await store.LoadAsync())!, pass + 1);
            }
            finally
            {
                await PersistenceTests.StopTestServer(server);
                client?.Shutdown("test complete");
            }
        }
        Console.WriteLine($"PASS UDP {mode} wallet unkeyed menu purchase and sale committed before bag, two abrupt restarts");
    }

    private static async Task LastGold(WalletMode mode)
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), Farm(20, mode));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "SeedShop", 4, 19);
        await Enter(lan, 2, "SeedShop", 5, 19);
        // Absolute stack predictions use normal farmer root clocks, without chat or order IDs.
        foreach (long id in new[] { 1L, 2L, 1L, 2L })
        {
            lan.Send(id, Prediction(id, mode, -20));
            lan.Send(id, ShopProtocolTests.StoreStack(id));
        }
        await Task.WhenAll(lan.Expect(1, 0, LobbyProtocol.HostId, true), lan.Expect(2, 0, LobbyProtocol.HostId, true));
        int successes = mode == WalletMode.Shared ? 1 : 2;
        var result = (await engine.InspectAsync()).World;
        Check(result.Wallet.Balance(1) == 0 && result.Wallet.Balance(2) == 0 &&
            result.Shop.Purchases.Length == successes && result.ItemFlows!.Count == successes &&
            Bag(result, 1).Slots[5]!.Quantity + Bag(result, 2).Slots[5]!.Quantity == 20 + successes,
            "concurrent inventory predictions overspent the available gold");
        InitialWorld.Validate(result);
        Console.WriteLine($"PASS UDP {mode} wallet 20g limit with duplicate unkeyed inventory predictions");
    }

    private sealed class SlowStore : ISnapshotStore
    {
        public readonly TaskCompletionSource Writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<WorldSnapshot?> LoadAsync() => Task.FromResult<WorldSnapshot?>(null);
        public async Task WriteAsync(Guid saveId, WorldSnapshot snapshot)
        {
            if (snapshot.Shop.Purchases.Length == 1 && Writing.TrySetResult())
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static async Task SlowCheckpoint(WalletMode mode)
    {
        var store = new SlowStore();
        await using var engine = await LobbySnapshot.OpenAsync(store, Farm(1000, mode));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "SeedShop", 4, 19);
        await Enter(lan, 2, "SeedShop", 5, 19);
        // The private correction tells us the seller's first half was received.
        lan.Send(1, Prediction(1, mode, 10));
        await lan.Expect(1, 13, LobbyProtocol.HostId, true);
        lan.Send(2, Chat(2, "!buy 472 1 slow"));
        await store.Writing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            // Queue the second half immediately. Only the other buyer's
            // checkpoint is slower than the normal 500 ms pairing timeout.
            lan.Send(1, Counts(11, 1, (5, 9)));
            await Task.Delay(650);
        }
        finally { store.Release.TrySetResult(); }
        Check((await Reply(lan, 2)).Contains("Purchased"), "missing buyer acknowledgement");
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        var world = (await engine.InspectAsync()).World;
        Check(world.ItemFlows!.Count == 2 && world.Shop.Purchases is [{ PlayerId: 2, Quantity: 1 }] &&
            Bag(world, 1).Slots[5]?.Quantity == 9 && Bag(world, 2).Slots[5]?.Quantity == 11 &&
            world.Wallet.Balance(1) == (mode == WalletMode.Shared ? 990 : 1010) &&
            world.Wallet.Balance(2) == (mode == WalletMode.Shared ? 990 : 980),
            "another buyer's checkpoint expired a queued sale");
        InitialWorld.Validate(world);
        Console.WriteLine($"PASS UDP {mode} wallet slow checkpoint preserves another player's pending menu sale");
    }

    private sealed class InterruptedStore(Exception failure) : ISnapshotStore
    {
        public int Calls;
        public Task<WorldSnapshot?> LoadAsync() => Task.FromResult<WorldSnapshot?>(null);
        public Task WriteAsync(Guid saveId, WorldSnapshot snapshot)
        {
            if (snapshot.Shop.Purchases.Length > 0 && ++Calls == 1) throw failure;
            return Task.CompletedTask;
        }
    }

    private static async Task InterruptedSave(Exception failure)
    {
        var store = new InterruptedStore(failure);
        await using (var engine = await LobbySnapshot.OpenAsync(store, Farm(1000)))
        await using (var lan = new LanFixture(engine))
        {
            await lan.Join(1);
            await Enter(lan, 1, "SeedShop", 4, 19);
            string pending = await Order(lan, 1, "!buy 472 2 stable");
            Check(pending.Contains("pending save"), "failed save acknowledged as final, " + pending);
            string retry = await Order(lan, 1, "!buy 472 2 stable");
            var after = (await engine.InspectAsync()).World;
            Check(retry.Contains("Already processed") && store.Calls == 2 && after.Wallet.Balance(1) == 960 &&
                after.Shop.Purchases is [{ Quantity: 2 }] && Bag(after).Slots[5]?.Quantity == 12,
                "retry applied another purchase");
            Check((await Order(lan, 1, "!buy 472 1 a?")).Contains("InvalidPayload"), "invalid order ID accepted");
            lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 60, 17, 32));
            await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Any(p => p.LocationId == "Farm"));
            await lan.Drop(1);
            await lan.Join(1);
            await Enter(lan, 1, "SeedShop", 4, 19);
            Check((await Order(lan, 1, "!buy 472 2 stable")).Contains("Already processed"), "lost receipt on reconnect");
            var restored = (await engine.InspectAsync()).World;
            Check(restored.Wallet == after.Wallet && restored.Shop == after.Shop && Bag(restored) == Bag(after),
                "same-process reconnect changed settlement");
            var flow = restored.ItemFlows![0];
            var altered = flow with { Retail = flow.Retail! with { RequestId = "different" } };
            try
            {
                InitialWorld.Validate(restored with { ItemFlows = restored.ItemFlows.SetItem(0, altered) });
                throw new InvalidOperationException("altered request ID accepted");
            }
            catch (InvalidDataException) { }
            Console.WriteLine($"PASS UDP {failure.GetType().Name} and same-process reconnect preserve a single receipt");
        }
    }

    public static async Task Run()
    {
        await InterruptedSave(new IOException("simulated interrupted save"));
        await InterruptedSave(new System.Text.Json.JsonException("malformed snapshot manifest"));
        await InterruptedSave(new AggregateException("No valid committed snapshot", new InvalidDataException()));
        var path = Directory.CreateTempSubdirectory("valley-trade-").FullName;
        try
        {
            foreach (var mode in new[] { WalletMode.Shared, WalletMode.Separate })
            {
                await MenuRecovery(Directory.CreateDirectory(Path.Combine(path, "menu-" + mode)).FullName, mode);
                await LastGold(mode);
                await SlowCheckpoint(mode);
                await Race(Directory.CreateDirectory(Path.Combine(path, mode.ToString())).FullName, mode);
            }
        }
        finally { Directory.Delete(path, true); }
    }
}
