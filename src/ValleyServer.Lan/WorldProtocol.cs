using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed record WarpRequest(string Location, Position Tile, int Facing, bool NeedsMap)
{
    public static WarpRequest? Read(ReadOnlySpan<byte> frame, long player)
    {
        var request = ReadEnvelope(frame, player);
        return request != null && InBounds(request.Location, request.Tile) ? request : null;
    }

    // Distinguish a valid client request for an unavailable destination from a
    // malformed packet. Never resolve a client-supplied name as an asset path.
    internal static WarpRequest? ReadEnvelope(ReadOnlySpan<byte> frame, long player)
    {
        var r = NetReader.Frame(frame, 5, player, out _);
        var tile = new Position(r.Int16(), r.Int16());
        var location = r.String(128);
        byte flags = r.Byte();
        int facing = (flags & ~7) switch { 8 => 0, 16 => 1, 32 => 2, 64 => 3, _ => -1 };
        if (!r.End || location.Length == 0 || location.Any(char.IsControl) || facing < 0 ||
            ((ClientMap.Supported.ContainsKey(location) || Ranch.IsRoom(location)) &&
                ((flags & 1) != 0) != (location == "Cabin" || Ranch.IsRoom(location)))) return null;
        return new(location, tile, facing, (flags & 4) != 0);
    }

    public static bool InBounds(string location, Position p) =>
        ClientMap.Supported.TryGetValue(location, out var map) ? map.Contains(p) :
        Ranch.IsRoom(location) && p is { X: >= 0 and < 25, Y: >= 0 and < 15 };
}

internal static partial class LobbyProtocol
{
    public static byte[] WorldTime(uint tick, int time) => Frame(12, w =>
    {
        w.Root(new(tick, 0), fields =>
        {
            fields.Fields(NetSchema.World, 12);
            fields.Write(time);
        });
    }, HostId);

    internal static byte[] WorldMineDepth(uint tick, int depth) => Frame(12, w =>
    {
        w.Root(new(tick, 0), fields =>
        {
            fields.Fields(NetSchema.World, 31);
            fields.Write(depth);
        });
    }, HostId);

    public static byte[] ActivateMap(EntryMapSnapshot snapshot, uint hostTick = 0, int mineHealth = 0) => Frame(3, w =>
    {
        var id = Ranch.FarmRoot(snapshot.ResumeLocationId) ? "Farm" : snapshot.ResumeLocationId;
        w.Write(true);
        RootHeader(w, hostTick);
        WriteScene(w, snapshot.Locations.Single(l => l.Id == id), snapshot, mineHealth);
    });
}
