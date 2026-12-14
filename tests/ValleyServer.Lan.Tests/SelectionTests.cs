using System.Buffers.Binary;
using System.Text;
using K4os.Compression.LZ4;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class SelectionTests
{
    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new Exception(detail);
    }

    public static byte[] Request(FarmhandPreview preview, string? xml = null)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((byte)2);
        w.Write(preview.Id);
        w.Write(0);
        w.Write(new byte[] { 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0 });
        var data = Encoding.UTF8.GetBytes(xml ?? $"<Farmer><UniqueMultiplayerID>{preview.Id}</UniqueMultiplayerID></Farmer>");
        w.Write(data.Length);
        w.Write(data);
        LobbyProtocol.WriteFarmerFields(w, preview);
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(9), bytes.Length - 13);
        return bytes;
    }

    public static byte[] Compress(byte[] data)
    {
        byte[] packet = new byte[9 + LZ4Codec.MaximumOutputSize(data.Length)];
        packet[0] = 127;
        int written = LZ4Codec.Encode(data, packet.AsSpan(9));
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(1), written);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(5), data.Length);
        return packet[..(9 + written)];
    }

    public static void Decode()
    {
        static FarmhandPreview? Read(byte[] packet, LobbySnapshot offer) =>
            PlayerIntroduction.ReadUnpacked(LobbyProtocol.Unpack(packet), offer);
        var p = new FarmhandPreview(42, "Willow", "Cabin", 2);
        var roster = new LobbySnapshot(new(1, 0, 1, 600), [p]);
        var raw = Request(p);
        var packed = Compress(raw);
        Check(Read(raw, roster) == p && Read(packed, roster) == p, "valid selection");
        Check(Read(raw, roster with { Players = [] }) == null, "unoffered player");
        foreach (var offset in new[] { 0, 1, 9, 13, 14, 23, 28, raw.Length - 1 })
        {
            byte[] altered = [.. raw];
            altered[offset] ^= 1;
            Check(Read(altered, roster) == null, $"altered field {offset}");
        }
        foreach (var xml in new[] { "<Farmer>", "<Farmer><UniqueMultiplayerID>1</UniqueMultiplayerID></Farmer>",
            "<Farmer><UniqueMultiplayerID>42</UniqueMultiplayerID><UniqueMultiplayerID>42</UniqueMultiplayerID></Farmer>",
            "<!DOCTYPE Farmer><Farmer><UniqueMultiplayerID>42</UniqueMultiplayerID></Farmer>" })
            Check(Read(Request(p, xml), roster) == null, "invalid XML accepted");
        Check(Read(packed[..^1], roster) == null, "truncated block");
        BinaryPrimitives.WriteInt32LittleEndian(packed.AsSpan(5), int.MaxValue);
        Check(Read(packed, roster) == null, "oversized expansion");
        Console.WriteLine("PASS compressed and plain selection, identity checks and invalid payloads");
    }

    public static async Task Claims()
    {
        await using var e = await ServerEngine.CreateAsync(new Store());
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(a));
        await e.ExecuteAsync(new OpenSession(b));
        await e.DrainOutboundAsync(a);
        await e.DrainOutboundAsync(b);
        var before = await e.InspectAsync();
        var claim = new ReservePlayer(a, 1, 0);
        Check((await e.ExecuteAsync(claim)).Kind == ResultKind.Applied &&
            (await e.ExecuteAsync(claim)).Kind == ResultKind.NoChange, "reservation idempotence");
        Check((await e.ExecuteAsync(new JoinPlayer(b, 1))).Error == ErrorCode.RoleUnavailable &&
            (await e.ExecuteAsync(new JoinPlayer(a, 2))).Error == ErrorCode.InvalidPhase, "reservation ownership");
        Check((await e.ExecuteAsync(new RequestResync(a, 0))).Error == ErrorCode.InvalidSession, "premature access");
        var pending = await e.InspectAsync();
        Check(pending.World.Revision == before.World.Revision && pending.OnlinePlayers.IsEmpty, "reservation changed world");
        Check((await e.ExecuteAsync(new JoinPlayer(a, 1))).Kind == ResultKind.Applied &&
            (await e.DrainOutboundAsync(a)) is [{ Payload: JoinBaseline { World.ViewerId: 1 } }], "promotion");
        Check((await e.EventsAsync()).Count(ev => ev.Payload is PlayerJoinReserved) == 1, "duplicate reservation");
        await e.CustomizePlayerAsync(new(2, "Ivy", 0, 0));
        Check((await e.ExecuteAsync(new ReservePlayer(b, 2, 0))).Error == ErrorCode.StaleEntity, "stale offer");
        await e.ExecuteAsync(new ReservePlayer(b, 2, 1));
        await e.SetPlayerBanAsync(new(2, true, 0));
        Check((await e.InspectAsync()).Sessions.Single(s => s.Id == b).Phase == SessionPhase.Closed, "ban did not revoke");
        Console.WriteLine("PASS role reservation, delayed activation, stale offer and ban revocation");
    }
}
