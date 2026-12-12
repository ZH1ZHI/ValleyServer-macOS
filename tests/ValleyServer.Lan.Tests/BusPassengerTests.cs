using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class BusPassengerTests
{
    private static WorldSnapshot Morning()
    {
        var world = LobbySnapshot.NewFarm();
        var slots = StandardBundles.All.Where(x => x.Room == 1).Take(4)
            .Concat(StandardBundles.All.Where(x => x.Room == 4))
            .ToImmutableDictionary(x => x.Id, x => Enumerable.Range(0, x.Needed).ToImmutableArray());
        long version = 2 + slots.Values.Sum(x => x.Length);
        return world with
        {
            Revision = version + 2, Calendar = new(1, 0, 2, 1100), Shop = ShopState.Fresh(2),
            Conditions = DailyConditions.Create(world.WorldId, 2),
            Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = world.Wallet.Gold.Add(0, 500) },
            TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture"))
                .Add(TravelProgress.Bus, new(TravelProgress.Enabled, 1, "vault")),
            Restoration = world.Restoration with { Version = version, ScrollDays = world.Restoration.ScrollDays.Add(1, 1),
                Readers = [1], Slots = slots, RestoredRooms = [4] }
        };
    }

    private static byte[] Money(long player, uint tick, int delta) =>
        LobbyProtocol.Frame(13, w => w.Root(new(0, tick), fields =>
        {
            fields.Fields(NetSchema.Team, 0);
            fields.Write(delta);
        }), player);

    private static void CheckMoney(byte[] frame, int expected)
    {
        var r = NetReader.Frame(frame, 13, LobbyProtocol.HostId, out _);
        var fields = r.Root(NetSchema.Team, out _);
        Check(fields.Has(0) && fields.Only(0) && r.Int32() == expected && r.End, $"expected wallet change {expected}");
    }

    private static async Task LastDeparture()
    {
        var world = Morning();
        world = world with { Calendar = world.Calendar with { TimeOfDay = 1650 } };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        lan.Send(1, WorldProtocolTests.Warp(1, "BusStop", 17, 12, 36));
        await lan.Expect(1, 3, skipOthers: true);
        lan.Send(1, Money(1, 1, -500));
        CheckMoney(await lan.Expect(1, 13, LobbyProtocol.HostId, true), 500);
        await engine.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        await lan.Expect(1, 12, skipOthers: true);
        lan.Send(1, CabinTests.Move(10, 20, 12, 1));
        lan.Send(1, CabinTests.Move(11, 22, 10.25f, 1));
        lan.Send(1, WorldProtocolTests.Warp(1, "Desert", 16, 24, 36));
        await lan.Expect(1, 3, skipOthers: true);
        var view = await engine.InspectAsync();
        Check(view.World.Calendar.TimeOfDay >= 1700 && view.World.Wallet.Balance(1) == 0 &&
            view.OnlinePlayers.Single().LocationId == "Desert", "bus closed during boarding");
        Console.WriteLine("PASS UDP bus honors the last sale through the boarding animation");

        // A 1.6.15 passenger temporarily disappears offscreen at boarding.
        // Putting them back on the DesertBus trigger opens a second dialogue.
        await lan.Expect(1, 0, LobbyProtocol.HostId, true); // authoritative landing
        lan.Send(1, CabinTests.Move(12, 18, 27.25f));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single().Position == new Position(18, 27.25));
        lan.Send(1, LobbyProtocol.Frame(0, w =>
        {
            w.Write(1L);
            w.Root(new(13, 1), b =>
            {
                b.Fields(NetSchema.Farmer, 1, 2);
                b.Fields(NetSchema.Position, 0);
                b.Write(-10000f); b.Write(1744f);
                b.Write(3);
            });
        }, 1));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single().Facing == 3);
        // A different out-of-bounds step must still be corrected. A reply to
        // the hidden position would have acknowledged tick 13 instead of 14.
        lan.Send(1, CabinTests.Move(14, -1, 27.25f));
        var correction = NetReader.Frame(await lan.Expect(1, 0, LobbyProtocol.HostId, true), 0, LobbyProtocol.HostId, out _);
        Check(correction.Int64() == 1 && correction.Root(NetSchema.Farmer, out var clock).Has(1) &&
            clock.Host == 14 && correction.Fields(NetSchema.Position).Has(0) &&
            correction.Single() == 18 * 64 && correction.Single() == 1744, "bus hiding or ordinary movement correction");
        lan.Send(1, WorldProtocolTests.Warp(1, "BusStop", 22, 10, 36));
        await lan.Expect(1, 3, skipOthers: true);
        var returned = await engine.InspectAsync();
        Check(returned.OnlinePlayers.Single().Position == PassengerRoute.BusReturn.Landing &&
            returned.World.Wallet.Balance(1) == 0, "hidden passenger changed the fare or return landing");
        Console.WriteLine("PASS bus boarding hides the sprite without re-triggering the question or losing same-frame input");
    }

    public static async Task Run()
    {
        await LastDeparture();
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: Morning());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        static byte[] Depart(long player) => WorldProtocolTests.Warp(player, "Desert", 16, 24, 36);
        for (int p = 1; p <= 2; ++p)
        {
            lan.Send(p, WorldProtocolTests.Warp(p, "BusStop", 17, 12, 36));
            await lan.Expect(p, 3, null, true);
        }

        lan.Send(1, Depart(1));
        await lan.Expect(1, 3, null, true);
        lan.Send(1, Money(1, 2, -100));
        CheckMoney(await lan.Expect(1, 13, -2, true), 100);
        lan.Send(1, Depart(1));
        await lan.Expect(1, 3, null, true);
        var before = await engine.InspectAsync();
        Check(before.OnlinePlayers.All(p => p.LocationId == "BusStop") && before.World.Wallet.Balance(1) == 500,
            "unpaired warp or wrong fare admitted");

        // A duplicate debit prediction cannot buy two rides. A different
        // player sees only the committed debit, never the buyer's refund.
        for (int p = 1; p <= 2; ++p)
        {
            lan.Send(p, Money(p, 3, -500));
            lan.Send(p, Money(p, 3, -500));
            CheckMoney(await lan.Expect(p, 13, -2, true), 500);
        }
        Check((await engine.InspectAsync()).World.Wallet.Balance(1) == 500, "premature charge");
        lan.Send(1, Depart(1));
        lan.Send(2, Depart(2));
        for (int p = 1; p <= 2; ++p) CheckMoney(await lan.Expect(p, 13, -2, true), -500);
        var after = await engine.InspectAsync();
        var rider = after.OnlinePlayers.Single(p => p.LocationId == "Desert");
        Check(after.OnlinePlayers.Count(p => p.LocationId == "BusStop") == 1 && after.World.Wallet.Balance(1) == 0,
            "shared balance double-spent");
        lan.Send(rider.PlayerId, WorldProtocolTests.Warp(rider.PlayerId, "BusStop", 22, 10, 36));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.All(p => p.LocationId == "BusStop"));
        Check((await engine.InspectAsync()).World.Wallet.Balance(1) == 0, "return charged");
        Console.WriteLine("PASS UDP bus rejects missing and incorrect fares, deduplicates predictions and resolves the last shared 500g once");
    }
}
