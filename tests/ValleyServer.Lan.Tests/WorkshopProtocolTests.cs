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

    private static void HivePrediction()
    {
        static byte[] Predict(int amount = 1, string parent = "-1", int minutes = 6400, bool ready = false) =>
            LobbyProtocol.Frame(6, w =>
            {
                w.Write(false);
                w.Write("Farm");
                w.Root(new(0, 31), root =>
                {
                    root.Fields(51, 16);
                    root.Edit(NetEdit.Update, default, key => { key.Write(60f); key.Write(18f); }, value =>
                    {
                        value.Write(false);
                        value.Block(body =>
                        {
                            body.Fields(42, 26, 27, 30, 32, 33);
                            body.Write(ready);
                            body.Write(false);
                            body.Write(true);
                            body.Block(item =>
                            {
                                new NetVersion(0, 31).Write(item);
                                item.Write("StardewValley.Object");
                                item.Write(0); item.Write(-26); item.Write(true); item.Write("Wild Honey");
                                item.Write(340); item.Write(false); item.Write(true); item.Write("340");
                                item.Write(amount); item.Write(0); item.Write(false); item.Write(0);
                                item.Write(new byte[16]); item.Write(true); item.Write("Basic");
                                item.Write(new byte[54]); item.Write(true); item.Write((short)6);
                                item.Write(true); item.Write(parent); item.Write(new byte[6]);
                            });
                            body.Write(true); body.Write("Default"); body.Write(minutes);
                        });
                    });
                });
            }, 1);
        var valid = Predict();
        Check(FarmObjectDelta.Read(valid, 1)?.Action == ObjectAction.HarvestHive, "native hive prediction");
        foreach (var bad in new[] { Predict(2), Predict(parent: "11"), Predict(minutes: -1), Predict(ready: true) })
            Check(FarmObjectDelta.Read(bad, 1) == null, "forged hive result");
        for (int i = 0; i < valid.Length; i++)
            Check(FarmObjectDelta.Read(valid.AsSpan(0, i), 1) == null, "truncated hive");
        Console.WriteLine("PASS hive harvest framing rejects quantity, flower, time, readiness and truncation");
    }

    private static async Task Outdoor()
    {
        var world = Farm(2500);
        var bag = Bag(world);
        world = WithBag(world, bag with { Slots = bag.Slots.SetItem(9, new("bee-house", 1)).SetItem(10, new("lightning-rod", 1)) });
        await using var e = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(e);
        await lan.Join(1);
        await lan.Join(2);
        Check((await Order(lan, 1, "!place bee-house 60 18")).Contains("Placed"), "hive placement");
        Check((await Order(lan, 1, "!place lightning-rod 61 18")).Contains("Placed"), "rod placement");
        Check((await Order(lan, 2, "!machine 60 18")).Contains("0/4"), "missing bee progress");
        Check((await Order(lan, 2, "!machine 61 18")).Contains("storm"), "missing charge status");
        Check((await Order(lan, 1, "!load 61 18 1")).Contains("automatic"), "rod manual input");
        Check((await Order(lan, 1, "!take 60 18")).Contains("No output"), "early honey");
        Check((await Order(lan, 1, "!pickup 60 18")).Contains("Recovered"), "empty bee house");
        var view = (await e.InspectAsync()).World;
        Check(view.Entities!.Objects.Single().Machine!.Cycle is { Progress: 0 } &&
            Bag(view).Slots.Contains(new ItemStack("bee-house", 1)), "outdoor machine state");
        InitialWorld.Validate(view);
        Console.WriteLine("PASS shared outdoor status, waiting for storm, idle recovery and manual load rejection");
    }

    public static async Task Run()
    {
        Flavors();
        HivePrediction();
        await Outdoor();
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
