using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

static class WalletTests
{
    public static async Task Modes()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        Require((await e.AdjustCurrencyAsync(new(2, CurrencyKind.Gold, 101, 0, "credit"))).Kind == ResultKind.Applied, "offline credit");
        await RejectWith(e, new TransferMoney(a, 2, 5, 1), ErrorCode.InvalidPhase);
        await e.AdjustCurrencyAsync(new(2, CurrencyKind.Voucher, 4, 1, "festival"));
        await e.SetWalletModeAsync(new(WalletMode.Separate, 2));
        var split = (await Snapshot(e)).Wallet;
        Require(split.Balance(1) == 51 && split.Balance(2) == 50 && split.Balance(1, CurrencyKind.Voucher) == 0
            && split.Balance(2, CurrencyKind.Voucher) == 4, "ordered remainder, private vouchers");
        await RejectWith(e, new TransferMoney(a, 1, 1, 3), ErrorCode.InvalidPayload);
        await RejectWith(e, new TransferMoney(a, 2, 52, 3), ErrorCode.InsufficientFunds);
        var pay = new TransferMoney(a, 2, 51, 3);
        var race = await Task.WhenAll(e.ExecuteAsync(pay), e.ExecuteAsync(pay));
        var sent = (await Snapshot(e)).Wallet;
        Require(race.Count(r => r.Kind == ResultKind.Applied) == 1 && sent.Gold.Count == 1 && sent.Balance(2) == 101, "one transfer");
        await e.SetWalletModeAsync(new(WalletMode.Shared, 4));
        var merged = (await Snapshot(e)).Wallet;
        Require(merged.Gold[0] == 101 && merged.Balance(2, CurrencyKind.Voucher) == 4 && merged.Version == 5, "conservation");
        var facts = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Require(facts.OfType<MoneyTransferred>().Single().Amount == 51 && facts.OfType<WalletModeChanged>().Count() == 2
            && facts.OfType<CurrencyBalanceChanged>().Single().PlayerId == 2, "wallet event counts");
    }

    public static async Task Limits()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, WalletState.Limit, 0, "credit"));
        await e.SetWalletModeAsync(new(WalletMode.Separate, 1));
        var w = await Snapshot(e);
        foreach (var delta in new long[] { long.MaxValue, 1, 0, long.MinValue })
            Require((await e.AdjustCurrencyAsync(new(2, CurrencyKind.Gold, delta, 2, "invalid"))).Kind == ResultKind.Rejected,
                "bounds");
        Require((await e.AdjustCurrencyAsync(new(2, CurrencyKind.Gold, -1, 1, "old"))).Error == ErrorCode.StaleEntity
            && (await e.SetWalletModeAsync(new((WalletMode)99, 2))).Error == ErrorCode.InvalidPayload
            && (await Snapshot(e)).Revision == w.Revision, "invalid requests atomic");
        Invalid(w with { Wallet = w.Wallet with { Gold = w.Wallet.Gold.Add(3, 1) } });
        Invalid(w with { Wallet = w.Wallet with { Gold = w.Wallet.Gold.SetItem(1, WalletState.Limit) } });
        Invalid(w with { Wallet = w.Wallet with { Vouchers = w.Wallet.Vouchers.Add(2, -1) } });
        Invalid(w with { Wallet = w.Wallet with { Version = 0 } });
    }

    public static Task Migration() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 31, Wallet = null! });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            Require((await Snapshot(e)).Wallet == WalletState.Empty, "legacy shared funds");
            await e.AdjustCurrencyAsync(new(1, CurrencyKind.Gold, 123, 0, "credit"));
            await e.SetWalletModeAsync(new(WalletMode.Separate, 1));
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(restored);
        var baseline = (await restored.DrainOutboundAsync(a)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
        Require(baseline.World.Wallet.Balance(2) == 61 && baseline.World.Wallet.Version == 2, "rejoin");
    });
}
