using System.Buffers.Binary;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class LocationDeltaTests
{
    // Single-tile 1.6.15 HoeDirt creation with audio and an existing-tile watering update.
    public static byte[] Till() => Convert.FromHexString(
        "060100000000000000AD00000000044661726D0200000000EC01000000990000003300004800000000010000007042000090410200000000E901000000255374617264657756616C6C65792E5465727261696E46656174757265732E486F65446972740000000000000000000000FFFFFFFFFFFFFFFF00020102000000001900000008776F6F647948697400007042000090410000008000000000000000001700000006686F6548697400007042000090410000008000000000");
    public static byte[] Water() => Convert.FromHexString(
        "0601000000000000004200000000044661726D02000000007C020000002E0000003300000800000000000100007042000090410200000000E90100000F000000000A00000006240100000000000000");

    public static void Decode()
    {
        var till = Till();
        if (LocationDelta.Read(till, 1) is not { Add: true, Wet: false, Tile: { X: 60, Y: 18 }, Version.Client: 489 } ||
            LocationDelta.Read(till, 2) != null ||
            LocationDelta.Read(Water(), 1) is not { Add: false, Wet: true, Version.Client: 489 })
            throw new Exception("wrong soil intent");
        for (int i = 0; i < till.Length; i++)
        {
            var truncated = till[..i];
            if (i > 33)
            {
                BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(9), i - 13);
                BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(29), i - 33);
            }
            if (LocationDelta.Read(truncated, 1) != null) throw new Exception("truncated location frame");
        }
        foreach (int offset in new[] { 0, 9, 13, 16, 19, 28, 29, 33, 36, 41, 42, 51, 62, 103, 109, 110, 118, 126 })
        {
            var bad = Till();
            bad[offset] ^= 128;
            if (LocationDelta.Read(bad, 1) != null) throw new Exception($"invalid soil field at {offset}");
        }
        foreach (var x in new[] { -1f, 0.5f, float.NaN, float.PositiveInfinity, 80f })
        {
            BinaryPrimitives.WriteSingleLittleEndian(till.AsSpan(43), x);
            if (LocationDelta.Read(till, 1) != null) throw new Exception("invalid soil coordinate");
        }
        var baseline = LobbyProtocol.SoilUpdate(new("Farm", new(60,18), 1, true, 1), false, 3, default);
        if (baseline.Length != 71 || LocationDelta.Read(baseline, LobbyProtocol.HostId) is not { Version: { Host: 0, Client: 0 } })
            throw new Exception("baseline soil version");
        Console.WriteLine("PASS location delta bounds, tile identity, baseline version and audio framing");

        var wet = Till();
        wet[105] = 1;
        wet.AsSpan(114, 4).Clear();
        byte[] extra = [1, ..wet[43..60], ..Convert.FromHexString("0B0000000006000000062000000000")];
        byte[] rain = [..wet[..118], ..extra, ..wet[119..]];
        BinaryPrimitives.WriteInt32LittleEndian(rain.AsSpan(9), rain.Length - 13);
        BinaryPrimitives.WriteInt32LittleEndian(rain.AsSpan(29), rain.Length - 33);
        if (LocationDelta.Read(rain, 1) is not { Add: true, Wet: true, Tile: { X: 60, Y: 18 } })
            throw new Exception("wet till with cache update");
        foreach (int offset in new[] { 119, 128, 132, 136, 140, 146, 147 })
        {
            var bad = rain.ToArray();
            bad[offset] ^= 1;
            if (LocationDelta.Read(bad, 1) != null) throw new Exception($"mismatched cache update at {offset}");
        }
        Console.WriteLine("PASS wet till and a matching same-frame paddy proximity update");
    }
}
