using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class FieldTests
{
    private static byte[] Edit(long player, NetVersion clock, params (int X, string? Input)[] edits) =>
        LobbyProtocol.Frame(6, w =>
        {
            w.Write(false);
            w.Write("Farm");
            w.Root(clock, root =>
            {
                root.Fields(NetSchema.Farm, 19);
                root.Write7BitEncodedInt(0);
                root.Write7BitEncodedInt(edits.Length);
                foreach (var (x, item) in edits)
                {
                    root.Write((float)x);
                    root.Write(18f);
                    root.Write((byte)0);
                    root.Block(key =>
                    {
                        key.Write(false);
                        key.Block(body =>
                        {
                            body.Fields(NetSchema.HoeDirt, 3);
                            body.Write(item != null);
                            if (item != null) body.Write(item);
                        });
                    });
                }
            });
        }, player);

    public static async Task Run()
    {
        var world = LobbySnapshot.NewFarm();
        var cells = Enumerable.Range(59, 4).Select(x => new SoilTile("Farm", new(x, 18), 1, false, 0));
        world = world with { Entities = world.Entities! with { Soil = [.. cells] } };
        var mixed = Edit(1, new(0, 9), (60, "(O)368"), (61, "(O)370"));
        var clear = Edit(2, new(0, 3), (60, null), (61, null));
        Check(LocationDelta.ReadBatch(mixed, 1) == null && LocationDelta.ReadBatch(clear, 2) is
            [{ Action: FarmAction.ClearFertilizer }, { Action: FarmAction.ClearFertilizer }], "mixed inputs");
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, mixed);
        var accepted = Edit(1, new(0, 1), (60, "(O)368"), (61, "(O)368"));
        lan.Send(1, SelectionTests.Compress(accepted));
        lan.Send(1, accepted);
        foreach (long id in new long[] { 1, 2 })
            for (int i = 0; i < 2; i++)
                Check(LocationDelta.Read(await lan.Expect(id, 6), -2)?.Input == "fertilizer", "missed fertilizer");
        await lan.Expect(1, 0, -2);
        lan.Send(2, clear); // Creation still matches, but neither update has been acknowledged.
        var refreshed = await lan.Expect(2, 3);
        Check(refreshed.AsSpan().IndexOf("(O)368"u8) > 0 && !BitConverter.ToBoolean(refreshed, 13) &&
            new NetReader(refreshed.AsSpan(15)).Version(root: true) == new NetVersion(3, 0), "stale clear not corrected");
        await lan.Expect(2, 0, -2);
        var state = (await engine.InspectAsync()).World;
        Check(state.Entities!.Soil.Count(t => t.Fertilizer != null) == 2 && state.ItemFlows!.Count == 2,
            "a stale batch cleared new fertilizer");
        // Both a replay and a later command from the old Farm root still have
        // the same dictionary references as the refreshed baseline.
        lan.Send(2, clear);
        lan.Send(2, Edit(2, new(2, 400), (60, null), (61, null)));
        lan.Send(2, LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("after stale edit"); }, 2));
        await lan.Expect(1, 10, 2);
        Check((await engine.InspectAsync()).World.Entities!.Soil.Count(t => t.Fertilizer != null) == 2,
            "a pre-refresh command changed a new baseline");
        lan.Send(2, Edit(2, new(3, 1), (60, null), (61, null)));
        foreach (long id in new long[] { 1, 2 })
            for (int i = 0; i < 2; i++)
                Check(LocationDelta.Read(await lan.Expect(id, 6), -2)?.Action == FarmAction.ClearFertilizer,
                    "missed clear after rebaseline");
        lan.Send(1, Edit(1, new(4, 5), (60, "(O)370"), (62, "(O)370"))); // last target out of reach
        await lan.Expect(1, 3);
        await lan.Expect(1, 0, -2);
        var after = (await engine.InspectAsync()).World;
        Check(after.Entities!.Soil.All(t => t.Fertilizer == null) && after.ItemFlows!.Count == 2,
            "invalid final tile billed a previous tile");
        Console.WriteLine("PASS grouped fertilizer, stale clear correction, mixed items, compressed replay and rollback");
    }
}
