namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // The installed client supplies the map, graphics and ladder actions. These
    // are the additional network fields of the 1.6.15 MineShaft location.
    private static void WriteMineShaft(BinaryWriter w, int level, int x, int y)
    {
        w.Write(level);
        w.Write(0); // breakable stones
        w.Write((float)x); w.Write((float)y); // tile beneath the entrance ladder
        Zeros(w, 8 + 8); // elevator tile and light
        Zeros(w, 6); // special areas and fog
        w.Write(uint.MaxValue); w.Write(0u); // daylight and fog colors
        w.Write(0); w.Write(0); // ladder event dictionaries
        Text(w, @"Maps\Mines\mine");
        Zeros(w, 4 + 2 * 8); // lighting flags and festival decorations
    }
}
