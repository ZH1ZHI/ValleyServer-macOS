using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class FerryPassengerTests
{
    internal static WorldSnapshot Morning()
    {
        var world = LobbySnapshot.NewFarm();
        var slots = StandardBundles.All.ToImmutableDictionary(b => b.Id,
            b => Enumerable.Range(0, b.Needed).ToImmutableArray());
        var date = new Calendar(2, 0, 18, 1100);
        return world with
        {
            Revision = 200, Calendar = date, Shop = ShopState.Fresh(date.DayId),
            Entities = world.Entities! with { Resources = LobbySnapshot.InitialForage(world.Locations, date, 200) },
            Conditions = DailyConditions.Create(world.WorldId, date.DayId),
            TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture"))
                .Add(TravelProgress.Bus, new(TravelProgress.Enabled, 1, "vault"))
                .Add(TravelProgress.Ferry, new(TravelProgress.Enabled, 1, "boat-repair")),
            Restoration = new()
            {
                Readers = [1], ScrollDays = ImmutableDictionary<long, long>.Empty.Add(1, 5),
                Slots = slots, RestoredRooms = [0, 1, 2, 3, 4, 5], Version = 5 + slots.Sum(p => p.Value.Length),
                Repairs = [337, 709, 787], FerryReady = true
            },
            Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = world.Wallet.Gold.Add(0, 2000) },
            Players = world.Players.Select(p => p with
                { ResumeLocationId = "BoatTunnel", ResumePosition = new(4, 10.25) }).ToImmutableArray()
        };
    }

    private static async Task Predict(LanFixture lan, long player, uint tick, int price)
    {
        var packet = LobbyProtocol.Frame(13, w => w.Root(new(0, tick), fields =>
        {
            fields.Fields(NetSchema.Team, 0);
            fields.Write(-price);
        }), player);
        lan.Send(player, packet);
        lan.Send(player, packet);
        CheckMoney(await lan.Expect(player, 13, LobbyProtocol.HostId, true), price);
    }

    private static void CheckMoney(byte[] frame, int expected)
    {
        var r = NetReader.Frame(frame, 13, LobbyProtocol.HostId, out _);
        var fields = r.Root(NetSchema.Team, out _);
        Check(fields.Has(0) && fields.Only(0) && r.Int32() == expected && r.End, $"expected ferry wallet change {expected}");
    }

    private static void Sail(LanFixture lan, long actor, bool first)
    {
        // First sailing can include a local event warp before BoatJourney.
        // Later trips can go straight to the IslandSouth map request.
        if (first) lan.Send(actor, WorldProtocolTests.Warp(actor, "BoatTunnel", 4, 10, 8));
        lan.Send(actor, WorldProtocolTests.Warp(actor, "IslandSouth", 21, 43, 12));
    }

    private static async Task Return(LanFixture lan, long player)
    {
        // Step straight off the dock onto the LeaveIsland trigger. A bus-only
        // arrival filter must not discard this movement after a boat ride.
        lan.Send(player, CabinTests.Move(42, 19, 43.25f, player));
        lan.Send(player, CabinTests.Move(43, 15, 43.25f, player));
        lan.Send(player, WorldProtocolTests.Warp(player, "BoatTunnel", 6, 9, 32));
        await Until(async () => (await lan.Engine.InspectAsync()).OnlinePlayers.Any(p =>
            p.PlayerId == player && p.LocationId == "BoatTunnel" && p.Position == new Position(6, 9.25)));
    }

    private static async Task LastDeparture()
    {
        var world = Morning();
        world = world with { Calendar = world.Calendar with { TimeOfDay = 1650 } };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1, scenes: 2);
        await Predict(lan, 1, 2, 1000);
        await lan.Drop(1);
        await lan.Join(1, scenes: 2);
        Sail(lan, 1, first: false);
        await lan.Expect(1, 3, skipOthers: true);
        var cancelled = await engine.InspectAsync();
        Check(cancelled.World.Wallet.Balance(1) == 2000 && cancelled.OnlinePlayers.Single().LocationId == "BoatTunnel",
            "a disconnected passenger retained a pending fare");

        await Predict(lan, 1, 3, 1000);
        await engine.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        await lan.Expect(1, 12, skipOthers: true);
        Sail(lan, 1, first: true);
        await lan.Expect(1, 3, skipOthers: true);
        var arrived = await engine.InspectAsync();
        Check(arrived.World.Calendar.TimeOfDay >= 1700 && arrived.World.Wallet.Balance(1) == 1000 &&
            arrived.OnlinePlayers.Single().LocationId == "IslandSouth",
            "the first sailing was refused after the ticket office closed");
        await lan.Drop(1);
        await lan.Join(1, scenes: 2);
        var resumed = await engine.InspectAsync();
        Check(resumed.OnlinePlayers.Single().LocationId == "IslandSouth" && resumed.World.Wallet.Balance(1) == 1000 &&
            resumed.World.Restoration.BoatPassengers.Contains(1), "disconnected rider lost their paid trip");
        await Return(lan, 1);
        lan.Send(1, CabinTests.Move(50, 4, 10.25f, 1));
        await Predict(lan, 1, 4, 1000);
        Sail(lan, 1, first: false);
        await lan.Expect(1, 3, skipOthers: true);
        var closed = await engine.InspectAsync();
        Check(closed.World.Wallet.Balance(1) == 1000 && closed.OnlinePlayers.Single().LocationId == "BoatTunnel",
            "a new ticket was sold after closing");
        Console.WriteLine("PASS UDP ferry retains an approved sailing through closing and clears pending fares on disconnect");
    }

    public static async Task Run()
    {
        await LastDeparture();
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), Morning());
        await using var lan = new LanFixture(engine);
        await lan.Join(1, scenes: 2);
        await lan.Join(2, scenes: 2);
        await Predict(lan, 1, 2, 500);
        Sail(lan, 1, first: false);
        await lan.Expect(1, 3, skipOthers: true);
        await Predict(lan, 1, 3, 1000);
        Sail(lan, 2, first: false);
        await lan.Expect(2, 3, skipOthers: true);
        var pending = await engine.InspectAsync();
        Check(pending.World.Wallet.Balance(1) == 2000 && pending.OnlinePlayers.All(p => p.LocationId == "BoatTunnel"),
            "wrong price, stolen ticket or premature ferry charge");
        Sail(lan, 1, first: true);
        foreach (int p in new[] { 1, 2 }) CheckMoney(await lan.Expect(p, 13, LobbyProtocol.HostId, true), -1000);
        var first = await engine.InspectAsync();
        Check(first.OnlinePlayers.Single(p => p.PlayerId == 1) is
            { LocationId: "IslandSouth", Position: { X: 21, Y: 43.25 } } &&
            first.OnlinePlayers.Single(p => p.PlayerId == 2).LocationId == "BoatTunnel" &&
            first.World.Wallet.Balance(2) == 1000, "ferry displaced an observer or charged twice");
        await Return(lan, 1);
        Check((await engine.InspectAsync()).World.Wallet.Balance(1) == 1000, "return was not free");

        lan.Send(1, CabinTests.Move(44, 4, 10.25f, 1));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Any(p =>
            p.PlayerId == 1 && p.Position == new Position(4, 10.25)));
        for (int p = 1; p <= 2; ++p) await Predict(lan, p, 5, 1000);
        Sail(lan, 1, first: false);
        Sail(lan, 2, first: true);
        foreach (int p in new[] { 1, 2 }) CheckMoney(await lan.Expect(p, 13, LobbyProtocol.HostId, true), -1000);
        var after = await engine.InspectAsync();
        var rider = after.OnlinePlayers.Single(p => p.LocationId == "IslandSouth");
        Check(after.OnlinePlayers.Count(p => p.LocationId == "BoatTunnel") == 1 &&
            after.World.Wallet.Balance(rider.PlayerId) == 0, "ferry spent the last 1000g twice");
        long stranded = after.OnlinePlayers.Single(p => p.LocationId == "BoatTunnel").PlayerId;
        await Predict(lan, stranded, 6, 1000);
        Sail(lan, stranded, first: false);
        // Use a fresh prediction acknowledgement on this connection as a
        // barrier, ensuring the previous refused request has been processed.
        await Predict(lan, stranded, 7, 1000);
        var denied = await engine.InspectAsync();
        Check(denied.OnlinePlayers.Single(p => p.PlayerId == stranded).LocationId == "BoatTunnel" &&
            denied.World.Wallet.Balance(stranded) == 0, "insufficient funds admitted");
        Console.WriteLine("PASS UDP ferry validates price and buyer, event warp, uncharged return and last shared fare");
    }
}
