using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;
using static RetailTests;

internal static class AnglingTests
{
    private static RodDelta? Decode(ReadOnlySpan<byte> body)
    {
        var r = new NetReader(body);
        return r.Byte() == 30 ? RodDelta.Read(ref r, 9) : null;
    }

    private static void Wire()
    {
        // Field edits produced by the optional stock client test. No complete
        // Farmer or game asset is needed to check bounds and event framing.
        var landing = Convert.FromHexString("1E0000200003050000C0430000004401");
        var pull = Convert.FromHexString("1E0000800001000000001C00000006284F2931343510000000010000001E000000000000000001000000");
        Check(Decode(landing) is { Tile: { X: 6, Y: 8 }, Slot: 9 } &&
            Decode(pull) is { Species: 145, Done: false } &&
            Decode(Convert.FromHexString("1E0000000201000000")) is { Start: true } &&
            Decode(Convert.FromHexString("1E0000002001000000")) is { Reeling: true } &&
            Decode(Convert.FromHexString("1E00000001010000000001")) is { Done: true },
            "unknown rod event");
        foreach (var bytes in new[] { landing, pull })
        {
            for (int i = 0; i < bytes.Length; i++)
                Check(Decode(bytes.AsSpan(0, i)) == null, $"short rod at {i}");
            Check(Decode([.. bytes, 0]) == null, "trailing rod edit");
        }
        foreach (var (index, value) in new[] { (5, 2), (20, 48), (21, 0), (25, 3), (29, 100), (35, 1), (38, 2) })
        {
            var invalid = pull.ToArray();
            invalid[index] = (byte)value;
            Check(Decode(invalid) == null, "invalid pull at " + index);
        }
        Check(Decode(Convert.FromHexString("1E0000200003050000C07F0000004401")) == null,
            "non-finite bobber");
        Console.WriteLine("PASS pole events, truncation, single catch, difficulty, species and pond checks");
    }

    private static void Habitat()
    {
        bool Open(int n, string map, int season, int time, WeatherKind kind = WeatherKind.Sunny) =>
            FishSpecies.ByNumber[n].Available(map, season, time, kind);
        Check(!Open(145, "Town", 0, 1130, WeatherKind.Rain) && Open(145, "Town", 1, 1850) &&
            !Open(145, "Town", 0, 1900) && !Open(145, "Town", 2, 1100) &&
            !Open(150, "Beach", 1, 1030) && Open(150, "Beach", 1, 1030, WeatherKind.Storm) &&
            !Open(148, "Beach", 0, 1550, WeatherKind.Rain) && Open(148, "Beach", 0, 1600, WeatherKind.Rain) &&
            Open(128, "Beach", 1, 1200) && !Open(128, "Beach", 1, 1600) && !Open(128, "Mountain", 1, 1200) &&
            !Open(698, "Mountain", 0, 1200) && Open(698, "Mountain", 1, 1200), "fishing windows");
        Check(!FishingGround.IsWater("Farm", new(38, 39)) && !FishingGround.IsWater("Beach", new(38, 38.5))
            && !FishingGround.IsWater("Town", new(double.NaN, 105)), "water bounds");
        Console.WriteLine("PASS species, habitat, time, weather, season and water restrictions");
    }

    private static void Records()
    {
        static byte[] First(string timer = "131", int count = 1, int size = 6, uint version = 4) =>
            LobbyProtocol.Frame(0, w =>
            {
                w.Write(1L);
                w.Root(new(4, 0), b =>
                {
                    b.Fields(NetSchema.Farmer, 89, 124);
                    b.Edit(NetEdit.Add, new(4, 0), key => key.Write("fishCaught_" + timer), val => val.Write(4));
                    b.Edit(NetEdit.Add, new(version, 0), key => key.Write("(O)131"), val =>
                    {
                        val.Write(2); val.Write(count); val.Write(size);
                    });
                });
            }, 1);
        var data = First();
        var predicted = FarmerDelta.Read(data, 1);
        Check(predicted is { CheckState: true, FishRecord: { Number: 131, Edit: NetEdit.Add }, Items: null }
            && FarmerDelta.Read(First("132"), 1) == null && FarmerDelta.Read(First(count: 8), 1) == null
            && FarmerDelta.Read(First(size: -1), 1) == null && FarmerDelta.Read(First(version: 5), 1) == null,
            "unbounded or unrelated record");
        for (int i = 0; i < data.Length; i++)
            Check(FarmerDelta.Read(data.AsSpan(0, i), 1) == null, $"truncated first catch {i}");
        var book = new FishBook();
        var add = predicted!.FishRecord!;
        Check(book.Observe(add) && !book.Observe(add) && book.Observe(add with { Edit = NetEdit.Update }) &&
            !book.Observe(add with { Edit = NetEdit.Update, Creation = new(3, 0) }), "record key generation");
        Console.WriteLine("PASS personal fish record creation, dialogue key, bounded edits and replay rejection");
    }

    public static async Task Run()
    {
        Wire();
        Habitat();
        Records();
        var fresh = Farm(1000);
        // Leave just one free slot after the purchase. The ordinary farm
        // journey makes this space by depositing a sign in the starter chest.
        var starter = Bag(fresh);
        fresh = fresh with { Entities = fresh.Entities! with
        {
            Inventories = fresh.Entities.Inventories.Replace(starter, starter with { Slots = starter.Slots.SetItem(10, null) })
        } };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), fresh);
        var session = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(session));
        Check((await engine.ExecuteAsync(new JoinPlayer(session, 1))).Kind == ResultKind.Applied, "join angler");
        async Task<OnlinePlayer> Actor() => (await engine.InspectAsync()).OnlinePlayers.Single();
        async Task<WorldSnapshot> World() => (await engine.InspectAsync()).World;
        async Task<long> Warp(string scene, Position at)
        {
            var step = new ChangePlayerLocation(session, scene, at, 2, (await Actor()).MovementEpoch);
            Check((await engine.ExecuteAsync(step)).Kind == ResultKind.Applied, "entry " + scene);
            return (await Actor()).MovementEpoch;
        }
        long shop = await Warp("FishShop", new(4, 6));
        var order = new RetailOrder(session, "fishing-rod", false, 1, ItemQuality.Normal, [new(9, 1)],
            Bag(fresh).Version, shop);
        Check((await engine.ExecuteAsync(order with { ItemId = "bait" })).Error == ErrorCode.SkillLevelTooLow &&
            (await engine.ExecuteAsync(order with { Slots = [new(0, 1)] })).Error == ErrorCode.IncompatibleStack &&
            (await engine.ExecuteAsync(order with { Quantity = 2 })).Error == ErrorCode.PurchaseLimit &&
            (await World()).Wallet == fresh.Wallet, "invalid pole order or bait purchase");
        Check((await engine.ExecuteAsync(order)).Kind == ResultKind.Applied, "pole purchase");
        var bought = await World();
        var bag = Bag(bought);
        Check(bought.Wallet.Balance(1) == 500 && bag.Slots[9] is { DefinitionId: "fishing-rod", Instance: { } pole }
            && pole.Id != Guid.Empty && pole.Durability == 100 && bought.ItemFlows!.Single().Change.After == bag.Slots[9]
            && (await engine.ExecuteAsync(order with { ExpectedBackpackVersion = bag.Version, Slots = [new(11, 1)] }))
                .Error == ErrorCode.PurchaseLimit, "pole instance or repeated purchase");
        InitialWorld.Validate(bought);
        Console.WriteLine("PASS level zero Bamboo Pole, 500g, daily stock, unique instance and durable receipt");
        long beach = await Warp("Beach", new(38, 36));
        foreach (bool team in new[] { false, true })
            Check((await engine.ExecuteAsync(new UseTaskBoard(session, beach, (await World()).Calendar.DayId, team,
                ObjectiveKind.Fishing, TaskAction.Take, bag.Version, 12))).Kind == ResultKind.Applied, "fishing tasks");
        var tile = new Position(38, 39);
        Check(await engine.CastRodAsync(session, beach, 9, bag.Version, tile) == null, "unselected pole");
        Check((await engine.ExecuteAsync(new SelectActiveItem(session, 9, bag.Version))).Kind == ResultKind.Applied,
            "select pole");
        long version = Bag(await World()).Version;
        Task<Guid?> Cast(Position at) => engine.CastRodAsync(session, beach, 9, version, at);
        Check(await Cast(new(38, 35)) == null && await Cast(new(18, 39)) == null &&
            await engine.CastRodAsync(session, beach - 1, 9, version, tile) == null &&
            await engine.CastRodAsync(session, beach, 9, version - 1, tile) == null, "invalid cast");
        Guid cast = await Cast(tile) ?? throw new Exception("cast failed");
        Task<bool> Land(int number = 131, int visible = 12) => engine.LandFishAsync(session, beach, cast, number, visible, 12);
        Check(await Cast(tile) == null && !await Land(), "overlapping or premature catch");
        await engine.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Check(!await Land(130) && !await Land(145) && !await Land(999) && !await Land(131, 10) &&
            !await engine.LandFishAsync(session, beach, cast, 131, 12, 100) &&
            !await engine.LandFishAsync(Guid.NewGuid(), beach, cast, 131, 12) &&
            !await engine.LandFishAsync(session, beach - 1, cast, 131, 12) &&
            (await World()).ItemFlows!.Count == 1, "unavailable species, wrong owner or full backpack");
        var race = await Task.WhenAll(Land(), Land());
        var landed = await World();
        var before = Bag(landed);
        Check(race.Count(ok => ok) == 1 && before.Slots[9] == bag.Slots[9] &&
            before.Slots.Count(i => i == new ItemStack("cc-131", 1)) == 1 &&
            landed.Players.Single(p => p.Id == 1).Skills[SkillKind.Fishing].Experience == 5 &&
            landed.ItemFlows!.Count == 2 && landed.ItemFlows.Last().RuleReference == $"fish:{cast:N}" &&
            landed.Wallet == bought.Wallet && (await Actor()).Fishing == null, "duplicate catch, wear or award");
        InitialWorld.Validate(landed);
        var owner = await engine.GetPrivatePlayerStateAsync(session, 1);
        Check(owner?.Caught["cc-131"] is { Count: 1, BestFishSize: 12 } &&
            await engine.GetPrivatePlayerStateAsync(session, 2) == null, "record leaked or wrong length");
        Console.WriteLine("PASS one seasonal catch under replay, correct authority, timing, owner, XP and flow");
        version = before.Version;
        cast = await Cast(tile) ?? throw new Exception("next cast failed");
        await engine.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Check(await engine.LandFishAsync(session, beach, cast, 131, 12, 3) &&
            (await engine.GetPrivatePlayerStateAsync(session, 1))?.Caught["cc-131"] is { Count: 2, BestFishSize: 12 },
            "a shorter catch overwrote the best record");
        Check((await engine.GetTaskBoardAsync(session, false))!.Entries.Single(q => q.Kind == ObjectiveKind.Fishing)
                is { Stage: QuestStage.Completed, Count: 2 } &&
            (await engine.GetTaskBoardAsync(session, true))!.Entries.Single(q => q.Kind == ObjectiveKind.Fishing)
                is { Stage: QuestStage.Active, Count: 2 }, "catch was lost or credited twice");
        version = Bag(await World()).Version;
        cast = await Cast(tile) ?? throw new Exception("second cast failed");
        await engine.ExecuteAsync(new ApplyPlayerMovement(session, new(39, 36), 2, 1, beach));
        Check((await Actor()).Fishing == null && !await Land(), "moved during cast");
        cast = await Cast(tile) ?? throw new Exception("recast failed");
        for (int i = 0; i < 19; i++) await engine.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Check((await Actor()).Fishing == null && !await Land(), "expired cast");
        cast = await Cast(tile) ?? throw new Exception("final cast failed");
        await engine.ExecuteAsync(new LeavePlayer(session));
        Check(!await Land() && (await World()).ItemFlows!.Count == 3, "disconnected catch");
        Console.WriteLine("PASS movement, timeout and disconnect discard pending catch");
    }
}
