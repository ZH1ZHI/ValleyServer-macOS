using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static RetailTests;
using static TestClients;

internal static class RanchBuildTests
{
    internal static WorldSnapshot Carpenter()
    {
        var farm = Farm(15000);
        var bag = Bag(farm);
        return WithBag(farm, bag with { Slots = bag.Slots.Select((s, i) => i >= 5 ? null : s).ToImmutableArray() });
    }

    private static async Task BulkOrder(bool enoughRoom, bool correctPrice)
    {
        var farm = enoughRoom ? Carpenter() : Farm(15000);
        await using var e = await LobbySnapshot.OpenAsync(new Store(), farm);
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await Enter(lan, 1, "ScienceHouse", 8, 20);
        lan.Send(1, Credit(correctPrice ? -3000 : -2999, 1));
        lan.Send(1, Counts(11, 1, (0, 310))); // 10 wood carried, 300 on the cursor
        await lan.Expect(1, 0, LobbyProtocol.HostId, true);
        var saved = (await e.InspectAsync()).World;
        if (enoughRoom && correctPrice)
        {
            var slots = Bag(saved).Slots;
            Check(slots[0]?.Quantity == 99 && slots.Where(i => i?.DefinitionId == "wood")
                .Select(i => i!.Quantity).SequenceEqual([99, 99, 99, 13]) && saved.Wallet.Balance(1) == 12000 &&
                saved.Shop.Purchases.Single() is { ItemId: "wood", Quantity: 300 } &&
                saved.ItemFlows!.Count == 4 && saved.ItemFlows.Select(f => f.Retail!.Id).Distinct().Count() == 1,
                "bulk purchase split or charged more than once");
        }
        else Check(Bag(saved) == Bag(farm) && saved.Wallet == farm.Wallet && saved.Shop == farm.Shop &&
            saved.ItemFlows == farm.ItemFlows, "incomplete space or mismatched price partially committed");
        InitialWorld.Validate(saved);
    }

    public static async Task Run()
    {
        await BulkOrder(true, true);
        await BulkOrder(true, false);
        await BulkOrder(false, true);
        Console.WriteLine("PASS native carpenter order split across four slots, partial capacity and price refusal");
        var farm = Carpenter();
        await using var e = await LobbySnapshot.OpenAsync(new Store(), farm);
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        await Enter(lan, 1, "ScienceHouse", 8, 20);
        async Task Submit(string text, string expected)
        {
            string reply = await Order(lan, 1, text);
            Check(reply.Contains(expected), $"{text} got {reply}");
        }

        await Submit("!buy 388 290 timber", "Purchased");
        await Submit("!buy 390 95 rock", "Purchased");
        await Submit("!build coop 40 20", "blocked");
        await Submit("!build coop 60 40", "Construction started");
        await Submit("!build coop 60 40", "blocked");
        await Submit("!upgrade 60 40", "ResourceBusy");
        var saved = (await e.InspectAsync()).World;
        Check(saved.Entities!.Buildings.Single() is { Kind: BuildingKind.Coop, Project.DaysLeft: 3 } &&
            saved.Wallet.Gold[0] == 6200 && !Bag(saved).Slots.Any(s => s?.DefinitionId is "wood" or "stone"),
            "visible material stacks, one debit and project");
        var frame = await lan.Expect(2, 6, LobbyProtocol.HostId, true);
        var r = NetReader.Frame(frame, 6, LobbyProtocol.HostId, out _);
        Check(!r.Boolean() && r.Match("Farm"u8) && r.Root(NetSchema.Farm, out _).Only(39) &&
            NetDictionary.Single(ref r, out var edit) && edit == NetEdit.Add &&
            new Guid(r.Take(16)) == saved.Entities.Buildings.Single().Id && frame.AsSpan().IndexOf("Coop"u8) > 0,
            "missing farm building delta");
        InitialWorld.Validate(saved);
        Console.WriteLine("PASS carpenter purchases, split materials, reserved cabin, UDP construction and duplicate denial");
    }
}
