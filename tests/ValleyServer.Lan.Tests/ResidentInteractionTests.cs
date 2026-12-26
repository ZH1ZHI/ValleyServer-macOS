using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ResidentInteractionTests
{
    // A single field 76 edit. An arbitrary proposed score can never be input
    // to the engine. A gift also needs a matching owner inventory change.
    private static byte[] Edit(int count = 1, int family = 0, int born = 5, int gifts = 0) =>
        LobbyProtocol.Frame(0, w =>
        {
            w.Write(1L);
            w.Root(new(5, 0), f =>
            {
                f.Fields(NetSchema.Farmer, 76);
                f.Write7BitEncodedInt(count);
                f.Write(false);
                f.Write("Pierre");
                new NetVersion((uint)born, 0).Write(f);
                f.Write((byte)0);
                f.Write("StardewValley.Friendship");
                f.Write(int.MaxValue);
                f.Write(0);
                f.Write(gifts);
                f.Write((short)0);
                f.Write(true);
                f.Write(family);
                f.Write(new byte[12]);
                f.Write((byte)0);
            });
        }, 1);

    private static void Directions()
    {
        var farm = LobbySnapshot.NewFarm();
        var rooms = farm.Locations.ToDictionary(l => l.Id);
        string[] names = ["海莉", "谢恩", "皮埃尔", "艾米丽", "山姆", "德米特里厄斯", "威利", "玛妮", "罗宾", "哈维", "克林特"];
        foreach (int day in new[] { 1, 2, 3, 7 })
        foreach (int time in new[] { 600, 900, 1550, 1600, 1700, 2240 })
        foreach (var kind in new[] { WeatherKind.Sunny, WeatherKind.Rain, WeatherKind.Storm, WeatherKind.Snow })
        {
            var date = new Calendar(1, 0, day, time);
            var weather = DailyConditions.Create(farm.WorldId, day);
            weather = weather with
            {
                Regions = weather.Regions.SetItem(WeatherRegion.Town, new(new(day, kind, 0), new(day + 1, WeatherKind.Sunny, 0)))
            };
            string Find(string name, bool zh = false) => LobbyProtocol.ResidentLocation(["!find", name], zh, date, weather, rooms);
            foreach (var (profile, name) in ResidentProfile.All.Zip(names))
            {
                var (room, npc) = rooms.Keys.SelectMany(id => ResidentSchedule.ResidentsAt(id, date, weather)
                    .Where(r => r.Name == profile.Name).Select(r => (id, r))).Single();
                string point = $"{room} {npc.X},{npc.Y}";
                var english = Find(profile.Name.ToLowerInvariant());
                var chinese = Find(name, true);
                Check(english.StartsWith(profile.Name + " · ") && chinese.StartsWith(name + " · ") &&
                    english.Contains(point) && chinese.Contains(point) && chinese.Contains("门外") &&
                    english.Contains("Outside") && english.Length < 256 && chinese.Length < 256, "resident lookup " + point);
            }
            Check(Find("Marnie").Contains("Counter closed today") == (day <= 2) &&
                Find("Robin").Contains("Counter closed today") == (day == 2) &&
                Find("Clint").Contains("09:00–16:00") && !Find("Shane").Contains("Counter") &&
                Find("Demetrius").Contains("Outside Mountain 12,26"), "counter ownership or front door");
        }
        rooms.Remove("SeedShop");
        Check(LobbyProtocol.ResidentLocation(["!find", "Pierre"], false, farm.Calendar, farm.Conditions, rooms)
            .Contains("unavailable"), "unavailable indoor map");
        Check(LobbyProtocol.ResidentLocation(["!find", "Robin"], false, farm.Calendar, null, rooms)
            .Contains("Waiting"), "no projected conditions");
        Console.WriteLine("PASS bilingual location queries match 11 residents, weather, shifts and counter hours");
    }

    public static async Task Run()
    {
        Directions();
        Check(LobbyProtocol.NearbyBirthdays(112).StartsWith("Haley", StringComparison.Ordinal) &&
            LobbyProtocol.NearbyBirthdays(112).Contains("+14d") &&
            LobbyProtocol.NearbyBirthdays(138).StartsWith("Pierre Today", StringComparison.Ordinal),
            "upcoming birthdays wrap to the next spring");
        var pierre = ResidentProfile.Find("Pierre")!;
        Check(ResidentProfile.All.Length == 11 && ResidentProfile.Find("Unknown") == null &&
            ResidentProfile.All.DistinctBy(v => v.Name).Count() == 11, "indoor birthdays");
        Check(pierre.ClientPoints(12) == 300 && pierre.ClientPoints(100) == 2500 &&
            ResidentProfile.Find("Haley")!.ClientPoints(100) == 2000, "heart display and dating limit");
        Check(pierre.IsBirthday(new(2, 0, 26, 1800)) && !pierre.IsBirthday(new(2, 3, 26, 1800)) &&
            !pierre.IsBirthday(new(1, 0, 25, 1000)), "birthday repeats annually");
        Check(pierre.GiftPoints(new("turnip", 1), false) == 15 &&
            pierre.GiftPoints(new("turnip", 3, ItemQuality.Gold), true) == 34 &&
            pierre.GiftPoints(new("wood", 2), true) == 20 &&
            ResidentProfile.Find("Robin")!.GiftPoints(new("cc-636", 1, ItemQuality.Iridium), false) == 23,
            "held gift type and quality");
        Console.WriteLine("PASS resident calendar, gift quality, preferred items and client heart scale");
        var valid = Edit();
        Check(FarmerDelta.Read(valid, 1)?.Resident is { Name: "Pierre", Insert: true, GiftDay: null },
            "greeting proposal");
        foreach (var bad in new[] { Edit(count: 2), Edit(family: 1), Edit(born: 6), Edit(gifts: 1) })
            Check(FarmerDelta.Read(bad, 1) == null, "invalid friendship edit");
        for (int i = 0; i < valid.Length; i++)
            Check(FarmerDelta.Read(valid.AsSpan(0, i), 1) == null, "partial friendship edit");
        Console.WriteLine("PASS bounded resident dictionary, dates, creation clocks and unsupported edits");

        var world = LobbySnapshot.NewFarm();
        await using var e = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        async Task<Guid> Join(long id)
        {
            var session = Guid.NewGuid();
            await e.ExecuteAsync(new OpenSession(session));
            Check((await e.ExecuteAsync(new JoinPlayer(session, id))).Kind == ResultKind.Applied, "join");
            return session;
        }
        async Task<PrivatePlayerState> State(Guid session, long id) =>
            (await e.GetPrivatePlayerStateAsync(session, id))!;
        async Task<long> Epoch(Guid session) =>
            (await e.InspectAsync()).OnlinePlayers.Single(p => p.SessionId == session).MovementEpoch;
        async Task<InteractWithResident> Visit(Guid session, bool far = false)
        {
            var snapshot = (await e.InspectAsync()).World;
            var npc = ResidentSchedule.ResidentAt("SeedShop", snapshot.Calendar, snapshot.Conditions)!;
            Position tile = new(npc.X + (far ? 4 : 1), npc.Y);
            var result = await e.ExecuteAsync(new ChangePlayerLocation(session, "SeedShop", tile, 3, await Epoch(session)));
            Check(result.Kind == ResultKind.Applied, $"visit: {result}");
            return new(session, npc.Name, await Epoch(session), snapshot.Calendar.DayId);
        }
        async Task<InteractWithResident> Gift(InteractWithResident request, long id)
        {
            var bag = (await State(request.SessionId, id)).Backpack;
            if (bag.ActiveSlot != 0)
                await e.ExecuteAsync(new SelectActiveItem(request.SessionId, 0, bag.Version));
            return request with { GiftSlot = 0, BackpackVersion = (await State(request.SessionId, id)).Backpack.Version };
        }
        async Task Tomorrow()
        {
            long day = (await e.InspectAsync()).World.Calendar.DayId;
            // Consume each day's messages as the LAN adapter does.
            foreach (var player in (await e.InspectAsync()).OnlinePlayers)
                await e.DrainOutboundAsync(player.SessionId);
            var result = await e.BeginDayTransitionAsync(new(day));
            Check(result.Kind == ResultKind.Applied, $"resident day transition: {result}");
        }

        Guid a = await Join(1);
        Check((await e.ExecuteAsync(new InteractWithResident(a, "Pierre", await Epoch(a), 1))).Error == ErrorCode.OutOfReach,
            "cross-map conversation");
        Check((await e.ExecuteAsync(await Visit(a, true))).Error == ErrorCode.OutOfReach, "distant villager");
        var talk = await Visit(a);
        Check((await e.ExecuteAsync(talk with { Name = "Willy" })).Error == ErrorCode.OutOfReach, "wrong resident");
        Check((await e.ExecuteAsync(talk)).Kind == ResultKind.Applied &&
            (await e.ExecuteAsync(talk)).Kind == ResultKind.NoChange, "one dialogue credit per day");
        Guid b = await Join(2);
        Check((await e.DrainOutboundAsync(b)).Any(m => m.Payload is JoinBaseline { World.Bonds.IsEmpty: true }),
            "private resident history on late join");
        var gift = await Gift(talk, 1);
        Check((await e.ExecuteAsync(gift with { GiftSlot = 1 })).Error == ErrorCode.InvalidSlot, "unheld gift");
        Check((await e.ExecuteAsync(gift with { BackpackVersion = gift.BackpackVersion + 1 })).Error == ErrorCode.StaleInventory,
            "stale held item");
        var attempts = await Task.WhenAll(e.ExecuteAsync(gift), e.ExecuteAsync(gift));
        Check(attempts.Count(r => r.Kind == ResultKind.Applied) == 1 &&
            attempts.Count(r => r.Error == ErrorCode.PurchaseLimit) == 1, "duplicate gift");
        Check((await State(a, 1)) is { Friendships: [{ Points: 12, Talked: true, Gifted: true, GiftsThisWeek: 1 }] } owner &&
            owner.Backpack.Slots[0]?.Quantity == 9 && (await State(b, 2)).Friendships.IsEmpty &&
            !(await e.DrainOutboundAsync(b)).Any(m => m.Payload is EventUpdate { Event.Payload: FriendshipChanged or GiftGiven or NpcDialogueOutcomeApplied }),
            "private score and cost");
        var other = await Visit(b);
        Check((await e.ExecuteAsync(await Gift(other, 2))).Kind == ResultKind.Applied &&
            (await State(b, 2)).Friendships is [{ Points: 10, Talked: false, Gifted: true }],
            "independent second player gift before dialogue");
        Console.WriteLine("PASS scheduled NPC reach, per-player dialogue, duplicate gifts, held cost and peer privacy");

        await Tomorrow();
        Check((await State(a, 1)).Friendships is [{ Points: 12, Talked: false, Gifted: false, GiftsThisWeek: 1 }],
            "daily reset retained weekly state");
        var second = await Visit(a);
        Check((await e.ExecuteAsync(second with { ExpectedDay = 1 })).Error == ErrorCode.StaleUpdate, "stale day");
        Check((await e.ExecuteAsync(second)).Kind == ResultKind.Applied &&
            (await e.ExecuteAsync(await Gift(second, 1))).Kind == ResultKind.Applied, "new day's allowance");
        await Tomorrow();
        Check((await e.ExecuteAsync(await Gift(await Visit(a), 1))).Error == ErrorCode.PurchaseLimit &&
            (await State(a, 1)).Backpack.Slots[0]?.Quantity == 8, "weekly gift limit");
        while ((await State(a, 1)).DayId < 8) await Tomorrow();
        Check((await State(a, 1)).Friendships is [{ Points: 24, GiftsThisWeek: 0, LastGiftDay: 2 }] &&
            (await e.ExecuteAsync(await Gift(await Visit(a), 1))).Kind == ResultKind.Applied &&
            (await State(a, 1)).Backpack.Slots[0]?.Quantity == 7, "weekly reset");
        Console.WriteLine("PASS daily dialogue and gift rollover, stale-day rejection, weekly cap and next week");
        while ((await State(a, 1)).DayId < 24) await Tomorrow();
        foreach (int day in new[] { 24, 25, 26 })
        {
            var next = await Gift(await Visit(a), 1);
            Check((await e.ExecuteAsync(next)).Kind == ResultKind.Applied &&
                (await e.ExecuteAsync(next)).Error == ErrorCode.PurchaseLimit, $"single gift on day {day}");
            await Tomorrow();
        }
        Check((await e.ExecuteAsync(await Gift(await Visit(a), 1))).Error == ErrorCode.PurchaseLimit &&
            (await State(a, 1)) is { Friendships: [{ Points: 74, GiftsThisWeek: 2, LastGiftDay: 26 }] } week &&
            week.Backpack.Slots[0]?.Quantity == 4, "one birthday exception without reopening the week");
        Console.WriteLine("PASS birthday after two gifts, same-day replay and next-day weekly limit");
    }
}
