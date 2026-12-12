using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class BundleNetworkTests
{
    private static byte[] Note(long player, uint tick, bool acquire = true) => LobbyProtocol.Frame(6, w =>
    {
        w.Write(false); w.Write("CommunityCenter");
        w.Root(new(0, tick), f =>
        {
            f.Fields(60, 54); f.Fields(2, acquire ? 1 : 0);
            if (acquire) { f.Write((byte)1); f.Write(0u); }
            f.Write(acquire ? player : -1L);
        });
    }, player);

    private static byte[] Offer(uint tick, int slot) => LobbyProtocol.Frame(12, w =>
        w.Root(new(0, tick), f =>
        {
            f.Fields(NetSchema.World, 23);
            f.Edit(NetEdit.Update, default, k => k.Write(17), values =>
            {
                int[] changed = slot == 3 ? Enumerable.Range(3, 9).ToArray() : [slot];
                values.Fields(12, changed);
                foreach (int _ in changed) values.Write(true);
            });
        }), 1);

    public static async Task Run()
    {
        var initial = LobbySnapshot.NewFarm();
        var original = RetailTests.Bag(initial);
        var world = RetailTests.WithBag(initial, original with
        {
            Slots = original.Slots.SetItem(8, new("wood", 99)).SetItem(9, new("wood", 99))
                .SetItem(10, new("stone", 99)).SetItem(11, new("cc-709", 10))
        }) with
        {
            Revision = 4, Calendar = new(1, 0, 2, 1000), Shop = ShopState.Fresh(2),
            Conditions = DailyConditions.Create(initial.WorldId, 2),
            TeamFlags = initial.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture")),
            Restoration = initial.Restoration with
            {
                Version = 4, ScrollDays = initial.Restoration.ScrollDays.Add(1, 1).Add(2, 1), Readers = [1, 2]
            }
        };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        foreach (long player in new long[] { 1, 2 })
        {
            await RetailTests.Enter(lan, player, "Town", 53, 22);
            await RetailTests.Enter(lan, player, "CommunityCenter", 14, 24);
        }

        async Task Owner(long viewer, long owner)
        {
            var packet = await lan.Expect(viewer, 6, LobbyProtocol.HostId, true);
            var r = NetReader.Frame(packet, 6, LobbyProtocol.HostId, out _);
            Check(!r.Boolean() && r.String(32) == "CommunityCenter" && r.Root(60, out _).Has(54) &&
                r.Fields(2).Has(0) && r.Int64() == owner && r.End, "wrong room owner");
        }
        lan.Send(1, Note(1, 1));
        await Owner(1, 1); await Owner(2, 1);
        lan.Send(2, Note(2, 1));
        await Owner(2, 1);

        // Slot zero contains only ten wood. Do not lose it, advance progress
        // or lock out later valid contributions in this same menu.
        lan.Send(1, Offer(1, 0));
        lan.Send(1, BackpackProtocolTests.Layout(1, new(10, 1), new() { [0] = null }));
        var repair = NetReader.Frame(await lan.Expect(1, 0, LobbyProtocol.HostId, true), 0, LobbyProtocol.HostId, out _);
        Check(repair.Int64() == 1, "wrong correction recipient");
        Check(repair.Root(NetSchema.Farmer, out var ack).Has(39), "partial donation not corrected");
        var rejected = (await engine.InspectAsync()).World;
        Check(rejected.Restoration.Slots.IsEmpty && RetailTests.Bag(rejected).Slots[0] == original.Slots[0],
            "insufficient wood was consumed");
        for (int i = 0; i < 4; i++)
        {
            var withdrawal = BackpackProtocolTests.Layout(1, new((uint)(11 + i), ack.Client), new() { [8 + i] = null });
            var bit = Offer((uint)(2 + i), i);
            lan.Send(1, i % 2 == 0 ? withdrawal : bit);
            lan.Send(1, i % 2 == 0 ? bit : withdrawal);
            await Until(async () => (await engine.InspectAsync()).World.Restoration.Slots
                .GetValueOrDefault(17, []).Length == i + 1);
            var peer = await lan.Expect(2, 12, LobbyProtocol.HostId, true);
            var r = NetReader.Frame(peer, 12, LobbyProtocol.HostId, out _);
            Check(r.Root(NetSchema.World, out var clock).Has(23) && clock.Client == 0,
                "peer inherited another player's acknowledgement");
            var progress = (await engine.InspectAsync()).World.Restoration;
            Check(peer.SequenceEqual(LobbyProtocol.BundleProgress(clock, StandardBundles.Find(17)!, progress)) &&
                progress.Slots[17].SequenceEqual(Enumerable.Range(0, i + 1)), "peer progress mismatch");
        }
        var after = (await engine.InspectAsync()).World;
        Check(after.Restoration.Completed(17) && after.ItemFlows!.Select(flow => flow.Item.Quantity)
            .SequenceEqual([99, 99, 99, 10]), "wrong number of donated items");
        lan.Send(1, Note(1, 2, acquire: false));
        await Owner(2, -1);
        lan.Send(2, Note(2, 2));
        await Owner(2, 2);
        Console.WriteLine("PASS concurrent room ownership, refusal, four consecutive deposits, peer progress and release");
    }
}
