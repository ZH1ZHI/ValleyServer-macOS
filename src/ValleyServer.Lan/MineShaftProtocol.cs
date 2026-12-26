using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // The installed client supplies the map, graphics and ladder actions. These
    // are the additional network fields of the 1.6.15 MineShaft location.
    private static void WriteMineShaft(BinaryWriter w, MineSite site, bool open)
    {
        w.Write(site.Floor);
        w.Write(0); // breakable stones
        w.Write((float)site.Entrance.X); w.Write((float)site.Entrance.Y);
        if (site.Elevator is { } lift)
        {
            w.Write((float)lift.X); w.Write((float)lift.Y + 1);
            w.Write((int)lift.X); w.Write((int)lift.Y - 2);
        }
        else Zeros(w, 8 + 8);
        Zeros(w, 6); // special areas and fog
        w.Write(uint.MaxValue); w.Write(0u); // daylight and fog colors
        // Preserve the unlocked ladder when this scene is loaded afresh.
        w.Write(open ? 1 : 0);
        if (open)
        {
            LadderKey(w, site);
            w.Write((byte)0); // baseline entry version
            w.Write(true);
        }
        w.Write(0); // no shaft
        Text(w, site.Floor switch
        {
            <= 40 => @"Maps\Mines\mine",
            <= 80 => @"Maps\Mines\mine_frost",
            _ => @"Maps\Mines\mine_lava"
        });
        Zeros(w, 4 + 2 * 8); // lighting flags and festival decorations
    }

    private static void LadderKey(BinaryWriter w, MineSite site)
    {
        w.Write((float)site.Ladder.X); w.Write((float)site.Ladder.Y);
    }

    internal static byte[] MineLadder(MineSite site, uint tick, uint acknowledged = 0) => Frame(6, w =>
    {
        w.Write(false);
        w.Write(site.LocationId);
        var version = new NetVersion(tick, acknowledged);
        w.Root(version, fields =>
        {
            fields.Fields(66, 57); // MineShaft.createLadderAtEvent
            fields.Edit(NetEdit.Add, version, key => LadderKey(key, site), value => value.Write(true));
        });
    }, HostId);
}
