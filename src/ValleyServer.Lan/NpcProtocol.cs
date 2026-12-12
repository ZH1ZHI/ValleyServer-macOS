namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // Stable across clients, map reloads and server restarts. All art, portraits and
    // local conversation data are resolved by the player's own game installation.
    private sealed record StationaryCharacter(string Name, int X, int Y, Guid Key, bool Female = false, bool Teen = false);

    // Fixed test positions keep the entrance clear and a free tile east of each
    // villager. Only the general store projects a vendor at an active counter.
    private static readonly Dictionary<string, StationaryCharacter> Residents = new(StringComparer.Ordinal)
    {
        ["SeedShop"] = new("Pierre", 4, 17, new("8b40f629-7cbf-46ae-93a7-b4225c5b4dc4")),
        ["Saloon"] = new("Emily", 13, 21, new("203a7c81-9846-462d-9f90-dd0ee8b6f4cb"), Female: true),
        ["FishShop"] = new("Willy", 4, 7, new("526577ae-b30d-4879-8b37-f4adc26cdf81")),
        ["Hospital"] = new("Harvey", 9, 16, new("7c939382-4b3b-40cb-b6a9-9a541d7ca195")),
        ["AnimalShop"] = new("Shane", 12, 17, new("bbd6c91c-c44f-4d43-90a7-534590de9f07")),
        ["Blacksmith"] = new("Clint", 4, 16, new("55491e63-acb6-46e9-865c-e0e7120ef120")),
        ["ScienceHouse"] = new("Demetrius", 5, 21, new("11cc68e0-936e-48c8-bb7d-5c2917fa446f")),
        ["SamHouse"] = new("Sam", 3, 20, new("4a75ff49-2bd3-41c7-a3a8-134ac85664ce"), Teen: true),
        ["HaleyHouse"] = new("Haley", 1, 20, new("1bbac98d-341d-41ff-8a91-5dae5a6bd69a"), Female: true)
    };

    internal static void WriteSceneNpcs(BinaryWriter w, string location, int mineHealth = 0)
    {
        if (location == "Mine" && mineHealth > 0)
        {
            WriteEncounterTarget(w, mineHealth);
            return;
        }
        if (!Residents.TryGetValue(location, out var resident)) { w.Write(0); return; }

        w.Write(1);
        w.Write(resident.Key.ToByteArray());
        w.Write((byte)0); // NetCollection entry version
        Reference(w, "StardewValley.NPC");

        WriteStationaryNpc(w, location, resident, monster: false);
    }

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
        if (location == "SeedShop") { Text(w, "spring"); w.Write(26); }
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
