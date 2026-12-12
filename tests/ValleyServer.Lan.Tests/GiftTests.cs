using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class GiftTests
{
    private static readonly ItemStack Wood = new("wood", 1);

    private static byte[] From(long player, byte[] bytes)
    {
        BitConverter.GetBytes(player).CopyTo(bytes, 1);
        return bytes;
    }

    private static byte[] Offer(uint tick, uint ack = 0, ItemStack? gift = null) =>
        From(1, LobbyProtocol.GiftOffer(new(ack, tick), 1, 2, gift ?? Wood));

    private static byte[] Respond(uint tick, uint ack, NetVersion creation, GiftEdit action = GiftEdit.Accept) =>
        From(2, LobbyProtocol.GiftReply(new(ack, tick), creation, 1, action));

    private static WorldSnapshot Start()
    {
        var world = LobbySnapshot.NewFarm();
        var entities = world.Entities!;
        var bag = entities.Inventories.Single(i => i.Id == "player:1");
        return world with { Entities = entities with
            { Inventories = entities.Inventories.Replace(bag, bag with { ActiveSlot = 0 }) } };
    }

    private static int Quantity(WorldSnapshot w, long id) =>
        w.Entities!.Inventories.Single(b => b.Id == InventoryModel.BackpackId(id)).Slots[0]!.Quantity;

    public static async Task Run()
    {
        var offer = Offer(11);
        var accept = Respond(5, 1, new(1, 0));
        Check(GiftDelta.Read(offer, 1) is { Sender: 1, Recipient: 2, Edit: GiftEdit.Offer, Item.Id: "wood" } &&
            GiftDelta.Read(accept, 2) is { Sender: 1, Edit: GiftEdit.Accept } &&
            GiftDelta.Read(accept, 1) == null && GiftDelta.Read(offer, 2) == null &&
            GiftDelta.Read(Respond(5, 1, new(2, 0)), 2) == null, "gift identity or reference version");
        foreach (var frame in new[] { offer, accept })
            for (int n = 0; n < frame.Length; n++)
                Check(GiftDelta.Read(frame.AsSpan(0, n), frame == offer ? 1 : 2) == null, "partial gift");
        var invalid = offer.ToArray();
        invalid[^3] = 1;
        Check(GiftDelta.Read(invalid, 1) == null && GiftDelta.Read(From(1, accept.ToArray()), 1) == null,
            "pre-cancelled or self-accepted offer");
        Console.WriteLine("PASS gift descriptors, invitation keys, actor binding and truncated or forged responses");

        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: Start());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, offer);
        lan.Send(1, offer);
        Check((await lan.Expect(2, 13, -2)).SequenceEqual(LobbyProtocol.GiftOffer(new(1, 0), 1, 2, Wood)),
            "wrong recipient view");
        var before = await engine.InspectAsync();
        Check(before.Invitations.Length == 1 && Quantity(before.World, 1) == 10 && Quantity(before.World, 2) == 10,
            "gift charged before confirmation");
        var guest = before.OnlinePlayers.Single(p => p.PlayerId == 2);
        await engine.ExecuteAsync(new RequestResync(guest.SessionId, 0));
        await lan.Expect(2, 3);
        Check((await lan.Expect(2, 13)).SequenceEqual(LobbyProtocol.GiftRemoval(new(2, 0), new(1, 0), 1)),
            "old invitation not removed");
        Check((await lan.Expect(2, 13)).SequenceEqual(LobbyProtocol.GiftOffer(new(3, 0), 1, 2, Wood)),
            "pending gift missing on resync");
        await lan.Expect(2, 12);
        await lan.Expect(2, 13);
        await lan.Expect(2, 0, -2);
        await lan.Expect(2, 0, 1);
        lan.Send(2, accept); // An old menu confirmed after resync.
        var current = Respond(6, 4, new(3, 0));
        lan.Send(2, current);
        lan.Send(2, current);
        Check((await lan.Expect(1, 13)).SequenceEqual(
            LobbyProtocol.GiftReply(new(1, 11), new(0, 11), 1, GiftEdit.Accept)), "sender response");
        Check((await lan.Expect(2, 13)).SequenceEqual(LobbyProtocol.GiftRemoval(new(5, 6), new(3, 0), 1)),
            "stale acceptance changed state");
        foreach (long player in new long[] { 1, 2 }) await lan.Expect(player, 0, -2);
        lan.Send(1, Offer(12, 1));
        Check((await lan.Expect(1, 13)).SequenceEqual(
            LobbyProtocol.GiftReply(new(2, 12), new(1, 12), 1, GiftEdit.Reject)), "daily limit");
        var result = await engine.InspectAsync();
        Check(Quantity(result.World, 1) == 9 && Quantity(result.World, 2) == 11 && result.Invitations.IsEmpty &&
            result.World.Bonds is [{ Points: 10, WeeklyGifts: 1 }] &&
            (await engine.EventsAsync()).Count(e => e.Payload is PlayerGiftTransferred) == 1, "gift conservation");
        InitialWorld.Validate(result.World);
        Console.WriteLine("PASS gift resync, stale old reply ignored, one transfer on acceptance, duplicate and daily limit");
        await Cancel();
    }

    private static async Task Cancel()
    {
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: Start());
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, Offer(1, 0, new("stone", 1)));
        await lan.Expect(1, 13);
        lan.Send(1, Offer(2, 1, new("wood", 10)));
        await lan.Expect(1, 13);
        Check((await engine.PendingGiftIdsAsync()).Count == 0, "not held or invalid stack");
        lan.Send(1, Offer(3, 2));
        await lan.Expect(2, 13);
        lan.Send(1, From(1, LobbyProtocol.GiftReply(new(2, 4), new(2, 3), 1, GiftEdit.Cancel)));
        Check((await lan.Expect(1, 13)).SequenceEqual(LobbyProtocol.GiftReply(new(3, 4), new(2, 3), 1, GiftEdit.Confirm)),
            "cancel confirmation");
        await lan.Expect(2, 13);
        lan.Send(1, Offer(5, 3));
        await lan.Expect(2, 13);
        lan.Send(2, Respond(5, 3, new(3, 0), GiftEdit.Reject));
        await lan.Expect(2, 13);
        Check((await lan.Expect(1, 13)).SequenceEqual(LobbyProtocol.GiftReply(new(4, 5), new(3, 5), 1, GiftEdit.Reject)),
            "rejected reply");
        lan.Send(1, Offer(6, 4));
        await lan.Expect(2, 13);
        await engine.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        await lan.Expect(2, 13, -2, true);
        await lan.Expect(1, 13, -2, true);
        Check((await engine.PendingGiftIdsAsync()).Count == 0, "expired invite");
        lan.Send(1, Offer(7, 5));
        await lan.Expect(2, 13, -2, true);
        await lan.Drop(2);
        await lan.Expect(1, 19, 2, true);
        await lan.Expect(1, 13, -2);
        var view = await engine.InspectAsync();
        Check(view.Invitations.IsEmpty && view.World.Bonds.IsEmpty && Quantity(view.World, 1) == 10 &&
            Quantity(view.World, 2) == 10, "failed or expired offer charged the bag");
        Console.WriteLine("PASS gift quality and quantity, sender cancellation, rejection, expiry and disconnect conserve stock");
    }
}
