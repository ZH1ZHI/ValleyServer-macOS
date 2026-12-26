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

    public static async Task Run()
    {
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
