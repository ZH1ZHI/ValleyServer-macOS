using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class CenterIntroTests
{
    private static byte[] Receipt(long id, string name = "611439") =>
        LobbyProtocol.Frame(33, w => { w.Write((byte)0); w.Write("Town"); w.Write(false); w.Write(name); }, id);

    public static async Task Run()
    {
        var id = Guid.Parse("00000000-0000-0000-0000-000000000093");
        var world = LobbySnapshot.NewFarm() with
        {
            WorldId = id, Calendar = new(1, 0, 5, 1000), Shop = ShopState.Fresh(5),
            Conditions = DailyConditions.Create(id, 5)
        };
        bool At(int day, int time) => CenterIntro.Eligible(world with { Calendar = new(1, 0, day, time) });
        Check(!At(4, 1200) && !At(5, 750) && At(5, 800) && At(5, 1300) && !At(5, 1310), "intro dates");
        var region = world.Conditions.Regions[WeatherRegion.Town];
        foreach (var kind in new[] { WeatherKind.Rain, WeatherKind.Storm })
        {
            var regions = world.Conditions.Regions.SetItem(WeatherRegion.Town,
                region with { Today = region.Today with { Kind = kind } });
            Check(!CenterIntro.Eligible(world with { Conditions = world.Conditions with { Regions = regions } }), "wet town");
        }
        Check(!CenterIntro.Completed(Receipt(1)[..^1], 1) && !CenterIntro.Completed(Receipt(2), 1) &&
            !CenterIntro.Completed(Receipt(1, "other"), 1) && !CenterIntro.Completed([..Receipt(1), 1], 1),
            "invalid completion signal");
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        async Task Move(long player, string map, int x, int y)
        {
            lan.Send(player, WorldProtocolTests.Warp(player, map, x, y, 20));
            await lan.Expect(player, 3, skipOthers: true);
        }
        lan.Send(1, Receipt(1));
        await Move(1, "BusStop", 42, 24);
        await Move(1, "Town", 2, 54);
        Check((await lan.Expect(1, 4, LobbyProtocol.HostId, true)).SequenceEqual(CenterIntro.Request()), "offer");
        lan.Send(2, Receipt(2));
        await Move(2, "Town", 2, 54);
        lan.Send(1, Receipt(1, "other"));
        await Move(1, "BusStop", 42, 24);
        lan.Send(1, Receipt(1));
        await Move(1, "Town", 2, 54);
        await lan.Expect(1, 4, LobbyProtocol.HostId, true);
        Check(!(await engine.InspectAsync()).World.TeamFlags.ContainsKey(TravelProgress.Center), "premature permission");
        lan.Send(1, WorldProtocolTests.Warp(1, "CommunityCenter", 0, 0, 12));
        await lan.Expect(1, 3, skipOthers: true);
        Check((await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1).LocationId == "Town",
            "event interior changed saved player location");
        lan.Send(1, WorldProtocolTests.Warp(1, "Town", 31, 11, 32));
        lan.Send(1, Receipt(1));
        lan.Send(1, Receipt(1));
        await Until(async () => (await engine.InspectAsync()).World.TeamFlags.ContainsKey(TravelProgress.Center));
        await Move(2, "CommunityCenter", 32, 23);
        var view = await engine.InspectAsync();
        Check(view.World.TeamFlags[TravelProgress.Center] is { Version: 1, Value: TravelProgress.Enabled } &&
            view.OnlinePlayers.Single(p => p.PlayerId == 2).LocationId == "CommunityCenter" &&
            !CenterIntro.Eligible(view.World), "idempotent shared completion");
        Console.WriteLine("PASS host event conditions, private offer, valid completion once, peer access");
    }
}
