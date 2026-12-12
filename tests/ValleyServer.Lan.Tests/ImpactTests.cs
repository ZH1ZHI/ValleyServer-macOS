using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class ImpactTests
{
    private static void CheckImpact(byte[] data, Position tile, bool audible)
    {
        var r = NetReader.Frame(data, 6, -2, out _);
        Check(!r.Boolean() && r.String(16) == "Farm", "farm header");
        var fields = r.Root(51, out var version);
        Check(fields.Only(19, 22) && fields.Has(19) && fields.Has(22) == audible &&
            NetDictionary.Single(ref r, out var edit) && edit == NetEdit.Add &&
            r.Single() == tile.X && r.Single() == tile.Y && r.Version() == new NetVersion(version.Host, 0) &&
            r.Version() == default && r.Match("StardewValley.TerrainFeatures.HoeDirt"u8) &&
            r.Int32() == 0 && r.Int16() == 0 && r.Int32() is 0 or 1 && !r.Boolean() && r.Int64() == -1 &&
            r.Count(0) == 0, "wrong farm or presentation");
        if (audible)
        {
            var audio = r.Fields(2);
            Check(audio.Only(0) && audio.Has(0) && r.Count(1) == 1 && r.UInt32() == 0, "sound event");
            var cue = r.Block();
            Check(cue.String(16) == "hoeHit" && cue.Single() == tile.X && cue.Single() == tile.Y &&
                cue.Int32() == int.MinValue && cue.Int32() == 0 && cue.End, "incorrect sound position");
        }
        Check(r.End, "unexpected cues");
    }

    public static async Task Run()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        var view = await engine.InspectAsync();
        var actor = view.OnlinePlayers.Single(p => p.PlayerId == 1);
        async Task Till(Position tile, bool audible)
        {
            Check(await engine.ApplyFarmToolAsync(actor.SessionId, actor.MovementEpoch, tile, null) != null, "till failed");
            CheckImpact(await lan.Expect(1, 6, -2, true), tile, false);
            CheckImpact(await lan.Expect(2, 6, -2, true), tile, audible);
        }

        await Till(new(59, 18), true);
        lan.Send(2, WorldProtocolTests.Warp(2, "Farm", 12, 15, 32));
        await lan.Expect(1, 0, 2, true);
        await Till(new(60, 18), false);
        lan.Send(2, WorldProtocolTests.Warp(2, "Cabin", 3, 10, 33));
        await lan.Expect(1, 0, 2, true);
        await Till(new(61, 18), false);
        Check((await engine.ExecuteAsync(new RequestResync(actor.SessionId, 0))).Kind == ResultKind.Applied, "resync");
        var farm = await lan.Expect(1, 3, 0, true);
        Check(farm.AsSpan().IndexOf("hoeHit"u8) < 0, "replayed transient sound in snapshot");
        Console.WriteLine("PASS one nearby impact, no sender echo, distant or indoor cue, or replay on resync");
    }
}
