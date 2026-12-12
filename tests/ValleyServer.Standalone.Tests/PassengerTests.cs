using ValleyServer.Standalone;
using static FarmFixture;

static partial class PassengerTests
{
    private static WorldSnapshot BusFarm(int time = 1000, bool repaired = true)
    {
        var w = InitialWorld.Create(new(1, 0, 1, time));
        return w with
        {
            Revision = 1,
            Locations = w.Locations.Add(new("BusStop", 65, 30, false)).Add(new("Desert", 50, 60, false)),
            TeamFlags = repaired ? w.TeamFlags.Add(TravelProgress.Bus, new(TravelProgress.Enabled, 1, "fixture")) : w.TeamFlags
        };
    }

    public static async Task BusRules()
    {
        var route = PassengerRoute.Bus;
        bool Open(int time, int day = 1, int season = 0) => route.IsOpen(new(1, season, day, time));
        Require(!Open(950) && Open(1000) && Open(1650) && !Open(1700), "Pam's ordinary hours");
        Require(!Open(1100, 13) && !Open(1200, 11, 1) && !Open(1200, 8, 3), "festival closure");
        Require(!Open(840, 15) && Open(850, 15) && Open(2440, 17) && !Open(2450, 17), "festival hours");
        Require(Open(600, 25) && Open(600, 16) && !PassengerRoute.PamOnDuty(new(1, 0, 25, 1200)),
            "driver absence and self-service");
        Require(PassengerRoute.BusReturn.IsOpen(new(1, 0, 13, 2350)), "return trip stranded a visitor");

        foreach (var (w, expected) in new[]
        {
            (BusFarm(950), ErrorCode.InvalidPhase), (BusFarm(1700), ErrorCode.InvalidPhase),
            (BusFarm(repaired: false), ErrorCode.MissingPrerequisite),
            (BusFarm() with { Locations = BusFarm().Locations.RemoveAt(4) }, ErrorCode.InvalidLocation)
        })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: w);
            var a = await JoinFarm(e);
            await Travel(e, a, "BusStop", 17, 12);
            await Credit(e, 500);
            var actor = await Actor(e, a);
            var before = await Snapshot(e);
            await Host(e.RideAsync(a, actor.MovementEpoch, route), expected);
            Require((await Snapshot(e)).Revision == before.Revision && (await Actor(e, a)) == actor,
                "denied ticket changed world");
        }

        await using var server = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: BusFarm());
        var player = await JoinFarm(server);
        await Host(server.RideAsync(player, 0, route), ErrorCode.InvalidLocation);
        await Travel(server, player, "BusStop", 29, 15);
        long epoch = (await Actor(server, player)).MovementEpoch;
        await RejectWith(server, new ChangePlayerLocation(player, "Desert", route.Landing, 2, epoch), ErrorCode.AccessDenied);
        await Host(server.RideAsync(player, epoch, route), ErrorCode.OutOfReach);
        await Travel(server, player, "BusStop", 22, 9);
        await Credit(server, 499);
        await Host(server.RideAsync(player, (await Actor(server, player)).MovementEpoch, route), ErrorCode.InsufficientFunds);
        Require((await Snapshot(server)).Wallet.Balance(1) == 499, "insufficient funds still charged");
    }

    public static Task BusRace() => WithDisk(async store =>
    {
        long winner;
        var bus = PassengerRoute.Bus;
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: BusFarm()))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Travel(e, a, "BusStop", 17, 12);
            await Travel(e, b, "BusStop", 22, 9);
            await Credit(e, 500);
            var before = await Snapshot(e);
            var tickets = await Task.WhenAll(e.RideAsync(a, 1, bus), e.RideAsync(b, 1, bus));
            Require(tickets.Count(r => r.Kind == ResultKind.Applied) == 1 &&
                tickets.Count(r => r.Error == ErrorCode.InsufficientFunds) == 1, "single fare contention");
            winner = tickets[0].Kind == ResultKind.Applied ? 1 : 2;
            var session = winner == 1 ? a : b;
            await Host(e.RideAsync(session, 1, bus), ErrorCode.StaleUpdate);
            var after = await Snapshot(e);
            Require(after.Revision == before.Revision + 1 && after.Wallet.Version == before.Wallet.Version + 1 &&
                after.Wallet.Balance(1) == 0 && after.Calendar == before.Calendar, "atomic fare and warp");
            Require((await Actor(e, session)).Position == bus.Landing &&
                (await Actor(e, session == a ? b : a)).LocationId == "BusStop", "passenger or observer displaced");
            await e.ShutdownAsync();
        }
        await using var reloaded = await ServerEngine.CreateAsync(store);
        var returning = await JoinFarm(reloaded, winner);
        var resumed = await Actor(reloaded, returning);
        Require(resumed.LocationId == "Desert" && resumed.Position == bus.Landing, "unpaid trip after restart");
        await Host(reloaded.RideAsync(returning, resumed.MovementEpoch, bus), ErrorCode.InvalidLocation);
        await Host(reloaded.RideAsync(returning, resumed.MovementEpoch, PassengerRoute.BusReturn));
        Require((await Actor(reloaded, returning)).LocationId == "BusStop" &&
            (await Actor(reloaded, returning)).Position == PassengerRoute.BusReturn.Landing &&
            (await Snapshot(reloaded)).Wallet.Balance(winner) == 0, "free return after reconnect");
        InitialWorld.Validate(await Snapshot(reloaded));
    });
}
