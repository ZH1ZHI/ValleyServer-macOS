using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class DropProtocolTests
{
    private static byte[] Drop(Guid id, int amount, uint tick, long player = 1, FarmScene scene = default)
    {
        var version = new NetVersion(0, tick);
        var predicted = new WorldDropState(id.ToString("N"), scene.Location, new(60, 17), new("wood", amount), player);
        var frame = LobbyProtocol.DropUpdate(id, predicted, version, version, scene);
        BitConverter.GetBytes(player).CopyTo(frame, 1);
        return frame;
    }

    private static int Wood(WorldSnapshot world, long id) => world.Entities!.Inventories
        .Single(i => i.Id == InventoryModel.BackpackId(id)).Slots[0]?.Quantity ?? 0;

    private static async Task Indoor()
    {
        var initial = LobbySnapshot.NewFarm();
        var cabin = new FarmScene(FarmScene.BuildingId(initial.WorldId, true));
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: initial);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        lan.Send(1, WorldProtocolTests.Warp(1, "Cabin", 3, 8, 33));
        lan.Send(1, CabinTests.Move(7, 3, 7));
        var first = Guid.NewGuid();
        lan.Send(1, Drop(first, 2, 12, scene: cabin));
        var correction = await lan.Expect(1, 6);
        Check(DropDelta.Read(correction, -2, cabin)?.Key == first && DropDelta.Read(correction, -2) == null,
            "missing local prediction cleanup");
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 3, 7, 32));
        await lan.Expect(1, 0);
        Check((await engine.InspectAsync()).World.Entities!.Drops.IsEmpty, "unpaired cabin item followed player");
        lan.Send(1, WorldProtocolTests.Warp(1, "Cabin", 3, 8, 33));
        lan.Send(1, CabinTests.Move(9, 3, 7));
        var thrown = Drop(Guid.NewGuid(), 3, 16, scene: cabin);
        lan.Send(1, thrown);
        lan.Send(1, BackpackProtocolTests.Layout(1, new(12, 2), new() { [0] = new("wood", 7) }));
        await lan.Expect(1, 6);
        var canonical = await lan.Expect(1, 6);
        await lan.Expect(1, 0);
        var saved = (await engine.InspectAsync()).World;
        var drop = saved.Entities!.Drops.Single();
        var key = Guid.ParseExact(drop.Id, "N");
        Check(drop.LocationId == "Cabin" && drop.Position == new Position(3, 7) && Wood(saved, 1) == 7 &&
            canonical.AsSpan().IndexOf(key.ToByteArray()) > 0, "forged landing location");
        Console.WriteLine("PASS cabin discard, warp cancels an incomplete pair, authoritative indoor position");

        await lan.Join(2);
        byte[] Remove(FarmScene context, NetVersion clock, NetVersion birth)
        {
            var frame = LobbyProtocol.DropUpdate(key, null, birth, clock, context);
            BitConverter.GetBytes(2L).CopyTo(frame, 1);
            return frame;
        }
        lan.Send(2, WorldProtocolTests.Warp(2, "Farm", 3, 7, 32));
        lan.Send(2, Remove(default, new(0, 1), default));
        lan.Send(2, WorldProtocolTests.Warp(2, "Cabin", 3, 8, 33));
        // The second player knows the drop from the baseline, but is still at the door.
        lan.Send(2, Remove(cabin, new(0, 2), default));
        var restored = await lan.Expect(2, 6, skipOthers: true);
        await lan.Expect(2, 0);
        Check(restored.AsSpan().IndexOf(key.ToByteArray()) > 0 && restored.AsSpan().IndexOf("StardewValley.Debris"u8) > 0 &&
            (await engine.InspectAsync()).World.Entities!.Drops.Single() == drop, "denied pickup removed the object");
        lan.Send(2, Remove(cabin, new(1, 3), default));
        lan.Send(2, CabinTests.Move(10, 3, 8.25f, 2));
        lan.Send(2, Remove(cabin, new(1, 4), new(1, 0)));
        await lan.Expect(2, 0, -2, skipOthers: true);
        saved = (await engine.InspectAsync()).World;
        Check(saved.Entities!.Drops.IsEmpty && Wood(saved, 1) == 7 && Wood(saved, 2) == 13, "indoor pickup conservation");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS cross-map and distant pickup rejected, local debris restored and fresh indoor pickup committed");
    }

    private static async Task ReplacedFarm()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        lan.Send(1, Drop(Guid.NewGuid(), 3, 2));
        var denied = LocationDeltaTests.Till();
        BitConverter.GetBytes(30f).CopyTo(denied, 43);
        lan.Send(1, denied);
        await lan.Expect(1, 6); // remove the speculative debris
        await lan.Expect(1, 3); // replace Farm after the out-of-reach action
        var correction = await lan.Expect(1, 0, -2);
        uint acknowledged = BitConverter.ToUInt32(correction, 26);
        lan.Send(1, BackpackProtocolTests.Layout(1, new(11, acknowledged), new() { [0] = new("wood", 7) }));
        await lan.Expect(1, 0, -2);
        var state = (await engine.InspectAsync()).World;
        Check(state.Entities!.Drops.IsEmpty && Wood(state, 1) == 10,
            "an old map prediction matched a new bag loss");
        Console.WriteLine("PASS a full farm correction cancels a partial discard from the previous root");
    }

    public static async Task Run()
    {
        await ReplacedFarm();
        await Indoor();
        var predicted = Guid.NewGuid();
        var thrown = Drop(predicted, 3, 20);
        var input = DropDelta.Read(thrown, 1);
        Check(input is { Item: { Id: "wood", Quantity: 3 }, Creation.Client: 20 } &&
            DropDelta.Read(thrown, 2) == null, "drop descriptor");
        for (int i = 0; i < thrown.Length; i++)
            Check(DropDelta.Read(thrown.AsSpan(0, i), 1) == null, "truncated drop");
        var invalid = thrown.ToArray();
        invalid[^2] ^= 1;
        Check(DropDelta.Read(invalid, 1) == null, "mismatched object and debris ID");

        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, Drop(Guid.NewGuid(), 5, 10));
        var rollback = await lan.Expect(1, 6);
        Check(rollback[42] == 1, "unpaired prediction was not removed");
        await lan.Expect(1, 0);
        var world = (await engine.InspectAsync()).World;
        Check(Wood(world, 1) == 10 && world.Entities!.Drops.IsEmpty, "unpaired world packet charged inventory");
        lan.Send(1, BackpackProtocolTests.Layout(1, new(11, 2), new() { [0] = new("wood", 5) }));
        await lan.Expect(1, 0);
        world = (await engine.InspectAsync()).World;
        Check(Wood(world, 1) == 10 && world.Entities!.Drops.IsEmpty, "unpaired bag loss");
        Console.WriteLine("PASS dropped packet in either order restores local state without billing the backpack");

        var cost = BackpackProtocolTests.Layout(1, new(20, 3), new() { [0] = new("wood", 7) });
        lan.Send(1, cost);
        lan.Send(1, thrown);
        lan.Send(1, cost);
        lan.Send(1, thrown);
        var deleted = await lan.Expect(1, 6);
        var canonical = await lan.Expect(1, 6);
        await lan.Expect(1, 0);
        var spawn = await lan.Expect(2, 6);
        Check(deleted[42] == 1 && new Guid(deleted.AsSpan(43, 16)) == predicted &&
            canonical.AsSpan(43, 16).SequenceEqual(spawn.AsSpan(43, 16)),
            "predicted debris was not replaced consistently");
        Check(spawn.AsSpan().IndexOf("StardewValley.Debris"u8) > 0, "no debris for second viewer");
        var view = await engine.InspectAsync();
        var drop = view.World.Entities!.Drops.Single();
        Check(drop.Id != predicted.ToString("N") && drop.Item.Quantity == 3 && Wood(view.World, 1) == 7 &&
            drop.Position == new Position(60, 17), "client supplied identity or duplicate billing");
        var actor = view.OnlinePlayers.Single(p => p.PlayerId == 2);
        var maps = await engine.GetActiveMapsAsync(actor.SessionId, actor.PlayerId);
        Check(maps!.Drops.Single() == drop && LobbyProtocol.RefreshFarm(maps).AsSpan().IndexOf("StardewValley.Debris"u8) >= 0,
            "drop missing from baseline");
        Console.WriteLine("PASS paired discard, fresh server identity, replay, remote drop and map resync");

        lan.Send(2, MovementTests.Frame(38, 3840));
        await lan.Expect(2, 6);
        await lan.Expect(2, 0);
        world = (await engine.InspectAsync()).World;
        Check(world.Entities!.Drops.IsEmpty && Wood(world, 1) == 7 && Wood(world, 2) == 13 &&
            !await engine.PickUpStackAsync(actor.SessionId, drop.Id, drop.Version, 12), "duplicate or lost pickup");
        InitialWorld.Validate(world);
        Console.WriteLine("PASS confirmed proximity pickup and stale claim cannot duplicate a world drop");
    }
}
