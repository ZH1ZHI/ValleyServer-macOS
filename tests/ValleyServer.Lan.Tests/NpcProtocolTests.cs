using ValleyServer.Standalone;
using ValleyServer.Lan;
using static TestClients;

internal static class NpcProtocolTests
{
    private static byte[] Characters(string location)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        LobbyProtocol.WriteSceneNpcs(writer, location, new(1, 0, 1, 900), DailyConditions.Create(Guid.Empty, 1));
        return bytes.ToArray();
    }

    private static void Routes()
    {
        var weather = DailyConditions.Create(Guid.Empty, 1);
        DailyConditions Set(WeatherRegion region, WeatherKind kind)
        {
            var set = weather.Regions[region];
            return weather with { Regions = weather.Regions.SetItem(region, set with
                { Today = set.Today with { Kind = kind } }) };
        }
        var known = new HashSet<Guid>();
        foreach (var map in ClientMap.Supported.Values)
        {
            var date = new Calendar(1, 0, 1, 850);
            var home = ResidentSchedule.ResidentAt(map.Id, date, weather);
            if (home == null) continue;
            Check(known.Add(home.Key) && ResidentSchedule.NameOf(home.Key) == home.Name, "duplicate resident");
            var sunny = Set(map.Region, WeatherKind.Sunny);
            var wet = Set(map.Region, WeatherKind.Rain);
            StationaryCharacter At(Calendar day, DailyConditions local) =>
                ResidentSchedule.ResidentAt(map.Id, day, local)!;
            var dawn = At(date, sunny);
            var work = At(date with { TimeOfDay = 900 }, sunny);
            var dusk = At(date with { TimeOfDay = 1700 }, sunny);
            var tomorrow = At(new(1, 0, 2, 850), sunny);
            Check(dawn != work && dusk != work && dawn != tomorrow && dawn != At(date, wet) &&
                At(date, wet) == At(date, Set(map.Region, WeatherKind.Storm)) &&
                work == At(date with { TimeOfDay = 1650 }, wet), "schedule boundaries " + map.Id);
            foreach (var resident in new[] { dawn, work, dusk, tomorrow, At(date, wet) })
                Check(home.Key == resident.Key && home.Name == resident.Name &&
                    map.Contains(new(resident.X, resident.Y)), "bad scheduled resident " + map.Id);
        }
        Check(known.Count == 9 && ResidentSchedule.NameOf(Guid.Empty) == null, "resident roster");
        Console.WriteLine("PASS daily, work-hour and regional weather routes for nine stable resident IDs");
    }

    private static void CheckPosition(byte[] frame, uint tick, int x)
    {
        var r = NetReader.Frame(frame, 6, LobbyProtocol.HostId, out _);
        Check(!r.Boolean() && r.String(32) == "SeedShop" && r.Root(46, out var version).Has(20) &&
            version == new NetVersion(tick, 0), "wrong owner, room, or NPC revision");
        Check(NetDictionary.Single(ref r, out var change) && change == NetEdit.Update &&
            ResidentSchedule.NameOf(new Guid(r.Take(16))) == "Pierre" && r.Version() == default, "changed resident");
        var entry = r.Block();
        Check(!entry.Boolean(), "replaced existing NPC");
        var actor = entry.Block();
        Check(actor.Fields(55).Has(1) && actor.Fields(NetSchema.Position).Has(0) &&
            actor.Single() == x * 64 && actor.Single() == 17 * 64 && actor.End && entry.End && r.End,
            "wrong scheduled tile");
    }

    private static async Task Synchronize()
    {
        var world = LobbySnapshot.NewFarm();
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Town, WeatherKind.Sunny, 1, 0));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (int id in new[] { 1, 2 })
        {
            lan.Send(id, WorldProtocolTests.Warp(id, "SeedShop", 4, 19, 36));
            await lan.Expect(id, 3, skipOthers: true);
        }
        async Task Weather(WeatherKind kind)
        {
            long current = (await engine.InspectAsync()).World.Conditions.Regions[WeatherRegion.Town].Today.Version;
            Check((await engine.SetLocationWeatherAsync(new(WeatherRegion.Town, kind, 1, current))).Kind ==
                ResultKind.Applied, "change today's weather");
        }
        await Weather(WeatherKind.Rain);
        foreach (int id in new[] { 1, 2 }) CheckPosition(await lan.Expect(id, 6, -2, true), 1, 5);
        lan.Send(2, WorldProtocolTests.Warp(2, "Town", 43, 57, 36));
        await lan.Expect(2, 3, skipOthers: true);
        await Weather(WeatherKind.Sunny);
        CheckPosition(await lan.Expect(1, 6, -2, true), 2, 3);
        // Returning to a cached root must deliver the missed edit without replacing its collection.
        lan.Send(2, WorldProtocolTests.Warp(2, "SeedShop", 5, 19, 32));
        CheckPosition(await lan.Expect(2, 6, -2, true), 2, 3);
        Console.WriteLine("PASS two LAN viewers receive regional NPC moves and cached-room catch-up");
    }

    public static async Task Run()
    {
        Routes();
        await Synchronize();
        Check(Characters("Farm").SequenceEqual(new byte[4]), "shopkeeper leaked outside store");
        var shop = Characters("SeedShop");
        Check(shop.SequenceEqual(Characters("SeedShop")), "unstable NPC identity");
        using var r = new BinaryReader(new MemoryStream(shop));
        Check(r.ReadInt32() == 1, "missing shop NPC");
        Check(new Guid(r.ReadBytes(16)) != Guid.Empty && r.ReadByte() == 0, "shopkeeper collection ID");
        Check(r.ReadByte() == 0 && r.ReadString() == "StardewValley.NPC", "shopkeeper type");
        Check(r.ReadByte() == 0 && r.ReadString() == "StardewValley.AnimatedSprite" &&
              r.ReadBoolean() && r.ReadString() == @"Characters\Pierre", "client sprite reference");
        Check(r.ReadInt32() == 16 && r.ReadInt32() == 32 && r.ReadSingle() == 4 * 64 &&
              r.ReadSingle() == 17 * 64 && !r.ReadBoolean() && r.ReadInt32() == 2, "shopkeeper at counter");
        Console.WriteLine("PASS single stable shopkeeper and counter position");
    }
}
