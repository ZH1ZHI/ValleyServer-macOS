using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed record WarpRequest(string Location, Position Tile, int Facing, bool NeedsMap)
{
    public static WarpRequest? Read(ReadOnlySpan<byte> frame, long player)
    {
        var r = NetReader.Frame(frame, 5, player, out _);
        var tile = new Position(r.Int16(), r.Int16());
        var location = r.String(16);
        byte flags = r.Byte();
        int facing = (flags & ~7) switch { 8 => 0, 16 => 1, 32 => 2, 64 => 3, _ => -1 };
        if (!r.End || !InBounds(location, tile) || facing < 0 ||
            ((flags & 1) != 0) != (location == "Cabin")) return null;
        return new(location, tile, facing, (flags & 4) != 0);
    }

    public static bool InBounds(string location, Position p) =>
        ClientMap.Supported.TryGetValue(location, out var map) && map.Contains(p);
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

    public static byte[] ActivateMap(EntryMapSnapshot snapshot, uint hostTick = 0) => Frame(3, w =>
    {
        var id = snapshot.ResumeLocationId == "Cabin" ? "Farm" : snapshot.ResumeLocationId;
        w.Write(true);
        RootHeader(w, hostTick);
        WriteScene(w, snapshot.Locations.Single(l => l.Id == id), snapshot);
    });
}
