using System.Buffers.Binary;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class SoilBatchTests
{
    private static byte[] Row(NetVersion clock, Position[] targets, params int[] caches) => LobbyProtocol.Frame(6, w =>
    {
        new FarmScene().Write(w, clock, (root, size) =>
        {
            root.Fields(size, 19);
            void Key(int index)
            {
                root.Write((float)targets[index].X);
                root.Write((float)targets[index].Y);
                clock.Write(root);
            }
            root.Write7BitEncodedInt(targets.Length);
            for (int i = 0; i < targets.Length; i++)
            {
                root.Write(false);
                Key(i);
                root.Write((byte)0);
                root.Write("StardewValley.TerrainFeatures.HoeDirt");
                root.Write(0);
                root.Write((short)0);
                root.Write(0);
                root.Write(false);
                root.Write(-1L);
            }
            root.Write7BitEncodedInt(caches.Length);
            foreach (int i in caches)
            {
                Key(i);
                root.Block(b =>
                {
                    b.Write(false);
                    b.Block(c => { c.Fields(NetSchema.HoeDirt, 5); c.Write(0); });
                });
            }
        });
    }, 1);

    public static async Task Run()
    {
        Position[] targets = [new(60, 18), new(61, 18)];
        var row = Row(new(0, 5), targets, 1, 0);
        Check(LocationDelta.Read(row, 1) == null && LocationDelta.ReadBatch(row, 1) is
            [{ Tile.X: 60, Tick: 5 }, { Tile.X: 61, Tick: 5 }], "group or reversed cache");
        for (int i = 33; i < row.Length; i++)
        {
            var truncated = row[..i];
            BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(9), i - 13);
            BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(29), i - 33);
            Check(LocationDelta.ReadBatch(truncated, 1) == null, "partial grouped edit");
        }
        var oversized = Enumerable.Range(0, FarmToolEdit.MaxTargets + 1).Select(x => new Position(x, 18)).ToArray();
        var duplicate = Row(new(0, 70), [targets[0], targets[0]]);
        Check(LocationDelta.ReadBatch(duplicate, 1) == null &&
            LocationDelta.ReadBatch(Row(new(0, 1), targets, 1, 1), 1) == null &&
            LocationDelta.ReadBatch(Row(new(0, 1), oversized), 1) == null &&
            LocationDelta.ReadBatch(Row(new(0, 1), []), 1) == null, "duplicate key, cache or overlarge group");
        Console.WriteLine("PASS multi-tile decode, reversed caches, truncation, duplicate and bounded counts");

        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        lan.Send(1, duplicate);
        lan.Send(1, row);
        lan.Send(1, row);
        await lan.Expect(1, 0, -2);
        var view = await engine.InspectAsync();
        var session = view.OnlinePlayers.Single().SessionId;
        Check(view.World.Entities!.Soil.Length == 2 && view.World.Players[0].Vitals!.Stamina == 266,
            "truncated frame advanced the clock or repeated charge");
        var maps = (await engine.GetActiveMapsAsync(session, 1))!;
        var blocked = FarmScene.Reserved(maps).ToHashSet();
        Check(blocked.Count == 15 + 1 + 1 + 2 + 1 + 12 && blocked.Contains(("Farm", new(40, 20))) &&
            blocked.Contains(("Farm", new(44, 22))) && blocked.Contains(("Farm", new(42, 23))) &&
            blocked.Contains(("Farm", new(65, 18))) && blocked.Contains(("Farm", new(71, 28))) &&
            blocked.Contains(("Cabin", new(3, 11))) && !blocked.Contains(("Farm", new(41, 23))), "footprints");

        async Task Reject(byte[] frame)
        {
            lan.Send(1, frame);
            await lan.Expect(1, 3);
            await lan.Expect(1, 0, -2);
            var state = (await engine.InspectAsync()).World;
            Check(state.Entities!.Soil.Length == 2 && state.Players[0].Vitals!.Stamina == 266 &&
                state.Entities.Chests.Length == view.World.Entities.Chests.Length, "blocked edit affected the farm");
        }

        await Reject(Row(new(0, 6), [new(59, 18), new(12, 8)]));
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 41, 24, 32));
        await Reject(Row(new(1, 7), [new(40, 24), new(42, 23)]));
        var clock = new NetVersion(2, 8);
        var chest = LobbyProtocol.ChestUpdate(new("Farm", new(42, 23), null), NetEdit.Add, clock, clock);
        BinaryPrimitives.WriteInt64LittleEndian(chest.AsSpan(1), 1);
        await Reject(chest);
        lan.Send(1, Row(new(3, 9), [new(40, 24), new(42, 24)]));
        await lan.Expect(1, 0, -2);
        Check((await engine.InspectAsync()).World.Entities!.Soil.Length == 4, "adjacent open space blocked");
        Console.WriteLine("PASS invalid groups roll back, cabin entrance stays usable and valid neighboring tiles survive a refresh");
    }
}
