using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class PresenceTests
{
    public static async Task Run()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: LobbySnapshot.NewFarm());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        var players = (await engine.InspectAsync()).OnlinePlayers;
        var actor = players.Single(p => p.PlayerId == 1);

        async Task<PublicLoadout> Select(uint tick, int slot)
        {
            lan.Send(1, PlayerProtocolTests.Select(1, tick, tick, slot));
            await lan.Expect(1, 0, -2);
            var state = await engine.GetPrivatePlayerStateAsync(actor.SessionId, 1);
            return PublicLoadout.From(state!);
        }

        async Task Marker()
        {
            var frame = LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("marker"); }, 1);
            lan.Send(1, frame);
            Check((await lan.Expect(2, 10, 1)).SequenceEqual(frame), "off-map hand or equipment leak");
        }

        var hoe = PublicLoadout.From((await engine.GetPrivatePlayerStateAsync(actor.SessionId, 1))!);
        lan.Send(2, WorldProtocolTests.Warp(2, "Cabin", 3, 8, 33));
        await lan.Expect(1, 0, 2);
        var wood = await Select(1, 0);
        Check(wood.Hand == new ItemStack("wood", 1), "private stack size");
        await Marker();
        lan.Send(2, WorldProtocolTests.Warp(2, "Farm", 61, 17, 32));
        Check((await lan.Expect(2, 0, 1)).SequenceEqual(LobbyProtocol.PeerMovement(actor, 1, true, hoe, wood)),
            "reunion must include held item in one movement delta");
        await lan.Expect(1, 0, 2);
        var can = await Select(2, 3);
        Check((await lan.Expect(2, 0, 1)).SequenceEqual(LobbyProtocol.PeerItems(1, 2, wood, can)), "local tool selection");
        lan.Send(2, WorldProtocolTests.Warp(2, "Cabin", 3, 8, 33));
        await lan.Expect(1, 0, 2);
        var empty = await Select(3, 9);
        Check(empty == PublicLoadout.Empty, "empty slot");
        await Marker();
        lan.Send(2, WorldProtocolTests.Warp(2, "Farm", 61, 17, 32));
        Check((await lan.Expect(2, 0, 1)).SequenceEqual(LobbyProtocol.PeerMovement(actor, 3, true, can, empty)),
            "stale held tool was not cleared");
        await lan.Expect(1, 0, 2);
        Console.WriteLine("PASS off-map loadout isolation, reunion, local change and slot clearing on one peer clock");

        lan.Send(2, WorldProtocolTests.Warp(2, "Cabin", 3, 8, 33));
        await lan.Expect(1, 0, 2);
        await lan.Drop(2);
        await lan.Expect(1, 19, 2);
        var tool = await Select(4, 2);
        await lan.Join(2, (_, frame) => Check(frame.AsSpan().IndexOf("StardewValley.Tools.Hoe"u8) < 0,
            "off-map rejoin exposed a tool"));
        lan.Send(2, WorldProtocolTests.Warp(2, "Farm", 61, 17, 32));
        Check((await lan.Expect(2, 0, 1)).SequenceEqual(LobbyProtocol.PeerMovement(actor, 1, true, empty, tool)),
            "off-map rejoin reused a stale baseline");
        var viewer = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 2);
        Check((await engine.ExecuteAsync(new RequestResync(viewer.SessionId, 0))).Kind == ResultKind.Applied, "resync");
        await lan.Expect(2, 3);
        await lan.Expect(2, 12);
        await lan.Expect(2, 13);
        await lan.Expect(2, 0, -2);
        Check((await lan.Expect(2, 0, 1)).SequenceEqual(LobbyProtocol.PeerMovement(actor, 2, true, null, tool)),
            "lost position or equipment after a resync");
        Console.WriteLine("PASS off-map rejoin defers equipment and a resync replays the complete public view");
    }
}
