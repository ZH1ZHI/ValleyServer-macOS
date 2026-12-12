using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class UnavailableTravelTests
{
    public static async Task Run()
    {
        var world = LobbySnapshot.NewFarm();
        world = world with
        {
            Locations = world.Locations.RemoveAll(l => l.Id == "Beach"),
            Entities = world.Entities! with { Resources = world.Entities.Resources.RemoveAll(r => r.LocationId == "Beach") }
        };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, WorldProtocolTests.Warp(1, "Town", 44, 57, 36));
        await lan.Expect(1, 3);
        var before = (await engine.InspectAsync()).OnlinePlayers.Single(x => x.PlayerId == 1);
        uint lastTick = 0;
        foreach (var destination in new[] { "UnopenedInterior", "Beach" })
        {
            lan.Send(1, WorldProtocolTests.Warp(1, destination, 5, 4, 36));
            var reload = await lan.Expect(1, 3, skipOthers: true);
            var r = NetReader.Frame(reload, 3, 0, out _);
            Check(r.Boolean() && r.Byte() == 1 && r.Byte() == 2, "invalid map root");
            uint tick = r.UInt32();
            Check(tick > lastTick && r.UInt32() == 0 && r.Byte() == 0 &&
                r.String(64) == "StardewValley.Locations.Town", "rejected warp must restore the previous map");
            lastTick = tick;
            await lan.Expect(1, 10, LobbyProtocol.HostId, true);
            var after = (await engine.InspectAsync()).OnlinePlayers;
            var traveler = after.Single(x => x.PlayerId == 1);
            Check(after.Length == 2 && traveler.SessionId == before.SessionId && traveler.Position == before.Position &&
                  traveler.LocationId == "Town" && traveler.MovementEpoch == before.MovementEpoch,
                "unavailable destination dropped a player or changed the authoritative position");
        }
        lan.Send(1, WorldProtocolTests.Warp(1, "BusStop", 41, 24, 36));
        await lan.Expect(1, 3, skipOthers: true);
        Check((await engine.InspectAsync()).OnlinePlayers.Single(x => x.PlayerId == 1).LocationId == "BusStop",
            "supported warp must still work");
        Console.WriteLine("PASS unsupported door and absent old-world map preserve session, partner, location and onward travel");
    }
}
