using ValleyServer.Standalone;
using static FarmFixture;

static class ShopTests
{
    public static async Task Trade()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var purchase = new BuyItem(a, "turnip-seed", 12, 2, 0, 1, 1, 0, 1);
        await RejectWith(e, purchase with { ExpectedMovementEpoch = 0 }, ErrorCode.OutOfReach);
        await Travel(e, a, "Town");
        await RejectWith(e, purchase with { ExpectedWalletVersion = 0 }, ErrorCode.InsufficientFunds);
        await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, 200, 0, "credit"));
        await RejectWith(e, purchase with { Quantity = 13 }, ErrorCode.PurchaseLimit);
        await RejectWith(e, purchase with { TargetSlot = 1 }, ErrorCode.IncompatibleStack);
        await RejectWith(e, purchase with { ExpectedWalletVersion = 0 }, ErrorCode.StaleEntity);
        await Apply(e, purchase);
        await RejectWith(e, purchase with { Quantity = 1, ExpectedShopVersion = 1, ExpectedBackpackVersion = 1 }, ErrorCode.PurchaseLimit);
        await Apply(e, new SellItem(a, 0, 4, 1, 1, 2));
        await Apply(e, new PurchaseService(a, ServiceKind.BackpackExpansion, 2, 1, 3));
        var w = await Snapshot(e);
        Require(Backpack(w).Slots.Length == 16 && Backpack(w).Slots[2] == new ItemStack("turnip-seed", 12)
            && Backpack(w).Slots[0]!.Quantity == 6 && w.Wallet.Balance(1) == 28 && w.Wallet.Version == 4
            && w.Shop.Purchases.Length == 1 && w.ItemFlows!.Count == 2, "stock, payment and bag");
        var log = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Require(log.OfType<ShopPurchaseCompleted>().Single().Paid == 120 && log.OfType<ShopSaleCompleted>().Single().Received == 8
            && log.OfType<ServicePurchased>().Single().Paid == 60, "event totals");
        Invalid(w with { Shop = w.Shop with { Purchases = [w.Shop.Purchases[0] with { Quantity = 1 }] } });
        Invalid(w with { Shop = ShopState.Fresh(w.Calendar.DayId) });
        InitialWorld.Validate(w);
    }

    public static async Task Competition()
    {
        var store = new MemoryStore { Fail = true };
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Travel(e, a, "Town");
        await Travel(e, b, "Town");
        await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, 500, 0, "credit"));
        var buy = new BuyItem(a, "preserver", 1, 2, 0, 1, 1, 0, 1);
        var race = await Task.WhenAll(e.ExecuteAsync(buy), e.ExecuteAsync(buy with { SessionId = b }));
        var w = await Snapshot(e);
        Require(race.Count(x => x.Kind == ResultKind.Applied) == 1 && w.Wallet.Balance(1) == 350, "one machine sold");
        var other = w.Shop.Purchases.Single().PlayerId == 1 ? b : a;
        await RejectWith(e, buy with { SessionId = other, ExpectedShopVersion = 1, ExpectedWalletVersion = 2 }, ErrorCode.OutOfStock);
        Require((await e.BeginDayTransitionAsync(new(1))).Error == ErrorCode.StorageFailed && (await Snapshot(e)).Shop == w.Shop,
            "stock not reset until save");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId));
        var refreshed = (await Snapshot(e)).Shop;
        Require(refreshed.DayId == 2 && refreshed.Version == 0 && refreshed.Purchases.IsEmpty
            && (await e.EventsAsync()).Count(x => x.Payload is ShopStockRefreshed) == 1, "one refill");
        await Travel(e, other, "Town");
        await RejectWith(e, buy with { SessionId = other, ExpectedMovementEpoch = (await Actor(e, other)).MovementEpoch }, ErrorCode.StaleEntity);
    }

    public static Task Barter() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 33, Shop = null! });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Travel(e, a, "Town");
            await e.AdjustCurrencyAsync(new(1, CurrencyKind.Voucher, 3, 0, "gift"));
            await Apply(e, new BuyItem(a, "retaining-soil", 2, 3, 0, 1, 1, 0, 1));
            await Grant(e, 2, "wood", 6, ItemQuality.Gold);
            await Apply(e, new SelectActiveItem(a, 2, 2));
            var trade = new BarterItems(a, "acorn", 2, 2, 3, 1, 1, 1, 2);
            await RejectWith(e, trade with { Quantity = 1 }, ErrorCode.IncompatibleStack);
            await RejectWith(e, trade with { Quantity = 4 }, ErrorCode.InsufficientItems);
            await Apply(e, trade);
            var w = await Snapshot(e);
            Require(Backpack(w).ActiveSlot == null && Backpack(w).Slots[2] == new ItemStack("acorn", 2)
                && Backpack(w).Version == 4 && w.Wallet.Balance(1, CurrencyKind.Voucher) == 1
                && (await e.EventsAsync()).Select(x => x.Payload).OfType<ShopBarterCompleted>().Single().Payment.Quality == ItemQuality.Gold,
                "barter slot reuse");
            Invalid(w with { ItemFlows = w.ItemFlows!.RemoveAt(2) });
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var saved = await Snapshot(restored);
        Require(saved.Shop.Version == 2 && saved.Shop.Remaining(ShopOffer.Find("acorn")!) == 6, "saved limits");
        InitialWorld.Validate(saved);
    });
}
