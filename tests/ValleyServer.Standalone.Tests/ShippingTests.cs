using ValleyServer.Standalone;
using static FarmFixture;

static class ShippingTests
{
    public static async Task Deposit()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Grant(e, 2, "turnip", 3, ItemQuality.Silver);
        var ship = new DepositShippingItem(a, 2, 2, 1, 0, 1, 1);
        await RejectWith(e, ship with { ExpectedMovementEpoch = 0 }, ErrorCode.OutOfReach);
        await Travel(e, a, "Farm");
        await Travel(e, b, "Farm");
        await RejectWith(e, ship with { SourceSlot = 4 }, ErrorCode.InvalidPayload);
        await RejectWith(e, ship with { Quantity = int.MaxValue }, ErrorCode.InsufficientItems);
        await Apply(e, ship);
        var w = await Snapshot(e);
        var entry = w.Shipping.Pending.Single();
        Require(Backpack(w).Slots[2]!.Quantity == 1 && entry.Value == 86 && entry.Id == w.ItemFlows!.Last().OperationId
            && w.Wallet.Balance(1) == 0, "deferred");
        await RejectWith(e, ship, ErrorCode.StaleEntity);
        var withdraw = new WithdrawShippingItem(b, entry.Id, 2, 0, 1, 1, 1);
        await RejectWith(e, withdraw, ErrorCode.AccessDenied);
        withdraw = withdraw with { SessionId = a, ExpectedBackpackVersion = 2 };
        await RejectWith(e, withdraw with { TargetSlot = 1 }, ErrorCode.IncompatibleStack);
        await Apply(e, withdraw);
        await RejectWith(e, withdraw, ErrorCode.StaleEntity);
        var after = await Snapshot(e);
        Require(after.Shipping.Pending.IsEmpty && Backpack(after).Slots[2] == new ItemStack("turnip", 3, ItemQuality.Silver)
            && after.Wallet.Version == 0, "reversal");
        Invalid(after with { Shipping = w.Shipping });
        InitialWorld.Validate(after);
    }

    public static async Task Settlement()
    {
        var store = new MemoryStore { Fail = true };
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Travel(e, a, "Farm");
        await Travel(e, b, "Farm");
        await e.SetWalletModeAsync(new(WalletMode.Separate, 0));
        await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, 500, 1, "credit"));
        await Apply(e, new DepositShippingItem(a, 0, 2, 0, 0, 1, 1));
        await Apply(e, new DepositShippingItem(a, 0, 1, 1, 1, 1, 1));
        await Apply(e, new DepositShippingItem(a, 1, 1, 2, 2, 1, 1));
        await Apply(e, new DepositShippingItem(b, 0, 4, 0, 3, 1, 1));
        await Apply(e, new LeavePlayer(b));
        var before = await Snapshot(e);
        Require((await e.BeginDayTransitionAsync(new(1))).Error == ErrorCode.StorageFailed, "write failure");
        var pending = await e.InspectAsync();
        Require(pending.World.Shipping == before.Shipping && pending.World.Wallet == before.Wallet
            && !(await e.EventsAsync()).Any(x => x.Payload is ShippingSettled or PlayerLossesApplied), "pending hidden");
        store.Fail = false;
        var retry = new RetryDayTransition(pending.Transition!.TransitionId);
        await e.RetryDayTransitionAsync(retry);
        Require((await e.RetryDayTransitionAsync(retry)).Error == ErrorCode.StaleEntity, "replay");
        var w = await Snapshot(e);
        Require(w.Wallet.Balance(1) == 459 && w.Wallet.Balance(2) == 8 && w.Shipping.Pending.IsEmpty
            && w.LastSettlement!.Economy is { Revenue: 17, Losses.Length: 1 }
            && w.Players[0].Activity.Counter(PlayerStat.ItemsShipped) == new StatCounter(4, 2)
            && w.Players[1].Activity.Entry(CollectionKind.Shipped, "wood")!.Count == 4, "loss before proceeds and offline income");
        var log = (await e.EventsAsync()).Select(x => x.Payload).Where(p => p is DayTransitionSaveCompleted
            or PlayerLossesApplied or ShippingSettled or DayStarted).ToArray();
        Require(log is [DayTransitionSaveCompleted, PlayerLossesApplied { Loss.Amount: 50 }, ShippingSettled, DayStarted],
            "one committed close");
        InitialWorld.Validate(w);
    }

    public static async Task LossAndBounds()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Travel(e, a, "Farm");
        await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, WalletState.Limit - 4, 0, "credit"));
        await RejectWith(e, new DepositShippingItem(a, 1, 2, 0, 0, 1, 1), ErrorCode.CapacityExceeded);
        await Apply(e, new DepositShippingItem(a, 0, 2, 0, 0, 1, 1));
        Require((await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, 1, 1, "credit"))).Error == ErrorCode.CapacityExceeded,
            "reserve capacity");
        await e.ApplyDamageAsync(new(1, 100, 0, "fall"));
        var incident = (await Snapshot(e)).Players[0].Passout!.Id;
        await e.RescuePlayerAsync(new(1, incident));
        await e.RescuePlayerAsync(new(1, incident));
        await Morning(e);
        Require((await Snapshot(e)).Wallet.Balance(1) == WalletState.Limit - 100
            && (await e.EventsAsync()).Count(x => x.Payload is PlayerLossesApplied { Overnight: false }) == 1, "capped manual fee once");
    }

    public static Task Persistence() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 32, Shipping = null! });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Travel(e, a, "Farm");
            await Apply(e, new DepositShippingItem(a, 0, 5, 0, 0, 1, 1));
            await e.SaveAsync();
        }
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var w = await Snapshot(e);
            var line = w.Shipping.Pending.Single();
            foreach (var bad in new[] { line with { UnitPrice = 1000 }, line with { Id = Guid.NewGuid() },
                line with { DayId = 2 }, line with { PlayerId = 2 } })
                Invalid(w with { Shipping = new(1, [bad]) });
            await JoinFarm(e);
            await Morning(e);
        }
        await using var loaded = await ServerEngine.CreateAsync(store);
        var restored = await Snapshot(loaded);
        Require(restored.Wallet.Balance(1) == 10 && restored.LastSettlement!.Economy!.Revenue == 10, "receipt saved");
        await JoinFarm(loaded);
        await Morning(loaded);
        Require((await Snapshot(loaded)).Wallet.Balance(1) == 10 && !(await loaded.EventsAsync()).Any(x => x.Payload is ShippingSettled),
            "no repeated settlement on load");
    });

    public static async Task FarmLoop()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await CropTests.Setup(e);
        await Apply(e, new PlantCrop(a, CropTests.Tile, 5, 5, 1, 0));
        for (int i = 0; i < 3; i++) await CropTests.Next(e);
        await Travel(e, a, "Farm");
        long epoch = (await Actor(e, a)).MovementEpoch;
        await Apply(e, new HarvestCrop(a, CropTests.Tile, 5, 6, epoch, (await CropTests.Soil(e)).Version));
        await Grant(e, 6, "preserver");
        await Apply(e, new PlaceObject(a, 6, new(2, 1), 8));
        var machine = (await Snapshot(e)).Entities!.Objects.Single();
        await Apply(e, new InsertMachineInput(a, machine.Id, 5, 9, 0));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        machine = (await Snapshot(e)).Entities!.Objects.Single();
        await Apply(e, new CollectMachineOutput(a, machine.Id, 5, 10, machine.Version, machine.Machine!.Batch!.Id));
        await Apply(e, new DepositShippingItem(a, 5, 1, 11, 0, epoch, 4));
        await Morning(e);
        var result = await Snapshot(e);
        Require(result.Wallet.Balance(1) == 90 && result.Players[0].Activity.Entry(CollectionKind.Shipped, "pickled-turnip")!.Count == 1,
            "plant to processing to shipping");
    }
}
