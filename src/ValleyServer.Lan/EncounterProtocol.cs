using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static readonly StationaryCharacter MineTarget = new("Green Slime", MineEncounter.X, MineEncounter.Y,
        new("c72caf31-85cc-4fda-87d1-84d53084395a"));

    internal static Guid MineKey(MineSite site) => site.Floor switch
    {
        1 => new("1da547ee-6221-43d5-a867-92a867230b09"),
        2 => new("e8e25e74-92e7-471b-a867-98f73d2ac630"),
        _ => new(site.Floor, 0x13c5, 0x482d, 0x95, 0x1c, 0xa2, 0x62, 0xf3, 0x50, 0x1b, 0x53)
    };

    private static void WriteEncounterTarget(BinaryWriter w, int health, MineSite? site)
    {
        var target = site == null ? MineTarget : MineTarget with
            { X = (int)site.Target.X, Y = (int)site.Target.Y, Key = MineKey(site) };
        w.Write(1);
        w.Write(target.Key.ToByteArray());
        w.Write((byte)0);
        WriteTarget(w, site, target, health);
    }

    private static void WriteTarget(BinaryWriter w, MineSite? site, StationaryCharacter target, int health)
    {
        Reference(w, "StardewValley.Monsters.Monster");
        WriteStationaryNpc(w, site?.LocationId ?? "Mine", target, monster: true);
        // The lobby dummy remains harmless. Resistance limits a predicted hoe hit to one.
        w.Write(site == null ? 0 : MineSite.ContactDamage);
        w.Write(health); w.Write(site == null ? MineEncounter.MaxHealth : MineSite.MaxHealth);
        w.Write(site == null ? 0 : 20);
        Zeros(w, 2 * 4 + 2 * 8); // resilience, slipperiness, experience, jitter and misses
        w.Write(false); w.Write(true); w.Write(false);
        StringList(w);
        w.Write(175); // sprite interval
        Zeros(w, 2 + 4 + 1 + 4 + 1 + 4); // focus, wilderness, death event, LOS, rotation, mode, stun
    }

    internal static byte[] MineImpact(MineSite site, NetVersion clock, int hp, bool restore, bool undo)
        => Frame(6, w =>
    {
        w.Write(false);
        w.Write(site.LocationId);
        w.Root(clock, fields =>
        {
            fields.Fields(66, 20);
            var key = MineKey(site);
            var op = hp == 0 ? NetEdit.Remove : restore ? NetEdit.Add : NetEdit.Update;
            fields.Edit(op, default, k => k.Write(key.ToByteArray()), entry =>
            {
                if (restore)
                {
                    WriteTarget(entry, site, MineTarget with
                        { X = (int)site.Target.X, Y = (int)site.Target.Y, Key = key }, hp);
                    return;
                }
                entry.Write(false);
                entry.Block(value =>
                {
                    value.Fields(77, 56);
                    value.Write(undo ? 1 : -1);
                });
            });
        });
    }, HostId);

    internal static byte[] EncounterUpdate(int remaining, NetVersion? version = null) => Frame(6, w =>
    {
        w.Write(false);
        w.Write("Mine");
        w.Root(version ?? new NetVersion((uint)(MineEncounter.MaxHealth - remaining), 0), fields =>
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
