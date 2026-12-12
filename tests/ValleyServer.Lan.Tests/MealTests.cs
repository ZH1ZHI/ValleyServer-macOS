using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class MealTests
{
    private static byte[] Request(uint tick, uint ack, ItemStack meal, int? predicted = null, int toolCount = 1)
    {
        return LobbyProtocol.Frame(0, w =>
        {
            w.Write(1L);
            w.Root(new(tick, ack), f =>
            {
                var fields = new NetChanges(NetSchema.Farmer);
                fields.Add(2, b => b.Write(2));
                fields.Add(3, b => b.Write(50));
                fields.Add(4, b => b.Write(10f));
                fields.Add(25, b => b.Write(false));
                if (predicted is int quantity)
                    fields.Add(39, b =>
                    {
                        b.Write(false);
                        b.Block(bag =>
                        {
                            bag.Fields(1, 0);
                            bag.Write(12);
                            bag.Write(false);
                            bag.Block(items =>
                            {
                                items.Fields(20, 9);
                                items.Write(false);
                                items.Block(change => { change.Fields(42, 6); change.Write(quantity); });
                            });
                        });
                    });
                fields.Add(43, b => b.Write(toolCount));
                fields.Add(44, b => b.Write(0));
                fields.Add(45, b => b.Write(1));
                fields.Add(74, b => b.Write(64L));
                fields.Add(78, b => { b.Write((byte)1); b.Write(0u); LobbyProtocol.WriteItem(b, meal, default); });
                fields.Add(101, b => b.Write(1600f));
                fields.Add(131, b => { b.Write(true); b.Write("Cabin"); });
                fields.Add(132, b => { b.Write(5); b.Write(7); });
                fields.Add(134, b => b.Write(600));
                fields.Add(137, b => b.Write(true));
                fields.Add(150, b => { b.Write(true); b.Write("ignored"); });
                fields.Add(151, b => b.Write(new byte[16]));
                fields.Add(152, b => b.Write(10));
                fields.Add(153, b => b.Write(12));
                fields.Add(154, b => b.Write(15));
                fields.Add(155, b => b.Write(true));
                fields.Write(f);
            });
        }, 1);
    }

    public static async Task Run()
    {
        var food = new ItemStack("turnip", 1, ItemQuality.Gold);
        var first = Request(10, 1, food, 2);
        Check(FarmerDelta.ReadFrame(first, 1, 1) is { Meal: { Id: "turnip", Quantity: 1, Quality: ItemQuality.Gold },
            CheckState: true, Facing: 2, Items.Counts.Count: 1 }, "meal and toolbar");
        for (int n = 0; n < first.Length; n++)
            Check(FarmerDelta.ReadFrame(first.AsSpan(0, n), 1, 1) == null, "truncated animation");
        Check(FarmerDelta.ReadFrame(first, 2, 1) == null && FarmerDelta.ReadFrame(first, 1, 0) == null &&
            FarmerDelta.ReadFrame(Request(10, 1, food, toolCount: 9), 1, 1) == null, "identity and tool event bound");
        Console.WriteLine("PASS meal framing, batched menu, sleep and tool fields, malformed events and truncation");

        var farm = LobbySnapshot.NewFarm();
        var entities = farm.Entities!;
        var bag = entities.Inventories.Single(b => b.Id == "player:1");
        var owner = farm.Players.Single(p => p.Id == 1);
        var seeded = bag with { ActiveSlot = 9, Slots = bag.Slots.SetItem(9, food with { Quantity = 3 }) };
        farm = farm with
        {
            Players = farm.Players.Replace(owner, owner with { Vitals = owner.Vitals! with { Health = 81, Stamina = 232 } }),
            Entities = entities with { Inventories = entities.Inventories.Replace(bag, seeded) }
        };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: farm);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        uint tick = 1, ack = 1;
        async Task Correct(ItemStack item, int? predicted = null, uint? version = null)
        {
            lan.Send(1, Request(tick++, version ?? ack, item, predicted));
            await lan.Expect(1, 0, -2);
            ack++;
        }
        await Correct(new("bean", 1, ItemQuality.Gold));
        await Correct(new("turnip", 1));
        await Correct(food with { Quantity = 2 });
        await Correct(food, 1);
        await Correct(food, version: 1);
        var view = await engine.InspectAsync();
        var player = view.OnlinePlayers.Single(p => p.PlayerId == 1);
        Check(view.World.Entities!.Inventories.Single(b => b.Id == bag.Id) == seeded &&
            view.World.ItemFlows!.Count == 0 && !await engine.ConsumeHeldFoodAsync(player.SessionId,
                player.MovementEpoch + 1, 9, food.DefinitionId, food.Quality, seeded.Version, 0),
            "bad meal changed inventory");
        Console.WriteLine("PASS rejects stale, wrong item, quality, quantity and conflicting inventory predictions");

        var packet = Request(tick++, ack, food, 2);
        lan.Send(1, packet);
        lan.Send(1, packet);
        await lan.Expect(1, 0, -2);
        ack++;
        Check(FarmerDelta.Read(await lan.Expect(2, 0, 1), 1)?.Meal == ItemHint.From(food), "peer meal");
        var after = (await engine.InspectAsync()).World;
        Check(after.Players.Single(p => p.Id == 1).Vitals is { Health: 92, Stamina: 257 } &&
            after.Entities!.Inventories.Single(b => b.Id == bag.Id).Slots[9]?.Quantity == 2,
            "replay, bad recovery or double inventory charge");

        lan.Send(1, BackpackProtocolTests.Layout(1, new(tick++, ack), new() { [9] = food }));
        await Correct(food);
        Check(FarmerDelta.Read(await lan.Expect(2, 0, 1), 1)?.Meal == ItemHint.From(food), "second peer meal");
        await Correct(food);
        var final = (await engine.InspectAsync()).World;
        var eater = final.Players.Single(p => p.Id == 1);
        Check(eater.Vitals is { Health: 100, Stamina: 270 } &&
            eater.Activity!.Entry(CollectionKind.Eaten, "turnip") is { Count: 2, BestQuality: ItemQuality.Gold } &&
            eater.Activity.Counter(PlayerStat.MealsEaten).Value == 2 &&
            final.ItemFlows!.Count(f => f.RuleReference == "food:turnip" && f.Item == food) == 2 &&
            final.Entities!.Inventories.Single(b => b.Id == bag.Id).Slots[9] == food &&
            final.Entities.Drops.IsEmpty && (await engine.EventsAsync()).Count(e => e.Payload is FoodConsumed) == 2,
            "full player, flow or projected meal");
        InitialWorld.Validate(final);
        Console.WriteLine("PASS held food, peer event, coalesced and separate prediction, capped recovery, full player and replay");
    }
}
