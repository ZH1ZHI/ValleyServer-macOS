using ValleyServer.Standalone;
using static FarmFixture;

static class ToolUpgradeTests
{
    public static Task Escrow() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 34 });
        ToolUpgradeOrder order;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Travel(e, a, "Town");
            await Grant(e, 2, "watering-can");
            await e.ChangeItemAttributesAsync(new("player:1", 2, 1, ItemQuality.Gold, 2, 68));
            await Apply(e, new SelectActiveItem(a, 2, 2));
            var start = new StartToolUpgrade(a, 2, 3, 1, 0);
            await RejectWith(e, start, ErrorCode.InsufficientFunds);
            await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, 150, 0, "credit"));
            await Apply(e, start with { ExpectedWalletVersion = 1 });
            var w = await Snapshot(e);
            order = w.Players[0].Upgrade!;
            Require(order is { Ready: false, ReadyDayId: 3, Price: 150 } && Backpack(w).ActiveSlot == null
                && Backpack(w).Slots[2] == null && w.Wallet.Balance(1) == 0, "escrow");
            await RejectWith(e, start with { ExpectedBackpackVersion = 4 }, ErrorCode.ResourceBusy);
            await RejectWith(e, new CollectToolUpgrade(a, order.Id, 2, 4, 1), ErrorCode.InvalidPhase);
            var bag = Backpack(w);
            Invalid(w with { Entities = w.Entities! with { Inventories = w.Entities.Inventories.Replace(bag,
                bag with { Slots = bag.Slots.SetItem(2, order.Tool) }) } });
            Invalid(w with { Players = w.Players.SetItem(0, w.Players[0] with { Upgrade = order with { Ready = true } }) });
            await Morning(e);
            Require((await Snapshot(e)).Players[0].Upgrade == order, "one night to go");
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var b = await JoinFarm(restored, 2);
        await Morning(restored);
        await Morning(restored);
        var upgraded = (await Snapshot(restored)).Players[0].Upgrade!;
        Require(upgraded.Ready && upgraded.Tool == (order.Tool with { Instance = order.Tool.Instance! with { UpgradeLevel = 3 } }),
            "offline upgrade preserved exact instance");
        await Travel(restored, b, "Town");
        await RejectWith(restored, new CollectToolUpgrade(b, order.Id, 2, 0, (await Actor(restored, b)).MovementEpoch), ErrorCode.StaleEntity);
        var owner = await JoinFarm(restored);
        await Travel(restored, owner, "Town");
        var collect = new CollectToolUpgrade(owner, order.Id, 2, 4, 1);
        await RejectWith(restored, collect with { TargetSlot = 0 }, ErrorCode.InventoryFull);
        var race = await Task.WhenAll(restored.ExecuteAsync(collect), restored.ExecuteAsync(collect));
        var final = await Snapshot(restored);
        Require(race.Count(r => r.Kind == ResultKind.Applied) == 1 && final.Players[0].Upgrade == null
            && Backpack(final).Slots[2] == upgraded.Tool && (await restored.EventsAsync()).Count(x => x.Payload is ToolUpgradeCompleted) == 1,
            "single completion and collection");
        InitialWorld.Validate(final);
    });

    public static async Task Retry()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        await Travel(e, a, "Town");
        await Grant(e, 2, "tool");
        await Grant(e, 3, "boots");
        await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, 100, 0, "credit"));
        await RejectWith(e, new StartToolUpgrade(a, 3, 2, 1, 1), ErrorCode.InvalidTool);
        await Apply(e, new StartToolUpgrade(a, 2, 2, 1, 1));
        await Morning(e);
        store.Fail = true;
        Require((await e.BeginDayTransitionAsync(new(2))).Error == ErrorCode.StorageFailed
            && (await Snapshot(e)).Players[0].Upgrade!.Ready == false
            && !(await e.EventsAsync()).Any(x => x.Payload is ToolUpgradeCompleted), "no premature result");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId));
        Require((await Snapshot(e)).Players[0].Upgrade!.Ready
            && (await e.EventsAsync()).Count(x => x.Payload is ToolUpgradeCompleted) == 1, "retry publishes once");
    }
}
