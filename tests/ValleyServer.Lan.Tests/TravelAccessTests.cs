using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class TravelAccessTests
{
    private static readonly (string From, string To, int X, int Y, string Hint)[] Routes =
    [
        ("Town", "CommunityCenter", 32, 23, "Community Center"),
        ("BusStop", "Desert", 33, 29, "Desert"),
        ("Beach", "IslandSouth", 21, 41, "Island")
    ];

    public static async Task Run()
    {
        var world = LobbySnapshot.NewFarm();
        world = world with
        {
            Revision = world.Revision + 1,
            Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.SetItem(0, 5000) }
        };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (var (from, to, x, y, hint) in Routes)
        {
            lan.Send(1, WorldProtocolTests.Warp(1, from, 9, 9, 36));
            await lan.Expect(1, 3, skipOthers: true);
            var original = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);
            Check(original.LocationId == from, "could not reach " + from);
            var owner = await engine.GetPrivatePlayerStateAsync(original.SessionId, 1);
            foreach (byte flags in new byte[] { 36, 32 })
            {
                lan.Send(1, WorldProtocolTests.Warp(1, to, x, y, flags));
                var map = await lan.Expect(1, 3, skipOthers: true);
                var reader = NetReader.Frame(map, 3, 0, out _);
                Check(reader.Boolean() && reader.Byte() == 1 && reader.Int64() == 2 && reader.Int16() == 0 &&
                    reader.String(96) == ClientMap.Supported[from].Type, "locked destination changed the map to " + to);
                var frame = await lan.Expect(1, 10, LobbyProtocol.HostId, true);
                var notice = NetReader.Frame(frame, 10, LobbyProtocol.HostId, out _);
                Check(notice.Int64() == 1 && notice.Int16() == 0 &&
                    notice.String(512).Contains(hint, StringComparison.OrdinalIgnoreCase) && notice.End,
                    "missing private travel hint for " + to);
                var view = await engine.InspectAsync();
                var player = view.OnlinePlayers.Single(p => p.PlayerId == 1);
                var after = await engine.GetPrivatePlayerStateAsync(player.SessionId, 1);
                Check(view.OnlinePlayers.Length == 2 && player.SessionId == original.SessionId &&
                    player.LocationId == from && player.Position == original.Position &&
                    player.MovementEpoch == original.MovementEpoch && player.Facing == original.Facing &&
                    owner != null && after != null && after.Gold == 5000 && after.Gold == owner.Gold &&
                    after.Backpack == owner.Backpack && view.World.Wallet == world.Wallet,
                    "denied journey changed the session, wallet or bag");
            }
        }
        Console.WriteLine("PASS three locked destinations restore position and preserve inventory, money and peers");
        await Progression(world);
    }

    private static async Task Progression(WorldSnapshot world)
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        var id = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(id));
        await engine.ExecuteAsync(new ReservePlayer(id, 1, 0));
        Check((await engine.ExecuteAsync(new JoinPlayer(id, 1))).Kind == ResultKind.Applied, "join");
        async Task Move(string scene, ErrorCode expected = ErrorCode.None)
        {
            var actor = (await engine.InspectAsync()).OnlinePlayers.Single();
            var result = await engine.ExecuteAsync(new ChangePlayerLocation(id, scene, new(2, 1), 2, actor.MovementEpoch));
            Check(result.Error == expected, $"expected {expected} for {scene}, got {result.Error}");
        }

        await Move("Town");
        await engine.SetWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Center, TravelProgress.Enabled, 0, "test"));
        await Move("CommunityCenter");
        await engine.ClearWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Center, 1, "test"));
        await Move("Town");
        await Move("CommunityCenter", ErrorCode.MissingPrerequisite);
        await engine.SetWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Bus, "closed", 0, "test"));
        await Move("BusStop");
        await Move("Desert", ErrorCode.MissingPrerequisite);
        await engine.SetWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Bus, TravelProgress.Enabled, 1, "test"));
        await Move("Desert");
        await Move("BusStop");
        await Move("Town");
        var player = (await engine.InspectAsync()).OnlinePlayers.Single();
        long epoch = player.MovementEpoch;
        Check((await engine.ExecuteAsync(new BuyJojaMembership(id, 0, 0, epoch, 1))).Kind == ResultKind.Applied,
            "join development path");
        await Move("IslandSouth", ErrorCode.MissingPrerequisite);
        Check((await engine.ExecuteAsync(new PurchaseCommunityUpgrade(id, 1, 0, epoch, 2))).Kind == ResultKind.Applied,
            "community project");
        await Move("Beach");
        await Move("IslandSouth");
        Check((await engine.UpdateRouteAsync(new(false, 2))).Kind == ResultKind.Applied, "close ferry");
        await Move("Beach");
        await Move("IslandSouth", ErrorCode.MissingPrerequisite);
        Console.WriteLine("PASS host flags, cleared gates, community upgrade, ferry suspension and safe return");
    }
}
