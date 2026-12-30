using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static readonly StationaryCharacter BusDriver =
        new("Pam", 21, 10, new("4b24cca8-2c56-4776-8615-d71083dcdec5"), Female: true);

    internal static void WriteSceneNpcs(BinaryWriter w, string location, Calendar date, DailyConditions conditions,
        int mineHealth = 0, bool busReady = false, Position? minePosition = null)
    {
        if (mineHealth > 0 && (location == "Mine" || MineSite.At(location) != null))
        {
            WriteEncounterTarget(w, mineHealth, MineSite.At(location), minePosition);
            return;
        }
        var residents = location == "BusStop" && busReady && PassengerRoute.PamOnDuty(date)
            ? [BusDriver] : ResidentSchedule.ResidentsAt(location, date, conditions);
        w.Write(residents.Length);
        foreach (var resident in residents)
        {
            w.Write(resident.Key.ToByteArray());
            w.Write((byte)0); // NetCollection entry version
            Reference(w, "StardewValley.NPC");
            WriteStationaryNpc(w, location, resident, monster: false);
        }
    }

    internal static byte[] DriverShift(uint tick, bool arriving, NetVersion created) => Frame(6, w =>
    {
        w.Write(false);
        w.Write("BusStop");
        w.Root(new(tick, 0), fields =>
        {
            fields.Fields(44, 20);
            fields.Edit(arriving ? NetEdit.Add : NetEdit.Remove, created, key => key.Write(BusDriver.Key.ToByteArray()), entry =>
            {
                Reference(entry, "StardewValley.NPC");
                WriteStationaryNpc(entry, "BusStop", BusDriver, monster: false);
            });
        });
    }, HostId);

    // The collection key and entry version come from the scene baseline. Update
    // only the position field, leaving active dialogue and client references intact.
    internal static byte[] ResidentMove(string location, StationaryCharacter resident, uint tick) =>
        CharacterMove(location, resident, new(tick, 0), location is "SeedShop" or "FishShop" ? 46 : 44, 55);

    private static byte[] CharacterMove(string location, StationaryCharacter resident, NetVersion clock,
        int sceneFields, int characterFields) =>
        Frame(6, w =>
        {
            w.Write(false);
            w.Write(location);
            w.Root(clock, fields =>
            {
                fields.Fields(sceneFields, 20);
                fields.Edit(NetEdit.Update, default, key => key.Write(resident.Key.ToByteArray()), entry =>
                {
                    entry.Write(false);
                    entry.Block(value =>
                    {
                        value.Fields(characterFields, 1); // Character.position
                        value.Fields(NetSchema.Position, 0);
                        value.Write(resident.X * 64f);
                        value.Write(resident.Y * 64f);
                    });
                });
            });
        }, HostId);

    private static void WriteStationaryNpc(BinaryWriter w, string location, StationaryCharacter profile, bool monster)
    {
        float x = profile.X * 64, y = profile.Y * 64;
        string name = profile.Name;
        Reference(w, "StardewValley.AnimatedSprite");
        Text(w, (monster ? @"Characters\Monsters\" : @"Characters\") + name);
        w.Write(16); w.Write(monster ? 24 : 32);
        w.Write(x); w.Write(y); w.Write(false);
        w.Write(2); w.Write(2); w.Write(0f); // facing, speed, added speed
        Text(w, name); w.Write(1f);
        Text(w, location); w.Write(false);
        w.Write(false); w.Write(false);
        w.Write(-1); w.Write(0); w.Write(false);
        Zeros(w, 9); // no target farmer
        w.Write(!monster);
        Zeros(w, 4 + 4); // character flags, mod data

        // 1.6.15 villager fields. No running schedule, route or relationship events.
        if (!monster && ResidentProfile.Find(name) is { } resident)
        {
            Text(w, resident.SeasonName);
            w.Write(resident.Day);
        }
        else { w.Write(false); w.Write(0); }
        Zeros(w, 4 + 4); // animation flags and movement threshold
        w.Write(profile.Teen ? 1 : 0);
        Zeros(w, 3 * 4); // disposition
        w.Write((short)(profile.Female ? 1 : 0)); w.Write(!monster);
        Zeros(w, 3); // sleeping, hidden shadow, invisible
        if (monster) w.Write(false); else Text(w, location);
        w.Write(x); w.Write(y);
        Zeros(w, 4 + 4); // removal event, route flags and messages
        w.Write(-1); // last movie
        ObjectList(w, "StardewValley.MarriageDialogueReference");
        Zeros(w, 2 + 3 + 2); // dialogue reference, flags, schedule names
        w.Write(true); w.Write(false); w.Write(false); // rested, island outfit, pathfinding
    }
}
