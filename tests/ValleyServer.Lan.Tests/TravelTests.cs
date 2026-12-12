using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class TravelTests
{
    private static void CheckActive(byte[] frame, ClientMap map)
    {
        var r = NetReader.Frame(frame, 3, 0, out _);
        Check(r.Boolean() && r.Byte() == 1 && r.Int64() == 2 && r.Int16() == 0 &&
            r.String(64) == map.Type && r.Boolean() && r.String(64) == @"Maps\" + (map.Asset ?? map.Id) &&
            !r.Boolean() && r.Boolean() && r.String(32) == map.Id && r.Valid, "wrong active location " + map.Id);
    }

    public static async Task Run()
    {
        var world = LobbySnapshot.NewFarm();
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        var actor = (await engine.InspectAsync()).OnlinePlayers.Single();
        var entry = (await engine.GetActiveMapsAsync(actor.SessionId, 1))!;
        var scenes = ClientMap.Supported;
        Check(entry.Locations.Length == 2 && entry.StaticLocations.Length == 9, "static scene scope");
        foreach (var (name, map) in scenes)
        {
            var routes = Travel.From(name, entry);
            Check(routes.Length != 0 && routes.DistinctBy(p => (p.X, p.Y)).Count() == routes.Length, "ambiguous exit");
            foreach (var link in routes)
            {
                var dest = scenes[link.Destination];
                Check(dest.Contains(new(link.ToX, link.ToY + 0.25)) &&
                    link.X >= -1 && link.X <= map.Width && link.Y >= -1 && link.Y <= map.Height, "out-of-range exit");
                if (name == "Cabin") continue; // entered through the building
                Check(Travel.From(dest.Id, entry).Any(reverse => reverse.Destination == name), "one-way " + dest.Id);
            }
            Check(WarpRequest.Read(WorldProtocolTests.Warp(1, name, map.Width, 0, 32), 1) == null &&
                  WarpRequest.Read(WorldProtocolTests.Warp(1, name, 0, map.Height, 32), 1) == null, "bounds");
        }
        var old = entry with { StaticLocations = InitialWorld.Create().Locations };
        Check(Travel.From("Farm", old).Length == 0, "exit to a missing location in a previous world");
        Check(WarpRequest.Read(WorldProtocolTests.Warp(1, "../Town", 1, 1, 36), 1) == null &&
              WarpRequest.Read(WorldProtocolTests.Warp(1, "busStop", 1, 1, 36), 1) == null, "noncanonical location");
        Console.WriteLine("PASS static travel graph, return paths, legacy maps, canonical IDs and client map bounds");

        string current = "Farm";
        uint weather = 0;
        foreach (string next in new[] { "BusStop", "Town", "Beach", "Town", "Mountain", "Railroad",
                                        "Mountain", "Backwoods", "Farm", "Forest", "Town", "BusStop", "Farm" })
        {
            var link = Travel.From(current, entry).First(l => l.Destination == next);
            lan.Send(1, WorldProtocolTests.Warp(1, next, link.ToX, link.ToY, (byte)(next == "Farm" ? 32 : 36)));
            if (next != "Farm") CheckActive(await lan.Expect(1, 3), scenes[next]);
            if (scenes[next].Region != scenes[current].Region)
                WorldProtocolTests.CheckWeather(await lan.Expect(1, 12), ++weather, world.Conditions.Regions[scenes[next].Region]);
            await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single() is var player &&
                player.LocationId == next && player.Position == new Position(link.ToX, link.ToY + 0.25));
            current = next;
        }
        Check((await engine.InspectAsync()).OnlinePlayers.Single().MovementEpoch == 13,
            "travel did not advance the epoch for each map");
        Console.WriteLine("PASS thirteen UDP warps, map activation, region changes and farm return");
    }
}
