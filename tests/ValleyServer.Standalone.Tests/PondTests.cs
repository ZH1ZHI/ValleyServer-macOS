using ValleyServer.Standalone;
using static FarmFixture;

static class PondTests
{
    public static async Task Growth()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        var b = await Construct(e, a, BuildingKind.Pond);
        long epoch = (await Actor(e, a)).MovementEpoch;
        await Grant(e, 2, "river-fish", 3);
        await Grant(e, 3, "lake-fish");
        await Apply(e, new StockFishPond(a, b.Id, 2, epoch, 2, 2));
        await RejectWith(e, new StockFishPond(a, b.Id, 3, epoch, 3, 3), ErrorCode.IncompatibleStack);
        await Apply(e, new StockFishPond(a, b.Id, 3, epoch, 2, 3));
        await RejectWith(e, new StockFishPond(a, b.Id, 4, epoch, 2, 4), ErrorCode.CapacityExceeded);
        await Apply(e, new SubmitFishPondItem(a, b.Id, 4, epoch, 1, 4, 1));
        await RejectWith(e, new RemovePondFish(a, b.Id, 5, epoch, 2, 5), ErrorCode.ResourceBusy);
        await RejectWith(e, new SubmitFishPondItem(a, b.Id, 5, epoch, 1, 5, 3), ErrorCode.InvalidPayload);
        await Apply(e, new SubmitFishPondItem(a, b.Id, 5, epoch, 1, 5, 2));
        store.Fail = true;
        await e.BeginDayTransitionAsync(new(3));
        Require((await Snapshot(e)).Entities!.Buildings.Single().Pond is { Count: 2, Expanded: true, Produce: null }, "pending");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        await Morning(e);
        var w = await Snapshot(e);
        var mature = w.Entities!.Buildings.Single();
        Require(mature.Pond is { Count: 4, Produce: { DayId: 4, Item.Quantity: 1 } } && Backpack(w).Slots[1]!.Quantity == 2, "no overwrite");
        await Travel(e, a, "Farm", 11, 12);
        var collect = new CollectPondProduce(a, b.Id, mature.Version, (await Actor(e, a)).MovementEpoch, 5, 6);
        await RejectWith(e, collect with { Slot = 1 }, ErrorCode.IncompatibleStack);
        var race = await Task.WhenAll(e.ExecuteAsync(collect), e.ExecuteAsync(collect));
        Require(race.Count(x => x.Kind == ResultKind.Applied) == 1 && Backpack(await Snapshot(e)).Slots[5] == new ItemStack("roe", 1)
            && (await e.EventsAsync()).Count(x => x.Payload is FishPondProduced) == 1, "one item per harvest");
        Invalid(w with { Entities = w.Entities with { Buildings = [mature with { Pond = mature.Pond! with { Count = 5 } }] } });
    }

    public static Task Recovery() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 41 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var b = await Construct(e, a, BuildingKind.Pond);
            var epoch = (await Actor(e, a)).MovementEpoch;
            await Grant(e, 2, "lake-fish");
            await Apply(e, new StockFishPond(a, b.Id, 2, epoch, 2, 1));
            await Credit(e, 200);
            await Apply(e, new UpgradeBuilding(a, b.Id, 3, epoch, (await Snapshot(e)).Wallet.Version));
            await Morning(e);
            Require((await Snapshot(e)).Entities!.Buildings.Single() is { Level: 2, Pond.Produce: null }, "paused for upgrade");
            await Morning(e);
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var owner = await JoinFarm(restored);
        await Travel(restored, owner, "Farm", 11, 12);
        var ready = (await Snapshot(restored)).Entities!.Buildings.Single();
        await RejectWith(restored, new DemolishBuilding(owner, ready.Id, 6, 1), ErrorCode.ContainerNotEmpty);
        await RejectWith(restored, new RemovePondFish(owner, ready.Id, 6, 1, 2, 2), ErrorCode.ContainerNotEmpty);
        await Apply(restored, new CollectPondProduce(owner, ready.Id, 6, 1, 3, 2));
        await Apply(restored, new RemovePondFish(owner, ready.Id, 7, 1, 2, 3));
        await Apply(restored, new DemolishBuilding(owner, ready.Id, 8, 1));
        InitialWorld.Validate(await Snapshot(restored));
    });
}
