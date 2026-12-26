using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ShaftTests
{
    public static async Task Run()
    {
        var farm = LobbySnapshot.NewFarm(playerCount: 2);
        await using var e = await LobbySnapshot.OpenAsync(new Store(), farm);
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        var actor = (await e.InspectAsync()).OnlinePlayers.Single();
        var seen = new HashSet<Guid>();
        var sites = MineSite.Floors;
        Check(sites.Length == 120, "mine depth");
        foreach (var site in sites)
        {
            var map = ClientMap.Supported[site.LocationId];
            Check(map.Contains(site.Entrance) && map.Contains(site.Target) && map.Contains(site.Ladder) &&
                site.Ladder != new Position(6, 6) && site.Target != site.Ladder && seen.Add(LobbyProtocol.MineKey(site)), $"shaft geometry {site.Floor}");
            Check(map.Indoors && map.FieldCount == 66 && map.Asset == $@"Mines\{site.Layout}" &&
                farm.Locations.Any(l => l.Id == site.LocationId && l.Width == map.Width && l.Height == map.Height),
                "scene identity " + site.Floor);
            var local = actor with { LocationId = site.LocationId, Position = site.Ladder };
            if (site.Floor < 120)
            {
                var next = sites[site.Floor];
                var request = new WarpRequest(next.LocationId, new(6, 6), 2, false);
                Check(!LobbyServer.MineRoute(local, ref request, false, 0), "closed ladder");
                Check(LobbyServer.MineRoute(local, ref request, true, 0) && request.Tile == next.Entrance && request.NeedsMap,
                    $"next floor {site.Floor}");
            }
            var elevator = new WarpRequest(site.LocationId, new(6, 6), 2, true);
            var lobby = actor with { LocationId = "Mine", Position = new(17, 4) };
            Check(!LobbyServer.MineRoute(lobby, ref elevator, false, site.Floor - 1), "locked lift");
            Check(LobbyServer.MineRoute(lobby, ref elevator, false, site.Floor) == (site.Floor % 5 == 0),
                $"wrong lift floor {site.Floor}");
            var exit = new WarpRequest("Mine", new(0, 0), 2, false);
            Check(LobbyServer.MineRoute(local with { Position = site.Entrance }, ref exit, false, 0) &&
                exit.Tile == new Position(23, 8), "shaft exit");
        }
        Console.WriteLine("PASS 120 mine routes, ladder geometry, elevator checkpoints and unearned floor rejection");
        await Traverse(farm);
        await Combat(farm);
    }

    private static async Task Combat(WorldSnapshot farm)
    {
        var site = MineSite.At("UndergroundMine102")!;
        var initial = farm with { Revision = 1, Players = farm.Players.Select(p => p with
            { ResumeLocationId = site.LocationId, ResumePosition = site.Target,
                Mine = p.Mine with { ShaftDepth = 102, Version = 1 } }).ToImmutableArray() };
        await using var e = await LobbySnapshot.OpenAsync(new Store(), initial);
        await using var lan = new LanFixture(e);
        await lan.Join(1, scenes: 2);
        await lan.Join(2, scenes: 2);
        string status = await RetailTests.Order(lan, 1, "!mine");
        Check(status.Contains("Shadow Brute") && status.Contains("6/6"), "wrong enemy " + status);
        Check((await RetailTests.Order(lan, 1, "!attack")).Contains("5/6"), "first blow");
        var frame = await lan.Expect(2, 6, LobbyProtocol.HostId, true);
        Check(frame.AsSpan().IndexOf(LobbyProtocol.MineKey(site).ToByteArray()) > 0,
            "shared combat hit");
        Check((await RetailTests.Order(lan, 2, "!attack")).Contains("4/6"), "peer strike");
        var before = (await e.InspectAsync()).World;
        Check(site.Health(before) == 4 && before.Entities!.Drops.IsEmpty, "unexpected kill");
        await using var reopened = await LobbySnapshot.OpenAsync(new Store(), before);
        Check(site.Health((await reopened.InspectAsync()).World) == 4, "lost partial damage");
        Console.WriteLine("PASS shared damage, status, command attacks and reload on a three-digit shaft");
    }

    private static async Task Traverse(WorldSnapshot farm)
    {
        // Every combat room is already clear for today. Progress must still
        // be earned by visiting, and no room may be reached from an arbitrary tile.
        var initial = farm with
        {
            Revision = 1,
            Players = farm.Players.Select(p => p with { ResumeLocationId = "Mine",
                ResumePosition = p.Id == 1 ? new(23, 10) : new(17, 4) }).ToImmutableArray(),
            TeamFlags = MineSite.Floors.Where(s => !s.RestFloor).ToImmutableDictionary(
                s => "mine.target." + s.LocationId, _ => new WorldFlagState("1/0", 1, "mine:encounter"))
        };
        await using var e = await LobbySnapshot.OpenAsync(new Store(), initial);
        await using var lan = new LanFixture(e);
        await lan.Join(1, scenes: 2);
        uint tick = 10;
        async Task<OnlinePlayer> Warp(int who, int floor, string expected)
        {
            string location = floor == 0 ? "Mine" : "UndergroundMine" + floor;
            lan.Send(who, WorldProtocolTests.Warp(who, location, 6, 6, 36));
            await lan.Expect(who, 3, skipOthers: true);
            var actor = (await e.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == who);
            Check(actor.LocationId == expected, $"shaft request {location}, expected {expected}, got {actor.LocationId}");
            return actor;
        }
        foreach (var site in MineSite.Floors)
        {
            var actor = await Warp(1, site.Floor, site.LocationId);
            Check(actor.Position == site.Entrance with { Y = site.Entrance.Y + 0.25 }, $"wrong landing {site.Floor}");
            if (site.HasNext)
                lan.Send(1, CabinTests.Move(tick++, (float)site.Ladder.X, (float)site.Ladder.Y + 0.25f));
        }
        await Warp(1, 0, "Mine");
        await lan.Drop(1);
        await lan.Join(2, scenes: 2);
        await Warp(2, 101, "Mine");
        var lower = await Warp(2, 105, "UndergroundMine105");
        Check(lower.Position == new Position(29, 5.25), "incorrect elevator landing");
        await Warp(2, 5, "UndergroundMine5");
        await Warp(2, 0, "Mine");
        var world = (await e.InspectAsync()).World;
        Check(world.Players[0].Mine.ShaftDepth == 120 && world.Players[1].Mine.ShaftDepth == 105,
            "shared lift must not overwrite personal depth");
        InitialWorld.Validate(world);
        Console.WriteLine("PASS UDP traversal of 120 pre-cleared floors, shared lift, personal depths and lobby return");
    }
}
