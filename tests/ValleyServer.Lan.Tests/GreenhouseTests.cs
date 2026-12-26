using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;
using static RetailTests;

internal static class GreenhouseTests
{
    private static readonly Position Target = new(9, 18);

    private static WorldSnapshot Restored()
    {
        var world = FerryPassengerTests.Morning();
        var bag = Bag(world);
        return WithBag(world, bag with { Slots = bag.Slots.SetItem(9, new("seed-802", 1))
            .SetItem(10, new("seed-494", 1)) }) with
        {
            Players = world.Players.Select(p => p with
                { ResumeLocationId = "Farm", ResumePosition = new(30, 16) }).ToImmutableArray()
        };
    }

    private static byte[] Till(string map, long id, NetVersion clock) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false); w.Write(map);
        w.Root(clock, root =>
        {
            root.Fields(ClientMap.Supported[map].FieldCount, 19);
            root.Edit(NetEdit.Add, clock, key => { key.Write(9f); key.Write(18f); }, value =>
            {
                value.Write((byte)0);
                value.Write("StardewValley.TerrainFeatures.HoeDirt");
                value.Write(0); value.Write((short)0); value.Write(0); value.Write(false); value.Write(-1L);
            });
        });
    }, id);

    public static async Task Run()
    {
        Check(ClientMap.Supported.ContainsKey("Greenhouse"), "missing greenhouse");
        await using (var locked = await LobbySnapshot.OpenAsync(new Store(), LobbySnapshot.NewFarm()))
        {
            await using var lan = new LanFixture(locked);
            await lan.Join(1);
            var p = (await locked.InspectAsync()).OnlinePlayers.Single();
            Check((await locked.ExecuteAsync(new ChangePlayerLocation(p.SessionId, "Greenhouse",
                new(10, 19), 2, p.MovementEpoch))).Error == ErrorCode.MissingPrerequisite, "pantry not restored");
        }

        var ready = Restored();
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), ready);
        await using var pair = new LanFixture(engine);
        await pair.Join(1);
        await pair.Join(2);
        var player = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);
        var session = player.SessionId;
        Position outside = new(30, 17);
        var dirt = await engine.ApplyFarmToolAsync(session, player.MovementEpoch, outside, null);
        Check(dirt != null && !await engine.ApplyFarmInputAsync(session, player.MovementEpoch,
            outside, dirt.Version, "seed-802", 12), "outdoor cactus consumed");
        await pair.Expect(2, 6, LobbyProtocol.HostId, true); // outdoor till before the map change
        await Enter(pair, 1, "Greenhouse", 10, 18);
        await Enter(pair, 2, "Greenhouse", 10, 19);
        pair.Send(1, Till("Farm", 1, new(0, 70)));
        var input = Till("Greenhouse", 1, new(0, 71));
        pair.Send(1, input);
        pair.Send(1, input);
        await Until(async () => (await engine.InspectAsync()).World.Entities!.Soil.Length == 2);
        var seen = await pair.Expect(2, 6, LobbyProtocol.HostId, true);
        var read = NetReader.Frame(seen, 6, LobbyProtocol.HostId, out _);
        Check(!read.Boolean() && read.String(20) == "Greenhouse", $"wrong root for shared soil {Convert.ToHexString(seen.AsSpan(0, Math.Min(32, seen.Length)))}");
        var state = await engine.InspectAsync();
        long epoch = state.OnlinePlayers.Single(p => p.PlayerId == 1).MovementEpoch;
        var inner = state.World.Entities!.Soil.Single(t => t.LocationId == "Greenhouse");
        Check(inner.Position == Target && !inner.IsWet && inner.Crop == null, "indoor soil state");
        var day = state.World.Calendar.DayId;
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Rain, day, 0));
        Check(!(await engine.InspectAsync()).World.Entities!.Soil.Single(t => t.LocationId == "Greenhouse").IsWet,
            "rain entered greenhouse");
        var other = new Position(10, 17);
        Check(await engine.ApplyFarmToolAsync(session, epoch, other, null) is { IsWet: false }, "rain on new indoor soil");
        Check(await engine.ApplyFarmInputAsync(session, epoch, Target, 0, "retaining-soil", 12) &&
            await engine.ApplyFarmInputAsync(session, epoch, Target, 1, "seed-802", 12) &&
            await engine.ApplyFarmInputAsync(session, epoch, other, 0, "retaining-soil", 12) &&
            await engine.ApplyFarmInputAsync(session, epoch, other, 1, "seed-494", 12), "plant indoor crops");
        Check((await engine.ApplyFarmToolsAsync(session, epoch, [new(Target, 2), new(other, 2)], 12)).Length == 2,
            "indoor irrigation");
        var planted = (await engine.InspectAsync()).World;
        InitialWorld.Validate(planted);
        await using var saved = await LobbySnapshot.OpenAsync(new Store(), planted);
        var again = Guid.NewGuid();
        await saved.ExecuteAsync(new OpenSession(again));
        Check((await saved.ExecuteAsync(new JoinPlayer(again, 1))).Kind == ResultKind.Applied, "indoor rejoin");
        for (int i = 0; i < 12; i++)
        {
            await saved.DrainOutboundAsync(again);
            var result = await saved.BeginDayTransitionAsync(new(day + i));
            Check(result.Kind == ResultKind.Applied, $"day {i} {result}");
        }
        var summer = (await saved.InspectAsync()).World;
        Check(summer.Calendar.Season == 1 && summer.Entities!.Soil.Count(t =>
            t.LocationId == "Greenhouse" && t.Crop is { IsMature: true, IsWithered: false }) == 2,
            "spring-summer greenhouse crop loss");
        InitialWorld.Validate(summer);
        Console.WriteLine("PASS pantry access, indoor-only cactus, two-client greenhouse soil, rain and season isolation");
    }
}
