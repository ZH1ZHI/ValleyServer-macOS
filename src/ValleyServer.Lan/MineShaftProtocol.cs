namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // The installed client supplies the map, graphics and ladder actions. These
    // are the additional network fields of the 1.6.15 MineShaft location.
    private static void WriteMineShaft(BinaryWriter w, int level, int x, int y, bool open = false)
    {
        w.Write(level);
        w.Write(0); // breakable stones
        w.Write((float)x); w.Write((float)y); // tile beneath the entrance ladder
        Zeros(w, 8 + 8); // elevator tile and light
        Zeros(w, 6); // special areas and fog
        w.Write(uint.MaxValue); w.Write(0u); // daylight and fog colors
        // Preserve the unlocked ladder when this scene is loaded afresh.
        w.Write(open ? 1 : 0);
        if (open)
        {
            LadderKey(w);
            w.Write((byte)0); // baseline entry version
            w.Write(true);
        }
        w.Write(0); // no shaft
        Text(w, @"Maps\Mines\mine");
        Zeros(w, 4 + 2 * 8); // lighting flags and festival decorations
    }

    private static void LadderKey(BinaryWriter w) { w.Write(11f); w.Write(6f); }

    internal static byte[] MineLadder(uint tick, uint acknowledged = 0) => Frame(6, w =>
    {
        w.Write(false);
        w.Write("UndergroundMine1");
        var version = new NetVersion(tick, acknowledged);
        w.Root(version, fields =>
        {
            fields.Fields(66, 57); // MineShaft.createLadderAtEvent
            fields.Edit(NetEdit.Add, version, LadderKey, value => value.Write(true));
        });
    }, HostId);
}
