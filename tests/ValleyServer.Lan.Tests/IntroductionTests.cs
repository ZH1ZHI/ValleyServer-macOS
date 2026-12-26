using System.Text;
using System.Xml.Linq;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class IntroductionTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    // Independent offsets for the default 1.6.15 fields. Catch changes which shift the next root.
    public static void Read(byte[] packet, Calendar date, int gold, decimal luck, long? individual = null)
    {
        using var r = new BinaryReader(new MemoryStream(packet));
        Check(r.ReadByte() == 1 && r.ReadInt64() == -2 && r.ReadInt32() == packet.Length - 13, "message 1 header");
        void Root()
        {
            Check(r.ReadByte() == 1 && r.ReadInt64() == 2 && r.ReadUInt16() == 0, "root clock and version");
        }
        Root();
        var host = XElement.Parse(Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32())));
        Check((long?)host.Element("UniqueMultiplayerID") == -2 && (string?)host.Element("homeLocation") == "FarmHouse"
            && (long)host.Descendants("unsignedInt").Single() == date.DayId, "host identity or day");
        r.BaseStream.Position += 1883 + "ValleyServer".Length * 2 + "FarmHouse".Length;
        Root();
        Check(r.ReadString() == "StardewValley.FarmerTeam", "team type");
        long team = r.BaseStream.Position;
        Check(r.ReadInt32() == (individual.HasValue ? 0 : gold), "shared wallet");
        r.BaseStream.Position = team + 178;
        Check(r.ReadBoolean() == individual.HasValue && r.ReadInt32() == (individual.HasValue ? 1 : 0), "wallet mode");
        if (individual.HasValue)
            Check(r.ReadInt64() == individual && r.ReadUInt16() == 0 && r.ReadString() == "Netcode.NetIntDelta"
                && r.ReadInt32() == gold, "personal wallet");
        r.BaseStream.Position += 30;
        Check(r.ReadDouble() == (double)luck, "daily luck");
        r.BaseStream.Position += 3;
        Check(r.ReadBoolean(), "dedicated host");
        r.BaseStream.Position = team + 996 + (individual.HasValue ? 34 : 0);
        Root();
        Check(r.ReadString() == "StardewValley.Network.NetWorldState" && r.ReadInt64() > 0, "world identity");
        r.BaseStream.Position += 17;
        Check(r.ReadInt32() == 4 && r.ReadInt32() == 4, "player limit");
        Check(r.ReadInt32() == date.Year && r.ReadInt16() == date.Season && r.ReadInt32() == date.Day
            && r.ReadInt32() == date.TimeOfDay && r.ReadInt32() == date.DayId, "calendar");
        r.BaseStream.Position += 6;
        Check(r.ReadInt32() == 1 && r.ReadString() == "Default" && r.ReadUInt16() == 0
            && r.ReadString() == "StardewValley.Network.LocationWeather", "weather root");
        Check(r.ReadBoolean(), "forecast absent");
        var forecast = r.ReadString();
        Check(r.ReadBoolean() && r.ReadString().Length > 0, "weather absent");
        r.BaseStream.Position += 13;
        Check(r.ReadBoolean() && r.ReadString() == forecast, "inconsistent weather");
        Check(r.ReadInt32() == 30, "standard bundle count");
        foreach (var bundle in StandardBundles.All)
        {
            int length = 3 * Math.Max(bundle.Items.Length, 1);
            Check(r.ReadInt32() == bundle.Id && r.ReadByte() == 0 && r.ReadInt32() == length,
                "bundle id and ingredient capacity");
            for (int i = 0; i < length; i++) Check(!r.ReadBoolean(), "new world donated an item");
        }
        Check(r.ReadInt32() == 30, "reward flags");
        foreach (var bundle in StandardBundles.All)
            Check(r.ReadInt32() == bundle.Id && r.ReadByte() == 0 && !r.ReadBoolean(), "unexpected reward");
        Check(r.ReadInt32() == 0, "client must load its own definitions");
        r.BaseStream.Position += 58;
        Check(r.ReadInt32() == 2, "farmhand roster");
        for (long id = 1; id <= 2; id++)
        {
            Check(r.ReadInt64() == id && r.ReadInt16() == 0 && r.ReadString() == "StardewValley.Farmer", "roster ref");
            long record = r.BaseStream.Position;
            r.BaseStream.Position += 58;
            Check(r.ReadBoolean(), "member name");
            string name = r.ReadString();
            r.BaseStream.Position += 36;
            Check(r.ReadInt64() == id, "member ID");
            r.BaseStream.Position = record + 1891 + Encoding.UTF8.GetByteCount(name) + "Cabin".Length + "ValleyServer".Length;
        }
        Check(packet.Length - r.BaseStream.Position == 41 &&
            packet.AsSpan().IndexOf("StardewValley.Tools.WateringCan"u8) < 0, "world tail or private inventory");
    }

    public static async Task World()
    {
        var world = LobbySnapshot.NewFarm(playerCount: 2);
        Check(world.Players.All(p => p.ResumeLocationId == "Farm" && p.HomeLocationId == "Cabin"), "new farm landing");
        await using var e = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        var offer = (AvailablePlayers)(await e.DrainOutboundAsync(id)).Single().Payload;
        var first = LobbySnapshot.Project(offer).Players.First();
        Check(first.Resume == new ResumePoint(1, "Farm", new(60, 17)), "resume position");
        await e.ExecuteAsync(new ReservePlayer(id, first.Id, first.ProfileVersion));
        var snapshot = await e.GetEntryMapsAsync(id, first.Id) ?? throw new Exception("missing snapshot");
        var date = new Calendar(2, 2, 17, 1440);
        var state = snapshot.State with { Calendar = date, WalletMode = WalletMode.Separate, Gold = 1234 };
        var bytes = LobbyProtocol.IntroduceServer(snapshot with { State = state });
        Read(bytes, date, 1234, state.Conditions.Luck.Value, first.Id);
        Check((await e.ExecuteAsync(new JoinPlayer(id, first.Id) { ExpectedRevision = snapshot.Revision + 1 })).Error
            == ErrorCode.StaleUpdate && (await e.InspectAsync()).OnlinePlayers.IsEmpty, "stale entry activated");
        Console.WriteLine("PASS new LAN spawn, personal wallet, host date and stale join rejection");
    }
}
