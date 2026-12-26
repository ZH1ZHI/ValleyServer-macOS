using ValleyServer.Lan;
using ValleyServer.Standalone;
using static RetailTests;
using static TestClients;

internal static class WorkshopProtocolTests
{
    private static void Flavors()
    {
        foreach (string id in Workshop.Flavors.Keys)
        {
            var stack = new ItemStack(id, 3);
            Check(LobbyProtocol.Mapped(stack), $"not mapped {id}");
            using var buffer = new MemoryStream();
            LobbyProtocol.WriteItem(new BinaryWriter(buffer), stack, default);
            var bytes = buffer.ToArray();
            var reader = new NetReader(bytes);
            Check(LobbyProtocol.ReadHint(ref reader, default, out var hint) && hint == ItemHint.From(stack) && reader.End,
                $"unrecognised {id}");
            var shortItem = new NetReader(bytes.AsSpan(0, bytes.Length - 1));
            Check(!LobbyProtocol.ReadHint(ref shortItem, default, out _), "truncated flavored item");
            bytes[^12] = 0;
            var forged = new NetReader(bytes);
            Check(!LobbyProtocol.ReadHint(ref forged, default, out _), "ingredient mismatch");
        }
        Console.WriteLine("PASS flavored goods identify parent, type and quantity and reject mismatches");
    }

    public static async Task Run()
    {
        Flavors();
        var initial = Farm(2500);
        var before = Bag(initial);
        initial = WithBag(initial, before with { Slots = before.Slots
            .SetItem(1, new("stone", 25)).SetItem(9, new("ore", 25)).SetItem(10, new("cc-382", 1)) });
        await using var e = await LobbySnapshot.OpenAsync(new Store(), initial);
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        Check(Workshop.Machines.All(m => LobbyProtocol.Mapped(new(m.ItemId, 1))) &&
            Workshop.Products.Keys.All(k => LobbyProtocol.Mapped(new(k, 1))), "hidden machine, ore or product");
        async Task Submit(long id, string text, string response)
        {
            string reply = await Order(lan, id, text);
            Check(reply.Contains(response), $"{text}: {reply}");
        }
        await Submit(1, "!craft furnace", "Received");
        await Submit(1, "!place furnace 40 20", "blocked");
        await Submit(1, "!place furnace 61 18", "Placed");
        await Submit(1, "!load 61 18 10", "Processing");
        await Submit(1, "!load 61 18 10", "busy");
        await Submit(2, "!take 61 18", "ready");
        await Submit(1, "!pickup 61 18", "Empty");
        var started = (await e.InspectAsync()).World;
        var obj = started.Entities!.Objects.Single();
        Check(obj.Machine!.Batch?.Output == new ItemStack("cc-334", 1) && Bag(started).Slots[9] == null &&
            Bag(started).Slots[10] == null && LobbyProtocol.VisibleObject(obj), "paid inputs or visible furnace");
        var peer = (await e.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 2);
        var active = await e.GetActiveMapsAsync(peer.SessionId, 2);
        byte[] root = LobbyProtocol.RefreshFarm(active!);
        Check(root.AsSpan().IndexOf("Furnace"u8) > 0 && root.AsSpan().IndexOf("Default_CopperOre"u8) > 0,
            "missing machine recipe or object");
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        await Submit(1, "!pickup 61 18", "Empty");
        await Submit(2, "!take 61 18", "Collected");
        await Submit(1, "!take 61 18", "ready");
        var done = (await e.InspectAsync()).World;
        Check(Bag(done, 2).Slots.Single(i => i?.DefinitionId == "cc-334")!.Quantity == 1 &&
            done.Entities!.Objects.Single().Machine!.Batch == null && done.ItemFlows!.Count(f => f.ClosedOperationId != null) == 1,
            "more than one shared bar");
        await Submit(1, "!pickup 61 18", "Recovered");
        await Submit(2, "!pickup 61 18", "No machine");
        var cleared = (await e.InspectAsync()).World;
        Check(cleared.Entities!.Objects.IsEmpty && Bag(cleared).Slots.Contains(new ItemStack("furnace", 1)),
            "did not return furnace");
        InitialWorld.Validate(cleared);
        InitialWorld.Validate(done);
        Console.WriteLine("PASS shared workshop crafting, placement, smelting, two-player harvest and duplicate denial");
    }
}
