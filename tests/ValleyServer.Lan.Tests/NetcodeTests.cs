using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class NetcodeTests
{
    private static void Check(bool ok, string msg)
    {
        if (!ok) throw new Exception(msg);
    }

    public static void Run()
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        w.Root(new(9, 2), f =>
        {
            f.Fields(158, 0, 31, 32, 64, 74, 157);
            f.Block(n => n.Write("春✓"));
            f.Write(37);
        });
        var bytes = buffer.ToArray();
        var r = new NetReader(bytes);
        var mask = r.Root(158, out var vector);
        Check(vector == new NetVersion(9, 2) && mask.Has(157) && !mask.Has(156) && !mask.Has(158) &&
            mask.Only(0, 31, 32, 64, 74, 157) && !mask.Only(0, 31, 32, 64, 74), "net mask");
        var nested = r.Block();
        Check(nested.String(6) == "春✓" && nested.End && r.Int32() == 37 && r.End, "nested block");
        for (int i = 0; i < bytes.Length; i++)
        {
            var shortRead = new NetReader(bytes.AsSpan(0, i));
            shortRead.Root(158, out _);
            Check(!shortRead.Valid, "accepted truncated root");
        }
        foreach (var bad in new byte[][] { [128, 0], [255, 255, 255, 255, 8], [128], [255, 255, 255, 255, 128, 0] })
        {
            var size = new NetReader(bad);
            size.Count(int.MaxValue);
            Check(!size.Valid, "accepted invalid length");
        }
        var padded = new NetReader([3, 0x80]);
        padded.Fields(3);
        var invalidText = new NetReader([1, 255]);
        invalidText.String(32);
        var negative = new NetReader([255, 255, 255, 255]);
        Check(!padded.Valid && !invalidText.Valid && !negative.Block().Valid && !negative.Valid, "read failed open");
        Console.WriteLine("PASS root masks, UTF-8, nested lengths, truncation and noncanonical counts");

        var clock = new ReplicaClock();
        var entries = new ReplicaMap<int, bool>();
        entries.Remember(1, default, 12, false);
        Check(!clock.Accept(4, 1) && clock.Accept(4, 0) && !clock.Accept(4, 0), "ack or replay");
        Check(!entries.Publish(clock, 2, 13, false, (_, _, _) => false) && clock.Sent == 0 &&
            !entries.TryGet(2, out _), "failed enqueue left a ghost");
        Check(entries.Publish(clock, 2, 13, false,
            (op, tick, v) => op == NetEdit.Add && v == new NetVersion(1, 0) && tick == 1), "add version");
        Check(entries.Publish(clock, 2, 14, true,
            (op, tick, v) => op == NetEdit.Update && v == new NetVersion(1, 0) && tick == 2), "update version");
        Check(entries.Publish(clock, 2, 13, false, (_, _, _) => throw new Exception("stale update")) &&
            clock.Sent == 2 && !entries.Forget(2, default) && entries.Forget(2, new(1, 0)), "versioned removal");
        Check(entries.Publish(clock, 2, 15, false, (_, _, v) => v == new NetVersion(3, 0)) &&
            !entries.Forget(2, new(1, 0)), "stale key removal");
        entries.Reset();
        Check(!clock.Replace(_ => false) && clock.Sent == 3 && clock.Received == 4 && clock.Accept(5, 1),
            "failed replacement invalidated the active root");
        Check(!entries.TryGet(1, out _) && clock.Replace(tick => tick == 4) && clock.Sent == 4 &&
            clock.Received == null && !clock.Accept(100, 3) && !clock.Accept(100, 5) && clock.Accept(1, 4) &&
            !clock.Accept(1, 4), "replacement clock or replay");
        Console.WriteLine("PASS replica clocks, key reuse, replay, failed queue and baseline replacement");

        // Captured from a locally serialized Farm NetRoot. Preserve an independent compatibility fixture.
        var soil = new SoilTile("Farm", new(60, 18), 1, false, 0);
        var captured = Convert.FromHexString("020100000000000000005600000033000008000000000100000070420000904102010000000000000000255374617264657756616C6C65792E5465727261696E46656174757265732E486F65446972740000000000000000000000FFFFFFFFFFFFFFFF00");
        Check(LobbyProtocol.SoilUpdate(soil, true, 1, new(1, 0)).AsSpan(19).SequenceEqual(captured), "creation wire mismatch");
        var water = Convert.FromHexString("020200000000000000002A0000003300000800000000000100007042000090410201000000000000000B0000000006000000060401000000");
        var frame = LobbyProtocol.Frame(6, f => { f.Write(false); f.Write("Farm"); f.Write(water); }, 2);
        Check(LocationDelta.Read(frame, 2) is { Wet: true, Add: false, Tile: { X: 60, Y: 18 } }, "compact wet update");
        Console.WriteLine("PASS captured 1.6.15 farm root and compact moisture variant");
    }
}
