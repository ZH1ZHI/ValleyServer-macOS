using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    internal static bool VisibleMineDrop(WorldDropState drop) =>
        MineSite.At(drop.LocationId) != null && WarpRequest.InBounds(drop.LocationId, drop.Position) &&
        Objects.ContainsKey(drop.Item.DefinitionId) && Guid.TryParseExact(drop.Id, "N", out _);

    // MineShaft changes share a clock with the monster, not with Farm or a cabin.
    internal static DropDelta? ReadMineDrop(ReadOnlySpan<byte> data, long playerId, string location)
    {
        if (MineSite.At(location) == null) return null;
        var r = NetReader.Frame(data, 6, playerId, out _);
        if (r.Boolean() || r.String(64) != location) return null;
        var fields = r.Root(66, out var clock);
        if (!fields.Has(21) || !fields.Only(21, 22)) return null;
        var change = DropDelta.ReadDebris(ref r, playerId, clock);
        if (fields.Has(22) && !LocationDelta.SkipAudio(ref r)) return null;
        return r.End ? change : null;
    }

    internal static byte[] MineDropUpdate(string location, Guid key, WorldDropState? drop,
        NetVersion created, NetVersion clock) => Frame(6, w =>
    {
        if (MineSite.At(location) == null || drop != null && drop.LocationId != location)
            throw new ArgumentException("Invalid floor for mine debris.");
        w.Write(false);
        w.Write(location);
        w.Root(clock, f =>
        {
            f.Fields(66, 21);
            f.Edit(drop == null ? NetEdit.Remove : NetEdit.Add, created,
                b => b.Write(key.ToByteArray()), drop == null ? null : b => WriteDrop(b, drop));
        });
    }, HostId);
}
