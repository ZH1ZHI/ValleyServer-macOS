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
        var ranch = ResidentSchedule.ResidentsAt("AnimalShop", new(1, 0, 3, 900), weather);
        var keeper = ranch.Single(r => r.Name == "Marnie");
        Check(ranch.Length == 2 && known.Add(keeper.Key) && keeper.Female &&
            ResidentSchedule.NameOf(keeper.Key) == "Marnie", "ranch roster");
        var shop = ResidentSchedule.ResidentsAt("ScienceHouse", new(1, 0, 3, 900), weather);
        var robin = shop.Single(r => r.Name == "Robin");
        Check(shop.Length == 2 && known.Add(robin.Key) && robin.Female &&
            ResidentSchedule.NameOf(robin.Key) == "Robin" && known.Count == 11 &&
            ResidentSchedule.NameOf(Guid.Empty) == null, "resident roster");
        foreach (int day in Enumerable.Range(1, 14))
            foreach (int hour in new[] { 850, 900, 1550, 1600, 1650, 1700 })
            {
                var pair = ResidentSchedule.ResidentsAt("AnimalShop", new(1, 0, day, hour), weather);
                var vendor = pair.Single(n => n.Key == keeper.Key);
                bool open = hour is >= 900 and < 1600 && day % 7 is not (1 or 2);
                Check(pair.Single(n => n.Name == "Shane").Key == ranch.Single(n => n.Name == "Shane").Key &&
                    (vendor.X, vendor.Y) == (open ? (12, 14) : (16, 17)), "ranch roster or opening hours");
                var workers = ResidentSchedule.ResidentsAt("ScienceHouse", new(1, 0, day, hour), weather);
                var carpenter = workers.Single(n => n.Key == robin.Key);
                bool selling = hour is >= 900 and < 1700 && day % 7 != 2;
                Check(workers.Single(n => n.Name == "Demetrius").Key == shop.Single(n => n.Name == "Demetrius").Key &&
                    (carpenter.X, carpenter.Y) == (selling ? (8, 18) : (12, 21)), "carpenter hours or Tuesday closure");
            }
        Console.WriteLine("PASS daily, work-hour and regional weather routes for eleven stable resident IDs");
    }

    private static void CheckPosition(byte[] frame, uint tick, int x, int y = 17, string npc = "Pierre",
        string scene = "SeedShop")
    {
        var r = NetReader.Frame(frame, 6, LobbyProtocol.HostId, out _);
        Check(!r.Boolean() && r.String(32) == scene && r.Root(ClientMap.Supported[scene].FieldCount, out var version).Has(20) &&
            version == new NetVersion(tick, 0), "wrong owner, room, or NPC revision");
        Check(NetDictionary.Single(ref r, out var change) && change == NetEdit.Update &&
            ResidentSchedule.NameOf(new Guid(r.Take(16))) == npc && r.Version() == default, "changed resident");
        var entry = r.Block();
        Check(!entry.Boolean(), "replaced existing NPC");
        var actor = entry.Block();
        Check(actor.Fields(55).Has(1) && actor.Fields(NetSchema.Position).Has(0) &&
            actor.Single() == x * 64 && actor.Single() == y * 64 && actor.End && entry.End && r.End,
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

    private static async Task Ranch()
    {
        // Both actors move on the same 9am update. A cached scene may need
        // both edits at once, with distinct ticks on the same location root.
        var market = CartTests.Market(3, 850);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), market);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (int id in new[] { 1, 2 })
        {
            lan.Send(id, WorldProtocolTests.Warp(id, "AnimalShop", 12, 16, 36));
            await lan.Expect(id, 3, skipOthers: true);
        }
        lan.Send(2, WorldProtocolTests.Warp(2, "Forest", 90, 16, 36));
        await lan.Expect(2, 3, skipOthers: true);
        await engine.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        async Task Open(int id)
        {
            CheckPosition(await lan.Expect(id, 6, -2, true), 1, 12, 17, "Shane", "AnimalShop");
            CheckPosition(await lan.Expect(id, 6, -2, true), 2, 12, 14, "Marnie", "AnimalShop");
        }
        await Open(1);
        lan.Send(2, WorldProtocolTests.Warp(2, "AnimalShop", 12, 16, 32));
        await Open(2);
        Console.WriteLine("PASS ranch keeper opens behind the counter for present and returning players");
    }

    public static async Task Run()
    {
        Routes();
        await Ranch();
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
