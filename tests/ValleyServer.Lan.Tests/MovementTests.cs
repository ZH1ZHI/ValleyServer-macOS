using System.Buffers.Binary;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class MovementTests
{
    // One observed 1.6.15 step, with facing and elapsed time.
    private const string Step = "000200000000000000430000000200000000000000021C00000000000000002D0000009E010600000000000000000400000000000000000000030571FD7445000088440101000000C001000000000000";

    public static byte[] Frame(uint tick, float x, int facing = 1)
    {
        var frame = Convert.FromHexString(Step);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(22), tick);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(59), x);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(68), facing);
        return frame;
    }

    public static async Task Recovery()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        var player = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 2);
        for (uint i = 1; i <= 2; i++)
        {
            var rejected = Frame(i, i == 1 ? 75 * 64 : -1);
            lan.Send(2, rejected);
            lan.Send(2, rejected);
            var frame = await lan.Expect(2, 0, LobbyProtocol.HostId);
            var r = NetReader.Frame(frame, 0, LobbyProtocol.HostId, out _);
            TestClients.Check(r.Int64() == 2 && r.Root(NetSchema.Farmer, out var version).Only(1, 2) &&
                version == new NetVersion(i, i + 1) && r.Fields(NetSchema.Position).Only(0, 2) &&
                r.Single() == player.Position.X * 64 && r.Single() == player.Position.Y * 64 &&
                !r.Boolean() && r.Int32() == player.Facing && r.End, "owner correction, order or acknowledgement");
        }
        lan.Send(2, Frame(3, 62 * 64));
        TestClients.Check(FarmerDelta.Read(await lan.Expect(1, 0, 2), 2) is { Tick: 1, Tile.X: 62 } &&
            (await engine.EventsAsync()).Count(e => e.Payload is PlayerPositionChanged) == 1,
            "invalid position escaped to peer or valid step dropped");
        Console.WriteLine("PASS owner-only position correction and recovery after oversize and out-of-bounds steps");
    }

    public static void Decode()
    {
        var raw = Convert.FromHexString(Step);
        var move = FarmerDelta.Read(raw, 2);
        if (move is not { Tick: 28, Facing: 1, Tile: { Y: 17, X: > 61 and < 62 } } ||
            FarmerDelta.Read(SelectionTests.Compress(raw), 2) != move || FarmerDelta.Read(raw, 1) != null)
            throw new Exception("movement decoding or session binding");
        for (int i = 0; i < raw.Length; i++)
            if (FarmerDelta.Read(raw.AsSpan(0, i), 2) != null) throw new Exception("truncated movement");
        foreach (int offset in new[] { 0, 1, 9, 13, 21, 26, 30, 31, 35, 37, 40, 46, 56, 57, 58, 67 })
        {
            var bad = raw.ToArray();
            bad[offset] ^= 128;
            if (FarmerDelta.Read(bad, 2) != null) throw new Exception($"accepted unsupported field at {offset}");
        }
        if (FarmerDelta.Read(Frame(30, float.NaN), 2) != null ||
            FarmerDelta.Read(Frame(30, float.PositiveInfinity), 2) != null ||
            FarmerDelta.Read(Frame(30, 3904, 4), 2) != null) throw new Exception("invalid movement");
        Console.WriteLine("PASS 1.6.15 farmer delta, compression, identities, field masks and bounds");
        var visit = Convert.FromHexString(
            "00010000000000000068000000010000000000000002AC0300000100000000520000009E0182000000000004000004000200000000000000000305000058450080D6450002010104546F776E00C03A00000000000001000F666972737456697369745F546F776E02AA030000010000000400000000");
        if (FarmerDelta.ReadFrame(visit, 1, 1) is not { Scene: "Town", Tile: { X: 54, Y: 107.25 } })
            throw new Exception("first-visit frame dropped the movement");
        visit[visit.AsSpan().IndexOf("firstVisit_Town"u8)] ^= 1;
        if (FarmerDelta.ReadFrame(visit, 1, 1) != null) throw new Exception("unexpected dialogue data");
        Console.WriteLine("PASS arrival position with scene reference and matching first-visit timer");
    }
}
