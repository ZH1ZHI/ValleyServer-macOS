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
        Swing();
        await Veins(farm);
    }

    private static void Swing()
    {
        var floor = MineSite.Floors[3];
        byte[] Frame(float x = 19, int delta = -1, int y = 7, uint version = 12, bool extra = false) =>
            LobbyProtocol.Frame(6, w =>
            {
                w.Write(false);
                w.Write(floor.LocationId);
                w.Root(new(3, 12), body =>
                {
                    body.Fields(66, 16, 45, 58);
                    body.Edit(NetEdit.Remove, default, k => { k.Write(x); k.Write(7f); });
                    body.Write(delta);
                    body.Edit(NetEdit.Add, new(3, version), k => { k.Write(19); k.Write(y); }, v => v.Write(false));
                    if (extra) body.Write(false);
                });
            }, 1);
        var frame = Frame();
        Check(MineVeinDelta.Read(frame, 1, floor) is { Tile.X: 19, Tile.Y: 7, Clock.Client: 12 }, "native swing");
        Check(MineVeinDelta.Read(frame, 2, floor) == null && MineVeinDelta.Read(frame, 1, MineSite.Second) == null &&
            MineVeinDelta.Read(Frame(x: 19.5f), 1, floor) == null && MineVeinDelta.Read(Frame(delta: -2), 1, floor) == null &&
            MineVeinDelta.Read(Frame(y: 8), 1, floor) == null && MineVeinDelta.Read(Frame(version: 13), 1, floor) == null &&
            MineVeinDelta.Read(Frame(extra: true), 1, floor) == null, "accepted mismatched pickaxe prediction");
        for (int i = 0; i < frame.Length; i++)
            Check(MineVeinDelta.Read(frame.AsSpan(0, i), 1, floor) == null, "short swing");
        Console.WriteLine("PASS single native stone removal and untrusted ladder prediction filtering");
    }

    private static async Task Veins(WorldSnapshot farm)
    {
        var site = MineSite.At("UndergroundMine119")!;
        var initial = farm with { Revision = 1, Players = farm.Players.Select(p => p with
            { ResumeLocationId = site.LocationId, ResumePosition = site.Target,
                Mine = p.Mine with { ShaftDepth = 119, Version = 1 } }).ToImmutableArray() };
        await using var e = await LobbySnapshot.OpenAsync(new Store(), initial);
        await using var lan = new LanFixture(e);
        await lan.Join(1, scenes: 2);
        await lan.Join(2, scenes: 2);
        var actor = (await e.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);
        var maps = (await e.GetActiveMapsAsync(actor.SessionId, 1))!;
        var ore = maps.Forage.Single(x => x.Vein != null && x.Reward.DefinitionId == "cc-386");
        Check(LobbyProtocol.VisibleForage(ore) &&
            LobbyProtocol.RefreshLocation(maps, site.LocationId, 0).AsSpan().IndexOf("BasicCoalNode0"u8) > 0, "invisible rocks");
        var tile = ore.Node.Position;
        string mine = $"!mine {tile.X} {tile.Y}";
        Check((await RetailTests.Order(lan, 1, mine)).Contains("pickaxe"), "no tool check");
        Check((await RetailTests.Order(lan, 1, "!pickaxe")).Contains("Issued"), "starter pickaxe");
        await lan.Expect(1, 0, LobbyProtocol.HostId, true); // inventory grant
        Check((await RetailTests.Order(lan, 1, "!pickaxe")).Contains("Already"), "issued twice");
        var bag = RetailTests.Bag((await e.InspectAsync()).World);
        var pick = bag.Slots.Single(x => x?.DefinitionId == "pickaxe")!;
        using var bytes = new MemoryStream();
        LobbyProtocol.WriteItem(new BinaryWriter(bytes), pick, default);
        var reader = new NetReader(bytes.ToArray());
        Check(LobbyProtocol.ReadHint(ref reader, default, out var hint) && hint == ItemHint.From(pick), "pickaxe identity");
        lan.Send(1, PlayerProtocolTests.Select(1, 85, 1, bag.Slots.IndexOf(pick)));
        await lan.Expect(1, 0, LobbyProtocol.HostId, true); // active slot confirmed
        var result = await RetailTests.Order(lan, 1, mine);
        Check(result.Contains("Mined"), "iridium vein " + result + " active=" + RetailTests.Bag((await e.InspectAsync()).World).ActiveSlot);
        var failed = await RetailTests.Order(lan, 1, mine);
        Check(failed.Contains("depleted"), "mine replay " + failed);
        var done = (await e.InspectAsync()).World;
        Check(done.Entities!.Drops.Single().Item == ore.Reward &&
            done.ItemFlows!.Count(f => f.RuleReference == "mine:starter-tool") == 1, "mine tool or ore duplicate");
        InitialWorld.Validate(done);
        Console.WriteLine("PASS UDP mine tools, iridium, coal, depletion and command replay");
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
        Check((await RetailTests.Order(lan, 1, "!sword")).Contains("Issued"), "missing starter sword");
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        Check((await RetailTests.Order(lan, 1, "!sword")).Contains("Already"), "duplicate sword");
        var bag = RetailTests.Bag((await e.InspectAsync()).World);
        var sword = bag.Slots.Single(s => s?.DefinitionId == "rusty-sword")!;
        using var data = new MemoryStream();
        LobbyProtocol.WriteItem(new BinaryWriter(data), sword, default);
        var r = new NetReader(data.ToArray());
        Check(LobbyProtocol.ReadHint(ref r, default, out var hint) && hint == ItemHint.From(sword), "sword slot hint");
        lan.Send(1, PlayerProtocolTests.Select(1, 90, 1, bag.Slots.IndexOf(sword)));
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        await Task.Delay(470);
        Check((await RetailTests.Order(lan, 1, "!attack")).Contains("2/6"), "sword impact");
        await Task.Delay(470);
        Check((await RetailTests.Order(lan, 1, "!attack")).Contains("Ladder"), "sword kill");
        var won = (await e.InspectAsync()).World;
        Check(site.Health(won) == 0 && won.Entities!.Drops.Single().Item == site.Reward(1) &&
            won.Players[0].Skills[SkillKind.Combat].Experience == site.Enemy!.Experience, "sword loot or xp");
        InitialWorld.Validate(won);
        Console.WriteLine("PASS shared armor damage, unique sword grant, final sword strike and one reward");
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
