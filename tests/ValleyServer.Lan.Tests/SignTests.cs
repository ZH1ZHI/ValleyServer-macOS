using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class SignTests
{
    private static readonly WorldObjectState Sign = new("marker", "Farm", new(60, 18), new("sign", 1));

    private static byte[] Show(string? item, uint tick, uint acknowledged)
    {
        var sign = Sign with { Display = item == null ? null : new(item, ItemQuality.Normal, 0) };
        var bytes = LobbyProtocol.FarmObjectUpdate(sign, NetEdit.Update, new(acknowledged, tick), default);
        BitConverter.GetBytes(1L).CopyTo(bytes, 1);
        return bytes;
    }

    public static async Task Run()
    {
        var first = Show("tool", 1, 0);
        Check(FarmObjectDelta.Read(first, 1) is { Action: ObjectAction.Display, Icon: { Id: "tool", Quantity: 1 } },
            "display edit");
        var bad = Show("chest", 2, 1);
        bad[^4] = 1;
        Check(FarmObjectDelta.Read(bad, 1) == null && FarmObjectDelta.Read(first, 2) == null, "forged type or player");
        for (int n = 0; n < first.Length; n++)
            Check(FarmObjectDelta.Read(first.AsSpan(0, n), 1) == null, "truncated icon");

        var world = LobbySnapshot.NewFarm();
        world = world with { Entities = world.Entities! with { Objects = [Sign] } };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);

        async Task Expect(long viewer, uint sent, string? item)
        {
            var packet = await lan.Expect(viewer, 6, -2);
            var delta = FarmObjectDelta.Read(packet, -2);
            Check(delta is { Action: ObjectAction.Display } && delta.Clock.Host == sent && delta.Icon?.Id == item,
                "wrong sign reference, clock or image");
        }

        lan.Send(1, first);
        lan.Send(1, first);
        await Expect(1, 1, "tool");
        await Expect(2, 1, "tool");
        lan.Send(1, Show("wood", 2, 1)); // not held
        await Expect(1, 2, "tool");
        lan.Send(1, Show(null, 3, 1)); // did not see the preceding correction
        await Expect(1, 3, "tool");
        Check((await engine.InspectAsync()).World.Entities!.Objects.Single().Version == 1, "invalid edit committed");
        lan.Send(1, Show(null, 4, 3));
        await Expect(1, 4, null);
        await Expect(2, 2, null);
        var events = (await engine.EventsAsync()).Select(e => e.Payload).OfType<SignDisplayChanged>().ToArray();
        Check(events is [{ Before.Display: null, After.Display.DefinitionId: "tool" },
            { Before.Display.DefinitionId: "tool", After.Display: null }], "sign event order");
        Console.WriteLine("PASS sign icon, stale correction, replay, held item, display type and two-viewer clear");
    }
}
