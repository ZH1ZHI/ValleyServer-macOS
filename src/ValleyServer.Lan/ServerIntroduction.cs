using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // Playable roster IDs are positive. This host is a transport identity only.
    internal const long HostId = -2;

    public static byte[] IntroduceServer(EntryMapSnapshot snapshot, int worldMineDepth = 0,
        PrivatePlayerState? owner = null) => Frame(1, w =>
    {
        // Three consecutive full roots, without per-root length prefixes.
        RootHeader(w);
        WritePreview(w, new FarmhandPreview(HostId, ServerName, "FarmHouse", 2), Math.Min(int.MaxValue, snapshot.State.Calendar.DayId),
            centerIntroduced: snapshot.State.CenterIntroduced, hostProgress: snapshot.State.Restoration);
        RootHeader(w);
        Reference(w, "StardewValley.FarmerTeam");
        WriteTeam(w, snapshot.State, owner);
        RootHeader(w);
        Reference(w, "StardewValley.Network.NetWorldState");
        WriteWorld(w, snapshot.WorldId, snapshot.State, Region(snapshot.ResumeLocationId), snapshot.Members,
            Math.Max(worldMineDepth, snapshot.State.DeepestMineFloor));
    }, HostId);

    private static void RootHeader(BinaryWriter w, uint hostTick = 0)
    {
        w.Write((byte)1); // viewer index
        new NetVersion(hostTick, 0).Write(w, root: true);
    }

    private static void WriteTeam(BinaryWriter w, EntryWorldState state, PrivatePlayerState? owner)
    {
        bool separate = state.WalletMode == WalletMode.Separate;
        int gold = (int)Math.Min(int.MaxValue, state.Gold);
        w.Write(separate ? 0 : gold);
        Zeros(w, 4 * 4); // lifetime earnings, proposals, luau and grange
        w.Write(-1L);
        Zeros(w, 4 + 5); // relationships and witnessed lock
        w.Write(-1L);
        ObjectList(w, "StardewValley.MovieInvitation");
        w.Write(-1L);
        w.Write(separate);
        w.Write(separate ? 1 : 0);
        if (separate)
        {
            w.Write(state.PlayerId);
            w.Write((byte)0); // dictionary version
            Reference(w, "Netcode.NetIntDelta");
            w.Write(gold);
        }
        w.Write(0); w.Write((short)0); // farmers and sleep announcements
        w.Write(-1L); // no theater
        w.Write(1); Zeros(w, 3 * 4); // rerun week, update day, broadcast mail, construction
        w.Write((double)state.Conditions.Luck.Value);
        Zeros(w, 3); // monsters, legacy randomness, chat cheats
        w.Write(true); // dedicated host
        ObjectList(w, "StardewValley.Minigames.NetLeaderboardsEntry");
        w.Write(10); // leaderboard capacity
        w.Write(0); // cellars
        w.Write(state.Cart.Length + state.PurchasedRanchTools.Length);
        foreach (var item in ShopStockBook.Rows(state.PlayerId, state.Cart, state.PurchasedRanchTools))
        {
            w.Write(item.Key);
            w.Write((byte)0);
            w.Write(item.Remaining);
        }
        Zeros(w, 4 * 4 + 2); // four status lists and building permission
        WriteJournal(w, state.PlayerId, owner);
        w.Write(0); w.Write(-1L); w.Write(-1L); // donations and locks
        w.Write(0); // limited drops
        ObjectList(w, OrderType);
        w.Write(0); w.Write(-1L); w.Write(-1L); // order types and locks
        Zeros(w, 3 * 4); // completed orders, Leo event and nut tracker
        StringList(w); StringList(w);
        Zeros(w, 1 + 8 + 4); // lost items, global storage and shrine switches
        StringList(w);
        Zeros(w, 1 + 3 * 4); // perfection and festival records
    }

    private static void WriteWorld(BinaryWriter w, Guid worldId, EntryWorldState state, WeatherRegion region,
        IReadOnlyList<FarmMember> members, int worldMineDepth)
    {
        w.Write(TravelingCart.GameId(worldId));
        w.Write((short)0); // privacy
        w.Write(0); w.Write(false); w.Write((short)0); // standard farm, no mod, default chests
        int difficulty = state.Difficulty == DungeonDifficulty.Challenge ? 1 : 0;
        w.Write(difficulty); w.Write(difficulty);
        w.Write(state.PlayerLimit); w.Write(state.PlayerLimit);
        WriteDate(w, state.Calendar);
        w.Write(-1); w.Write(false); w.Write(false); // visits and pause flags
        var weather = state.Conditions.Regions[region];
        w.Write(1); w.Write("Default"); w.Write((byte)0);
        Reference(w, "StardewValley.Network.LocationWeather");
        WriteWeather(w, weather);
        WriteWeatherFlags(w, weather.Today.Kind);
        Text(w, WeatherName(weather.Forecast.Kind));
        WriteOfferings(w, state.Restoration);
        w.Write(2); w.Write((short)0); w.Write(-1); // raccoon bundles and season
        Zeros(w, 3); w.Write(worldMineDepth); w.Write(-1); // island flags, deepest floor, no active special order
        Zeros(w, 8); // museum and lost books
        w.Write(state.Walnuts); w.Write(state.WalnutsFound);
        Zeros(w, 1 + 5 * 4); // coconut, buried nuts and counters
        // NetFarmerRef resolves identities by enumerating farmhandData, even
        // for online players who already have a peer root. These are plain
        // NetRef<Farmer> entries, without a NetFarmerRoot XML section.
        w.Write(members.Count);
        foreach (var member in members)
        {
            w.Write(member.Id);
            w.Write((byte)0);
            Reference(w, "StardewValley.Farmer");
            WriteFarmerFields(w, new(member.Id, member.Name, member.Home, 2));
        }
        w.Write(1); Text(w, "Farm");
        Zeros(w, 5 * 4); // builders, festivals, flags, visitors and trash
        Zeros(w, 2 + 2 + 1 + 4 + 2); // dish, quest, parrot, raccoon day, bus and clocks
    }

    private static void WriteWeatherFlags(BinaryWriter w, WeatherKind kind)
    {
        w.Write(kind is WeatherKind.Rain or WeatherKind.Storm);
        w.Write(kind == WeatherKind.Snow);
        w.Write(kind == WeatherKind.Storm);
        w.Write(kind == WeatherKind.Wind);
    }

    private static string WeatherName(WeatherKind kind) => kind switch
    {
        WeatherKind.Sunny => "Sun", WeatherKind.Wind => "Wind", _ => kind.ToString()
    };
}
