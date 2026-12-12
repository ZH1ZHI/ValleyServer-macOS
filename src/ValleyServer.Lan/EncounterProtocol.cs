using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static readonly StationaryCharacter MineTarget = new("Green Slime", MineEncounter.X, MineEncounter.Y,
        new("c72caf31-85cc-4fda-87d1-84d53084395a"));

    private static void WriteEncounterTarget(BinaryWriter w, int health)
    {
        w.Write(1);
        w.Write(MineTarget.Key.ToByteArray());
        w.Write((byte)0);
        Reference(w, "StardewValley.Monsters.Monster");
        WriteStationaryNpc(w, "Mine", MineTarget, monster: true);
        // A practice target only. No contact damage, XP, loot or client-side pursuit.
        w.Write(0); w.Write(health); w.Write(MineEncounter.MaxHealth);
        Zeros(w, 3 * 4 + 2 * 8); // resilience, slipperiness, experience, jitter and misses
        w.Write(false); w.Write(true); w.Write(false);
        StringList(w);
        w.Write(175); // sprite interval
        Zeros(w, 2 + 4 + 1 + 4 + 1 + 4); // focus, wilderness, death event, LOS, rotation, mode, stun
    }

    internal static byte[] EncounterUpdate(int remaining) => Frame(6, w =>
    {
        w.Write(false);
        w.Write("Mine");
        w.Root(new((uint)(MineEncounter.MaxHealth - remaining), 0), fields =>
        {
            fields.Fields(44, 20); // Mine.characters
            fields.Edit(remaining == 0 ? NetEdit.Remove : NetEdit.Update, default,
                key => key.Write(MineTarget.Key.ToByteArray()), entry =>
                {
                    entry.Write(false); // update the existing monster reference
                    entry.Block(value =>
                    {
                        value.Fields(77, 56); // Monster.health (NetIntDelta)
                        value.Write(-1);
                    });
                });
        });
    }, HostId);
}
