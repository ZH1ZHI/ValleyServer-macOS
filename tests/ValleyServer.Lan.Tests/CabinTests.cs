using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class CabinTests
{
    private static byte[] Place(FarmScene scene, Position pos, uint tick)
    {
        var clock = new NetVersion(0, tick);
        var frame = LobbyProtocol.ChestUpdate(new(scene.Location, pos, null), NetEdit.Add, clock, clock, scene: scene);
        BitConverter.GetBytes(1L).CopyTo(frame, 1);
        return frame;
    }

    internal static byte[] Move(uint tick, float x, float y, long player = 1) => LobbyProtocol.Frame(0, w =>
    {
        w.Write(player);
        w.Root(new(tick, 1), b =>
        {
            b.Fields(NetSchema.Farmer, 1);
            b.Fields(NetSchema.Position, 0);
            b.Write(x * 64); b.Write(y * 64);
        });
    }, player);

    private static byte[] Hit(bool indoors, int x, int y) => LobbyProtocol.Frame(32, w =>
    {
        w.Write((byte)0);
        w.Write(indoors);
        w.Write(indoors ? "Cabin" : "Farm");
        w.Write(x); w.Write(y);
        w.Write(0f); w.Write(0f);
        w.Write(0); w.Write(0); w.Write(2);
        w.Write(false); w.Write(true); w.Write(false);
    }, 1);

    private static void Contract()
    {
        // Color-only edit serialized by the installed 1.6.15 client for our test world.
        var world = Guid.Parse("00000000-0000-0000-0000-000000000140");
        var home = new FarmScene(FarmScene.BuildingId(world, true));
        var delta = Convert.FromHexString(
            "020000000001000000005700000033000000008000000001D935549850889259BF82C4B505171F6E" +
            "003800000000330000001B0200000000290000003500000100000000000100004040000040400012" +
            "000000000D0000003E0000000000400000213243FF");
        var frame = LobbyProtocol.Frame(6, w => { w.Write(false); w.Write("Farm"); w.Write(delta); }, 1);
        Check(ChestDelta.Read(frame, 1, home) is { Tile: { X: 3, Y: 3 }, Action: ChestAction.Color, Color: 0x213243 } &&
            ChestDelta.Read(frame, 2, home) == null && ChestDelta.Read(frame, 1) == null &&
            ChestDelta.Read(frame, 1, new(FarmScene.BuildingId(world, false))) == null, "building identity");
        for (int length = 0; length < frame.Length; length++)
            Check(ChestDelta.Read(frame.AsSpan(0, length), 1, home) == null, "short cabin edit");
        int key = frame.AsSpan().IndexOf(home.CabinId!.Value.ToByteArray());
        foreach (int offset in new[] { 0, 16, 17, 21, 22, 27, 31, 32, 36, 39 })
        {
            var bad = frame.ToArray();
            bad[key + offset] ^= 1;
            Check(ChestDelta.Read(bad, 1, home) == null, $"invalid interior field at +{offset}");
        }
        Check(ChestDelta.Read(Place(home, new(12, 3), 2), 1, home) == null &&
            ChestHit.Read(Hit(true, 3, 3), 1) == null && ChestHit.Read(Hit(false, 3, 3), 1, "Cabin") == null,
            "cabin bounds and tool context");
        Console.WriteLine("PASS original cabin edit, nested reference boundaries, building and location binding");
    }

    public static async Task Run()
    {
        Contract();
        var world = LobbySnapshot.NewFarm();
        world = world with { Players = world.Players.Select(p => p with { ResumePosition = new(3, 4) }).ToImmutableArray() };
        var home = new FarmScene(FarmScene.BuildingId(world.WorldId, true));
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        var tile = new Position(3, 3);
        lan.Send(1, Place(default, tile, 5));
        await lan.Expect(1, 0);
        lan.Send(1, WorldProtocolTests.Warp(1, "Cabin", 3, 8, 33));
        lan.Send(1, Move(10, 3, 7));
        lan.Send(1, Move(11, 3, 4));
        lan.Send(1, Hit(false, 3, 3));
        lan.Send(1, Hit(true, 3, 3));
        var removed = await lan.Expect(1, 6);
        var added = await lan.Expect(1, 6);
        await lan.Expect(1, 0);
        var after = (await engine.InspectAsync()).World;
        var chests = after.Entities!.Chests;
        Check(chests.Single(c => c.LocationId == "Farm").Position == tile &&
            chests.Single(c => c.Id == "starter").Position == new Position(3, 2) &&
            removed.AsSpan().IndexOf(home.CabinId!.Value.ToByteArray()) > 0 &&
            added.AsSpan().IndexOf("StardewValley.Objects.Chest"u8) > 0, "indoor push affected farm");
        Console.WriteLine("PASS overlapping coordinates in separate scenes, actor-bound push and unchanged outdoor chest");

        lan.Send(1, Move(12, 3, 8));
        lan.Send(1, Place(home, new(4, 8), 7));
        var undo = await lan.Expect(1, 6);
        await lan.Expect(1, 0);
        Check(ChestDelta.Read(undo, -2, home) is { Action: ChestAction.Remove, Tile: { X: 4, Y: 8 } } &&
            (await engine.InspectAsync()).World.Entities!.Chests.Length == 2, "bed not protected or prediction retained");
        lan.Send(1, Move(13, 2, 8));
        lan.Send(1, Place(home, new(3, 8), 8));
        await lan.Expect(1, 0);
        Check((await engine.InspectAsync()).World.Entities!.Chests.Length == 3, "failed interior placement");
        lan.Send(1, Hit(true, 3, 8));
        await lan.Expect(1, 6);
        await lan.Expect(1, 0);
        lan.Send(1, Move(14, 2, 11));
        lan.Send(1, Place(home, new(3, 11), 9));
        await lan.Expect(1, 6);
        await lan.Expect(1, 0);
        after = (await engine.InspectAsync()).World;
        Check(after.Entities!.Chests.Length == 2 &&
            after.Entities.Inventories.Single(i => i.Id == "player:1").Slots[4] is { Quantity: 1 },
            "empty chest recovery beside bed, door protection or item conservation");
        InitialWorld.Validate(after);
        Console.WriteLine("PASS interior placement, empty chest recovery, bed and door exclusion, predicted edit rollback");
    }
}
