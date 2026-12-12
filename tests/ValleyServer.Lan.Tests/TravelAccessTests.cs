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
            uint lastTick = 0;
            foreach (byte flags in new byte[] { 36, 32 })
            {
                lan.Send(1, WorldProtocolTests.Warp(1, to, x, y, flags));
                var map = await lan.Expect(1, 3, skipOthers: true);
                var reader = NetReader.Frame(map, 3, 0, out _);
                Check(reader.Boolean() && reader.Byte() == 1 && reader.Byte() == 2, "invalid replacement root");
                uint tick = reader.UInt32();
                Check(tick > lastTick && reader.UInt32() == 0 && reader.Byte() == 0 &&
                    reader.String(96) == ClientMap.Supported[from].Type, "locked destination changed the map to " + to);
                lastTick = tick;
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
        await Restart(world);
        await Progression(world);
    }

    // Exercise actual engine mutations and disk snapshots. An operator-created
    // test flag represents a completed prerequisite, never a player's ticket.
    private static async Task Restart(WorldSnapshot initial)
    {
        static async Task Join(ServerEngine engine, long player)
        {
            var id = Guid.NewGuid();
            var profile = (await engine.InspectAsync()).World.Players.Single(p => p.Id == player);
            await engine.ExecuteAsync(new OpenSession(id));
            await engine.ExecuteAsync(new ReservePlayer(id, player, profile.ProfileVersion));
            Check((await engine.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join after load");
        }
        var dir = Directory.CreateTempSubdirectory("lan-route-");
        try
        {
            var store = new FileSnapshotStore(dir.FullName);
            await using (var engine = await LobbySnapshot.OpenAsync(store, initial))
            {
                await Join(engine, 1);
                var actor = (await engine.InspectAsync()).OnlinePlayers.Single();
                var id = actor.SessionId;
                Check((await engine.ExecuteAsync(new ChangePlayerLocation(id, "Town", new(2, 1), 2,
                    actor.MovementEpoch))).Kind == ResultKind.Applied, "reach demonstration counter");
                var epoch = (await engine.InspectAsync()).OnlinePlayers.Single().MovementEpoch;
                Check((await engine.ExecuteAsync(new ContributeBundle(id, 0, 0, epoch, BundleKind.Supplies, 0)))
                    .Kind == ResultKind.Applied, "sample wood contribution");
                Check((await engine.ExecuteAsync(new ChangePlayerLocation(id, "CommunityCenter", new(32, 23), 2,
                    epoch))).Error == ErrorCode.MissingPrerequisite, "sample donation opened the LAN community center");
                foreach (string key in new[] { TravelProgress.Center, TravelProgress.Bus, TravelProgress.Ferry })
                    Check((await engine.SetWorldFlagAsync(new(FlagTarget.Team, key, TravelProgress.Enabled, 0, "test")))
                        .Kind == ResultKind.Applied, "test team progress");
                await engine.CheckpointAsync();
            }

            await using (var engine = await LobbySnapshot.OpenAsync(new FileSnapshotStore(dir.FullName), LobbySnapshot.NewFarm()))
            {
                var reloaded = (await engine.InspectAsync()).World;
                Check(reloaded.WorldId == initial.WorldId && reloaded.TeamFlags.Count == 3 &&
                    reloaded.TeamFlags.Values.All(v => v.Value == TravelProgress.Enabled) &&
                    reloaded.Community.Bundles.Length == 1, "team unlocks or sample history lost on restart");
                await Join(engine, 2);
                await Join(engine, 1);
                async Task TryMove(long player, string map, ErrorCode expected = ErrorCode.None)
                {
                    var before = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == player);
                    var result = await engine.ExecuteAsync(new ChangePlayerLocation(before.SessionId, map,
                        new(2, 1), 2, before.MovementEpoch));
                    var current = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == player);
                    Check(result.Error == expected && (expected == ErrorCode.None ? current.LocationId == map :
                        current == before), $"player {player} to {map} expected {expected}, received {result.Error}");
                }
                await TryMove(2, "CommunityCenter", ErrorCode.AccessDenied);
                await TryMove(2, "Town");
                await TryMove(2, "CommunityCenter");
                await TryMove(1, "BusStop");
                await TryMove(1, "Desert", ErrorCode.AccessDenied);
                await TryMove(1, "Beach");
                await TryMove(1, "IslandSouth", ErrorCode.AccessDenied);
                Check((await engine.ClearWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Center, 1, "test")))
                    .Kind == ResultKind.Applied, "clear center before save");
                await engine.SetWorldFlagAsync(new(FlagTarget.Personal(2), TravelProgress.Center, TravelProgress.Enabled, 0, "test"));
                var saved = await engine.InspectAsync();
                Check(saved.OnlinePlayers.Single(p => p.PlayerId == 2).LocationId == "CommunityCenter" &&
                    saved.World.Wallet.Balance(1) == 5000 && saved.World.Wallet.Version == initial.Wallet.Version,
                    "unpaid trip affected peer or wallet");
                await engine.CheckpointAsync();
            }

            await using (var engine = await LobbySnapshot.OpenAsync(new FileSnapshotStore(dir.FullName), LobbySnapshot.NewFarm()))
            {
                var reloaded = (await engine.InspectAsync()).World;
                Check(reloaded.TeamFlags[TravelProgress.Center] is { Value: null, Version: 2 } &&
                    reloaded.Players.Single(p => p.Id == 2).PersonalFlags[TravelProgress.Center].IsSet,
                    "cleared team flag must stay cleared despite personal flag");
                await Join(engine, 2);
                var actor = (await engine.InspectAsync()).OnlinePlayers.Single();
                var id = actor.SessionId;
                Check(actor.LocationId == "CommunityCenter" && (await engine.ExecuteAsync(
                    new ChangePlayerLocation(id, "Town", new(53, 22), 2, actor.MovementEpoch))).Kind == ResultKind.Applied,
                    "unable to exit after revocation");
                Check((await engine.ExecuteAsync(new ChangePlayerLocation(id, "CommunityCenter", new(32, 23), 2,
                    actor.MovementEpoch + 1))).Error == ErrorCode.MissingPrerequisite, "personal flag bypassed team progress");
            }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("PASS two disk reloads, team access, sample donation isolation, unpaid trips and safe exit");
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
        await Move("Desert", ErrorCode.AccessDenied);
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
        await Move("IslandSouth", ErrorCode.MissingPrerequisite);
        await engine.SetWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Ferry, TravelProgress.Enabled, 0, "test"));
        await Move("IslandSouth", ErrorCode.AccessDenied);
        await engine.ClearWorldFlagAsync(new(FlagTarget.Team, TravelProgress.Ferry, 1, "test"));
        Check((await engine.UpdateRouteAsync(new(false, 2))).Kind == ResultKind.Applied, "close ferry");
        await Move("Beach");
        await Move("IslandSouth", ErrorCode.MissingPrerequisite);
        Console.WriteLine("PASS team access, route availability without tickets and sample membership isolation");
    }
}
