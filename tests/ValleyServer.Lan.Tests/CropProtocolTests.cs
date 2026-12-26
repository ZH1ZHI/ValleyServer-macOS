using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class CropProtocolTests
{
    private static readonly Position Tile = new(60, 18);
    private static readonly NetVersion Creation = new(0, 489);

    private static byte[] Update(long sender, NetVersion clock, NetVersion creation, Action<BinaryWriter> write) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false); w.Write("Farm");
            w.Root(clock, root =>
            {
                root.Fields(NetSchema.Farm, 19);
                root.Edit(NetEdit.Update, creation, p => { p.Write(60f); p.Write(18f); }, f =>
                {
                    f.Write(false);
                    f.Block(write);
                });
            });
        }, sender);

    private static byte[] Plant(long id, NetVersion clock, NetVersion creation, string seed) =>
        Update(id, clock, creation, w =>
        {
            w.Fields(NetSchema.HoeDirt, 1, 5);
            w.Write(true);
            w.Block(b => LobbyProtocol.WriteCrop(b,
                new(seed, seed switch { "turnip-seed" => "turnip", "bean-seed" => "bean",
                    _ => MarketCrop.Seeds.TryGetValue(seed, out var variety) ? variety.ProductId : SpecialCrop.Seeds[seed].ProductId }, id, Guid.Empty, 1, 0, 0, 0, null), clock));
            w.Write(-1);
        });

    public static async Task Run()
    {
        var starter = LobbySnapshot.NewFarm().Entities!.ItemDefinitions.ToDictionary(d => d.Id);
        Check(starter["turnip-seed"].Crop!.StageDays.Sum() == 4 &&
            starter["bean-seed"].Crop is { RegrowDays: 3, Yield: 1 } beans &&
            beans.StageDays.Sum() == 10 && beans.Seasons.SequenceEqual([0]), "new LAN crop calendar");
        var fertilizer = Update(1, new(0, 552), Creation, w =>
        {
            w.Fields(NetSchema.HoeDirt, 3);
            w.Write(true); w.Write("(O)368");
        });
        var planting = Plant(1, new(1, 650), Creation, "turnip-seed");
        var quality = Update(1, new(0, 553), Creation, w =>
        {
            w.Fields(NetSchema.HoeDirt, 3);
            w.Write(true); w.Write("(O)369");
        });
        var bean = Plant(2, new(1, 700), new(1, 0), "bean-seed");
        Check(LocationDelta.Read(fertilizer, 1) is { Action: FarmAction.Fertilize, Input: "fertilizer" } &&
            LocationDelta.Read(quality, 1) is { Action: FarmAction.Fertilize, Input: "quality-fertilizer" } &&
            LocationDelta.Read(planting, 1) is { Action: FarmAction.Plant, Input: "turnip-seed" } &&
            LocationDelta.Read(bean, 2) is { Action: FarmAction.Plant, Input: "bean-seed" }, "crop inputs");
        int seed = planting.AsSpan().IndexOf("472"u8);
        int result = planting.AsSpan().IndexOf("24"u8);
        int phase = planting.AsSpan().IndexOf("Netcode.NetInt"u8) + "Netcode.NetInt"u8.Length + 4;
        foreach (int offset in new[] { seed, result, phase })
        {
            byte[] corrupt = [.. planting];
            corrupt[offset] ^= 1;
            Check(LocationDelta.Read(corrupt, 1) == null, "invalid crop was accepted");
        }
        foreach (var variety in MarketCrop.All)
        {
            var packet = Plant(1, new(1, 650), Creation, variety.SeedId);
            Check(LocationDelta.Read(packet, 1) is { Action: FarmAction.Plant } action &&
                action.Input == variety.SeedId, "wrong seasonal seed");
            int row = phase + 40;
            // A valid profile cannot be combined with a different row, item,
            // growing phase, current progress or non-zero array padding.
            foreach (int offset in new[] { phase, row - 4, row, row + 8, row + 14, packet.Length - 10 })
            {
                byte[] corrupt = [.. packet];
                corrupt[offset] ^= 1;
                Check(LocationDelta.Read(corrupt, 1) == null, $"crop mismatch {variety.SeedId}/{offset}");
            }
        }
        foreach (var variety in SpecialCrop.All)
        {
            var packet = Plant(1, new(1, 650), Creation, variety.SeedId);
            Check(LocationDelta.Read(packet, 1) is { Action: FarmAction.Plant } action &&
                action.Input == variety.SeedId, $"wrong special seed {variety.SeedId}");
            if (!variety.Wild) continue;
            int start = packet.AsSpan().IndexOf("(O)"u8);
            packet[start + 3] = (byte)'9';
            Check(LocationDelta.Read(packet, 1) == null, "invalid wild prediction accepted");
        }
        Console.WriteLine("PASS seasonal crop wire profiles and rejection of mixed rows, stages and product IDs");
        for (int length = 0; length < planting.Length; length++)
            Check(LocationDelta.Read(planting.AsSpan(0, length), 1) == null, "short crop frame");
        var regrowing = Update(2, new(0, 95), default, w =>
        {
            w.Fields(6, 1);
            w.Write(false);
            w.Block(b => { b.Fields(18, 5, 10); b.Write(3); b.Write(true); });
        });
        Check(LocationDelta.Read(regrowing, 2) is { Action: FarmAction.Harvest }, "regrowing harvest intent");
        Console.WriteLine("PASS crop profile, fertilizer, regrowing harvest and bounded planting requests");

        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        await using (var lan = new LanFixture(engine))
        {
            await lan.Join(1);
            await lan.Join(2);
            lan.Send(1, LocationDeltaTests.Till());
            await lan.Expect(2, 6);
            await lan.Expect(1, 0);
            lan.Send(1, fertilizer);
            lan.Send(1, fertilizer);
            foreach (long viewer in new long[] { 1, 2 })
                Check(LocationDelta.Read(await lan.Expect(viewer, 6), LobbyProtocol.HostId) is { Input: "fertilizer" },
                    "missed fertilizer broadcast");
            await lan.Expect(1, 0);
            lan.Send(1, SelectionTests.Compress(planting));
            lan.Send(1, planting);
            foreach (long viewer in new long[] { 1, 2 })
                Check(LocationDelta.Read(await lan.Expect(viewer, 6), LobbyProtocol.HostId) is { Input: "turnip-seed" },
                    "missed authoritative seed");
            await lan.Expect(1, 0);
            lan.Send(2, bean);
            var correction = await lan.Expect(2, 3);
            Check(correction[13] == 0 && correction.AsSpan().IndexOf("472"u8) > 0 &&
                correction.AsSpan().IndexOf("(O)368"u8) > 0, "conflict did not restore farm");
            await lan.Expect(2, 0);
            var view = await engine.InspectAsync();
            var a = view.World.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(1));
            var b = view.World.Entities.Inventories.Single(i => i.Id == InventoryModel.BackpackId(2));
            Check(view.World.Entities.Soil is [{ Crop.SeedId: "turnip-seed", Fertilizer.Kind: FertilizerKind.Basic }] &&
                a.Slots[5]?.Quantity == 9 && a.Slots[7]?.Quantity == 4 && b.Slots[6]?.Quantity == 3 &&
                view.World.ItemFlows!.Count == 2, "competing plant or replay caused extra consumption");
            Console.WriteLine("PASS two UDP farmhands, replay, competing seeds, slot costs and authoritative farm correction");

            var actor = view.OnlinePlayers.Single(p => p.PlayerId == 1);
            var session = actor.SessionId;
            Check(await engine.GetPrivatePlayerStateAsync(session, 2) == null, "cross-session inventory");
            Check(!await engine.HarvestFarmAsync(session, 0, Tile, view.World.Entities.Soil[0].Version, 12), "immature harvest");
        }
        var sessionId = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(sessionId));
        await engine.ExecuteAsync(new JoinPlayer(sessionId, 1));
        for (int day = 1; day <= 4; day++)
        {
            var view = await engine.InspectAsync();
            Check(view.World.Entities!.Soil.Single().Crop?.IsMature == false, "parsnip matured before four nights");
            var conditions = view.World.Conditions.Regions[WeatherRegion.Farm];
            await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Rain, day, conditions.Today.Version));
            Check((await engine.BeginDayTransitionAsync(new(day))).Kind == ResultKind.Applied, "rain day transition");
        }
        var final = await engine.InspectAsync();
        var farmer = final.OnlinePlayers.Single();
        Check(final.World.Entities!.Soil.Single().Crop?.IsMature == true, "not mature");
        await engine.ExecuteAsync(new ChangePlayerLocation(sessionId, "Farm", new(60, 17), 2, farmer.MovementEpoch));
        long epoch = (await engine.InspectAsync()).OnlinePlayers.Single().MovementEpoch;
        long version = final.World.Entities.Soil.Single().Version;
        Check(!await engine.HarvestFarmAsync(sessionId, epoch, Tile, version, 9) &&
            await engine.HarvestFarmAsync(sessionId, epoch, Tile, version, 12) &&
            !await engine.HarvestFarmAsync(sessionId, epoch, Tile, version, 12), "harvest bounds or replay");
        var saved = (await engine.InspectAsync()).World;
        var bag = saved.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(1));
        Check(bag.Slots[9] is { Quantity: 1, Quality: ItemQuality.Silver, DefinitionId: "turnip" } &&
            saved.Entities.Soil.Single().Crop == null &&
            saved.Players.Single(p => p.Id == 1).Skills[SkillKind.Farming].Experience == 8,
            "harvest effects were not atomic");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS rain, maturity, capacity failure, one harvest, quality, farming experience and replay");
    }
}
