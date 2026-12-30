using System.Collections.Immutable;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class RefillTests
{
    // The original watering can sends an edit to field 22 at its local capacity.
    private static byte[] Refill(uint tick, uint ack, int amount = 40, byte slotMask = 8) =>
        LobbyProtocol.Frame(0, w =>
        {
            w.Write(1L);
            w.Root(new(tick, ack), f =>
            {
                f.Fields(158, 39, 74);
                f.Write(false);
                f.Block(list =>
                {
                    list.Fields(1, 0);
                    list.Write(12);
                    list.Write(false);
                    list.Block(items =>
                    {
                        items.Write((byte)20); items.Write(slotMask); items.Write((short)0);
                        items.Write(false);
                        items.Block(edit => { edit.Write(new byte[] { 23, 0, 0, 64 }); edit.Write(amount); });
                    });
                });
                f.Write(2064L);
            });
        }, 1);

    public static async Task Run()
    {
        ToolGradeTests.Profiles();
        var fresh = LobbySnapshot.NewFarm();
        Check(fresh.Entities!.ItemDefinitions.Single(d => d.Id == "watering-can").WaterCapacity == 40 &&
            fresh.Entities.Inventories.Where(b => b.Id.StartsWith("player:", StringComparison.Ordinal))
                .All(b => b.Slots[3]?.Instance?.Charge == 40), "new characters need a full 40-use can");
        await FarmToolTests.Run();
        var raw = Refill(129, 2);
        Check(FarmerDelta.ReadFrame(raw, 1, 2) is { RefillSlot: 3, CheckState: true, Items: null } &&
            FarmerDelta.ReadFrame(raw, 2, 2) == null && FarmerDelta.ReadFrame(raw, 1, 1) == null, "refill frame");
        for (int n = 0; n < raw.Length; n++)
            Check(FarmerDelta.ReadFrame(raw.AsSpan(0, n), 1, 2) == null, "short refill");
        foreach (int q in new[] { 40, 55, 70, 85, 100 })
            Check(FarmerDelta.ReadFrame(Refill(4, 1, q), 1, 1) is { RefillSlot: 3, RefillCapacity: var c } &&
                c == q, "recognized refill profile");
        foreach (int q in new[] { -1, 0, 6, 39, 41, 54, 56, 69, 71, 84, 86, 99, 101, int.MaxValue })
            Check(FarmerDelta.ReadFrame(Refill(5, 1, q), 1, 1) is { RefillSlot: null, CheckState: true },
                "client charge was accepted");
        Console.WriteLine("PASS refill detection, frame bounds and rejection of arbitrary water edits");

        await CheckCapacity(fresh, 40);
        foreach (int tier in new[] { 1, 2, 3, 4 }) await CheckTier(fresh, tier);
        await CheckCapacity(FarmToolTests.LegacyCan(fresh), 6);
    }

    public static async Task Well()
    {
        var sample = RetailTests.Farm(3000);
        var bag = RetailTests.Bag(sample);
        var can = bag.Slots[3]!;
        sample = RetailTests.WithBag(sample, bag with { ActiveSlot = 3, Slots = bag.Slots.SetItem(3,
            can with { Instance = can.Instance! with { Charge = 0 } }).SetItem(1, new("stone", 75)) });
        await using (var engine = await LobbySnapshot.OpenAsync(new Store(), sample))
        {
            await using var lan = new LanFixture(engine);
            await lan.Join(1);
            await RetailTests.Enter(lan, 1, "ScienceHouse", 8, 20);
            Check((await RetailTests.Order(lan, 1, "!build well 60 40")).Contains("Construction started"), "no well order");
            Check((await RetailTests.Order(lan, 1, "!ranch")).Contains("Well (60,40)"), "well missing from list");
            Check((await RetailTests.Order(lan, 1, "!build coop 61 41")).Contains("blocked"), "well overlap");
            Check((await RetailTests.Order(lan, 1, "!upgrade 60 40")).Contains("InvalidObject"), "well upgrade");
            var paid = (await engine.InspectAsync()).World;
            Check(paid.Entities!.Buildings.Single() is { Kind: BuildingKind.Well, Project.DaysLeft: 2 } &&
                paid.Wallet.Balance(1) == 2000 && RetailTests.Bag(paid).Slots[0] == RetailTests.Bag(sample).Slots[0] &&
                RetailTests.Bag(paid).Slots[1] == null, "well cost");
        }
        foreach (bool ready in new[] { false, true })
        {
            var well = new BuildingState(Guid.NewGuid(), BuildingKind.Well, new(60, 40), ready ? 1 : 0, 1,
                ready ? null : new(sample.Calendar.DayId, 1000, 2));
            var initial = sample with { Entities = sample.Entities! with { Buildings = [well] } };
            await using var engine = await LobbySnapshot.OpenAsync(new Store(), initial);
            await using var lan = new LanFixture(engine);
            await lan.Join(1);
            await RetailTests.Enter(lan, 1, "Farm", 61, 43);
            lan.Send(1, Refill(100, 1));
            await lan.Expect(1, 0, -2, true);
            var current = (await engine.InspectAsync()).World;
            Check(RetailTests.Bag(current).Slots[3]!.Instance!.Charge == (ready ? 40 : 0), "well construction gate");
            InitialWorld.Validate(current);
        }
        Console.WriteLine("PASS well order, exact debit, occupied site and construction-gated native refill");
    }

    private static async Task CheckTier(WorldSnapshot world, int tier)
    {
        var pack = RetailTests.Bag(world);
        var initial = pack.Slots[3]!;
        var tool = initial with { Instance = initial.Instance! with { UpgradeLevel = tier, Charge = 3 } };
        var sample = RetailTests.WithBag(world, pack with { Slots = pack.Slots.SetItem(3, tool), ActiveSlot = 3 });
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), sample);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 71, 27, 32));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single().Position.X == 71);
        lan.Send(1, Refill(100, 1, 40));
        await lan.Expect(1, 0, -2, true);
        Check(RetailTests.Bag((await engine.InspectAsync()).World) == RetailTests.Bag(sample),
            "wrong tier changed the tool");
        int capacity = 40 + 15 * tier;
        lan.Send(1, Refill(101, 2, capacity));
        await lan.Expect(1, 0, -2, true);
        var final = (await engine.InspectAsync()).World;
        Check(RetailTests.Bag(final).Slots[3]!.Instance == tool.Instance! with { Charge = capacity } &&
            (await engine.EventsAsync()).Any(e => e.Payload is ToolChargeChanged { Before: 3 } refill &&
                refill.After == capacity && refill.Capacity == capacity), "wrong upgraded capacity " + tier);
        InitialWorld.Validate(final);
        var downgrade = new ChangeItemAttributes(pack.Id, 3, RetailTests.Bag(final).Version, ItemQuality.Normal, 0);
        Check((await engine.ChangeItemAttributesAsync(downgrade)).Kind == ResultKind.Rejected,
            "downgrade left more water than the tool can hold");
        Console.WriteLine($"PASS watering can tier {tier}, exact refill to {capacity}, wrong tier and invalid downgrade rejected");
    }

    private static async Task CheckCapacity(WorldSnapshot world, int capacity)
    {
        var entries = world.Entities!;
        var bag = entries.Inventories.Single(b => b.Id == "player:1");
        var can = bag.Slots[3]!;
        var dry = can with { Instance = can.Instance! with { Charge = 0 } };
        world = world with { Entities = entries with
        {
            Inventories = entries.Inventories.Replace(bag, bag with { Slots = bag.Slots.SetItem(3, dry), ActiveSlot = 3 })
        }};
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        lan.Send(1, Refill(100, 1));
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, 0);
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 71, 27, 32));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single().Position.X == 71);
        lan.Send(1, Refill(101, 2, slotMask: 4));
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, 0);
        lan.Send(1, Refill(102, 1));
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, 0);
        lan.Send(1, Refill(103, 4));
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, capacity);
        lan.Send(1, Refill(103, 4));
        lan.Send(1, Refill(104, 5));
        PlayerProtocolTests.CheckBag(await lan.Expect(1, 0, -2), 1, capacity);
        var final = (await engine.InspectAsync()).World;
        var state = final.Entities!.Inventories.Single(b => b.Id == bag.Id);
        Check(state.Slots[3] == can && state.Version == bag.Version + 1 &&
            final.Players[0].Vitals == world.Players[0].Vitals && (await engine.EventsAsync()).Count(e =>
                e.Payload is ToolChargeChanged { Reason: ToolChargeReason.Refilled, Before: 0, After: var filled } && filled == capacity) == 1,
            "wrong tool charge, consumption or replay");
        Console.WriteLine("PASS only the held can near the pond refills once, preserving identity, stamina and server capacity");
    }
}
