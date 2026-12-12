using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

static class FerryTests
{
    private static WorldSnapshot Dock(Calendar date, bool repaired = true)
    {
        var w = InitialWorld.Create(date);
        return w with
        {
            Revision = 1,
            Locations = w.Locations.Add(new("BoatTunnel", 16, 14, false)).Add(new("IslandSouth", 43, 60, false)),
            TeamFlags = repaired ? w.TeamFlags.Add(TravelProgress.Ferry, new(TravelProgress.Enabled, 1, "fixture")) : w.TeamFlags,
            Players = w.Players.Select(p => p with { ResumeLocationId = "BoatTunnel", ResumePosition = new(4, 10.25) })
                .ToImmutableArray()
        };
    }

    public static async Task Schedule()
    {
        bool Open(int time, int season = 0, int day = 1) => PassengerRoute.Ferry.IsOpen(new(1, season, day, time));
        Require(!Open(750) && Open(800) && Open(1650) && !Open(1700), "boat shop door");
        Require(!Open(1000, 1, 11) && !Open(1000, 0, 13) && !Open(1000, 3, 25), "boat festival closure");
        Require(Open(1200, 0, 15) && Open(1200, 3, 16) && Open(1200, 2, 27), "open shop on minor festival");
        Require(PassengerRoute.FerryReturn.IsOpen(new(1, 0, 1, 2430)), "cannot return late");
        foreach (bool repaired in new[] { false, true })
        {
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Dock(new(1, 0, 1, 800), repaired));
            var a = await JoinFarm(e);
            await Credit(e, 999);
            await Host(e.RideAsync(a, 0, PassengerRoute.Ferry),
                repaired ? ErrorCode.InsufficientFunds : ErrorCode.MissingPrerequisite);
            await RejectWith(e, new ChangePlayerLocation(a, "IslandSouth", new(21, 41), 0, 0),
                repaired ? ErrorCode.AccessDenied : ErrorCode.MissingPrerequisite);
            Require((await Snapshot(e)).Wallet.Balance(1) == 999, "failed crossing charged player");
        }
    }

    public static Task Separate() => WithDisk(async store =>
    {
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Dock(new(1, 0, 1, 800))))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Host(e.SetWalletModeAsync(new(WalletMode.Separate, 0)));
            await Credit(e, 1000);
            await Credit(e, 1250, 2);
            await Walk(e, b, new(6, 6.25));
            var tickets = await Task.WhenAll(e.RideAsync(a, 0, PassengerRoute.Ferry),
                e.RideAsync(b, 0, PassengerRoute.Ferry), e.RideAsync(a, 0, PassengerRoute.Ferry));
            Require(tickets.Count(t => t.Kind == ResultKind.Applied) == 2 &&
                tickets.Count(t => t.Error == ErrorCode.StaleUpdate) == 1, "duplicate trip");
            var world = await Snapshot(e);
            Require(world.Wallet.Balance(1) == 0 && world.Wallet.Balance(2) == 250 &&
                world.Players.All(p => p.ResumeLocationId == "IslandSouth" && p.ResumePosition == PassengerRoute.Ferry.Landing),
                "separate wallets or landing");
            await e.ShutdownAsync();
        }
        await using var resumed = await ServerEngine.CreateAsync(store);
        var guest = await JoinFarm(resumed, 2);
        await Walk(resumed, guest, new(19, 43.25));
        await Host(resumed.RideAsync(guest, 0, PassengerRoute.FerryReturn));
        var saved = await Snapshot(resumed);
        Require(saved.Restoration.BoatPassengers.SetEquals([1L, 2L]) &&
            (await resumed.GetPrivatePlayerStateAsync(guest, 2))!.Restoration.BoatPassengers.SetEquals([2L]),
            "persist the first crossing separately for each player");
        Require(saved.Wallet.Balance(2) == 250 && saved.Players.Single(p => p.Id == 2).ResumeLocationId == "BoatTunnel" &&
            saved.Players.Single(p => p.Id == 1).ResumeLocationId == "IslandSouth", "free ferry return after restart");
        InitialWorld.Validate(saved);
    });
}
