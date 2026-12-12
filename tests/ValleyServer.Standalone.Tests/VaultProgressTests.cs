using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

static partial class RestorationTests
{
    private static WorldSnapshot Projects(params int[] ids)
    {
        var w = Readable();
        var slots = ids.ToImmutableDictionary(id => id,
            id => Enumerable.Range(0, StandardBundles.Find(id)!.Needed).ToImmutableArray());
        long count = w.Restoration.Version + slots.Sum(x => x.Value.Length);
        return w with { Revision = count, Restoration = w.Restoration with { Version = count, Slots = slots } };
    }

    public static Task Vault() => WithDisk(async store =>
    {
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Projects(13, 14, 15)))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            var x = await Enter(e, a, 4);
            var w = await Snapshot(e);
            await Host(e.DepositGoldAsync(a, x, 23, w.Wallet.Version, w.Restoration.Version), ErrorCode.MissingPrerequisite);
            x = await Enter(e, a);
            for (int i = 0; i < 4; i++) await Deposit(e, a, 16, i, x);
            x = await Enter(e, a, 4);
            long y = await Enter(e, b, 4);
            w = await Snapshot(e);
            await Host(e.DepositGoldAsync(a, x, 23, w.Wallet.Version, w.Restoration.Version), ErrorCode.InsufficientFunds);
            Require((await Snapshot(e)).Revision == w.Revision, "unfunded vault changed progress");
            await Credit(e, 42500);
            w = await Snapshot(e);
            var paid = await Task.WhenAll(e.DepositGoldAsync(a, x, 26, w.Wallet.Version, w.Restoration.Version),
                e.DepositGoldAsync(b, y, 26, w.Wallet.Version, w.Restoration.Version));
            Require(paid.Count(r => r.Kind == ResultKind.Applied) == 1 &&
                (await Snapshot(e)).Wallet.Balance(1) == 17500, "vault charged shared wallet twice");
            await e.ShutdownAsync();
        }
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            long x = await Enter(e, a, 4);
            var w = await Snapshot(e);
            await Host(e.DepositGoldAsync(a, x, 26, w.Wallet.Version, w.Restoration.Version), ErrorCode.StaleEntity);
            foreach (int id in new[] { 23, 24, 25 })
            {
                w = await Snapshot(e);
                await Host(e.DepositGoldAsync(a, x, id, w.Wallet.Version, w.Restoration.Version));
            }
            w = await Snapshot(e);
            Require(w.Wallet.Balance(1) == 0 && w.Restoration.RoomComplete(4)
                && !w.Restoration.BusReady && !w.TeamFlags.ContainsKey(TravelProgress.Bus), "bus opened before morning");
            await Morning(e);
            w = await Snapshot(e);
            Require(w.Restoration.BusReady && w.TeamFlags[TravelProgress.Bus].Value == TravelProgress.Enabled,
                "bus missing after morning");
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var state = await Snapshot(restored);
        Require(state.Restoration.BusReady && state.Wallet.Balance(1) == 0, "repair or payment not durable");
    });
}
