using System.Text;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class MapTests
{
    private static void Check(bool value, string detail)
    {
        if (!value) throw new Exception(detail);
    }

    private static BinaryReader Open(byte[] frame, string kind, string asset, string name)
    {
        var r = new BinaryReader(new MemoryStream(frame));
        Check(r.ReadByte() == 3 && r.ReadInt64() == 0 && r.ReadInt32() == frame.Length - 13, "location frame");
        Check(!r.ReadBoolean(), "premature scene change");
        Check(r.ReadByte() == 1 && r.ReadInt64() == 2 && r.ReadUInt16() == 0, "root header");
        Check(r.ReadString() == kind && r.ReadBoolean() && r.ReadString() == asset, "client map asset");
        Check(!r.ReadBoolean() && r.ReadBoolean() && r.ReadString() == name, "location identity");
        return r;
    }

    public static void Farm(byte[] frame)
    {
        using var r = Open(frame, "StardewValley.Farm", @"Maps\Farm", "Farm");
        Check(frame.AsSpan().IndexOf("StardewValley.Locations.Cabin"u8) > 0 &&
              frame.AsSpan().IndexOf(@"Maps\FarmHouse"u8) > 0, "missing interior");
        Check(frame.AsSpan().IndexOf("StardewValley.Objects.Chest"u8) > 0, "missing chest");
        Check(!Encoding.UTF8.GetString(frame).Contains("chest:starter"), "inventory id leaked");
    }

    public static async Task Scope()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store());
        var session = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(session));
        Check(await engine.GetEntryMapsAsync(session, 1) == null, "unreserved session");
        await engine.ExecuteAsync(new ReservePlayer(session, 1, 0));
        Check(await engine.GetEntryMapsAsync(session, 2) == null, "wrong player");
        var snapshot = await engine.GetEntryMapsAsync(session, 1) ?? throw new Exception("missing entry maps");
        Check(snapshot.Locations.Select(l => l.Id).SequenceEqual(["Cabin", "Farm"]) &&
            snapshot.Chests is [{ LocationId: "Cabin", Position: { X: 3, Y: 3 } }], "wrong map scope");
        var frame = LobbyProtocol.IntroduceLocations(snapshot).Single();
        Farm(frame);
        const int cabinExit = 42;
        Check(frame.Length == 13 + 1 + 529 + 1272 + 365 + cabinExit, $"farm, cabin or chest field layout changed ({frame.Length})");
        await engine.ExecuteAsync(new LeavePlayer(session));
        Check(await engine.GetEntryMapsAsync(session, 1) == null, "closed session");
        Console.WriteLine("PASS reservation scope, nested cabin and public chest");

        var changed = snapshot with
        {
            Locations = [..snapshot.Locations, new("Town", 100, 100, false), new("Other", 10, 10, true)],
            Chests = [new("Cabin", new(3, 3), 0x3366cc)],
            Soil = [new("Farm", new(13, 22), 1, false, 0), new("Farm", new(12, 23), 1, true, 0),
                new("Farm", new(80, 0), 1, false, 0), new("Farm", new(0, 65), 1, true, 0)]
        };
        var frames = LobbyProtocol.IntroduceLocations(changed).ToArray();
        Check(frames.Length == 2 && frames[0].Length == frame.Length + 2 * 67, "bounds or unsupported location");
        Check(frames[0].AsSpan().IndexOf(new byte[] { 0x33, 0x66, 0xcc, 0xff }) > 0, "chest tint");
        using var farm = Open(frames[0], "StardewValley.Farm", @"Maps\Farm", "Farm");
        farm.BaseStream.Position = 13 + 1 + 30 + 160;
        Check(farm.ReadInt32() == 2, "terrain count");
        foreach (var (x, y, state) in new[] { (13,22,0), (12,23,1) })
        {
            Check(farm.ReadSingle() == x && farm.ReadSingle() == y && farm.ReadUInt16() == 0, "soil coordinate");
            Check(farm.ReadString() == "StardewValley.TerrainFeatures.HoeDirt" &&
                farm.ReadInt32() == 0 && farm.ReadInt16() == 0 && farm.ReadInt32() == state, "soil state");
            Check(!farm.ReadBoolean() && farm.ReadInt64() == -1, "soil tail");
        }
        using var town = Open(frames[1], "StardewValley.Locations.Town", @"Maps\Town", "Town");
        Check(frames[1].Length == 13 + 1 + 396, "town layout");
        Console.WriteLine("PASS map whitelist, tile bounds, dry and watered soil, tint and Town");
    }
}
