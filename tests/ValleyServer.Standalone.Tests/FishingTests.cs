using ValleyServer.Standalone;
using static FarmFixture;

static class FishingTests
{
    private static async Task<Guid> Rod(ServerEngine e)
    {
        var a = await JoinFarm(e);
        await Travel(e, a, "Farm");
        await Grant(e, 2, "fishing-rod");
        await Grant(e, 3, "bait", 2);
        await Apply(e, new SelectActiveItem(a, 2, 2));
        return a;
    }

    public static async Task Cast()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Rod(e);
        var cast = new BeginFishing(a, new(2, 3), 3, 3, 1);
        await RejectWith(e, cast with { Target = new(2, 1) }, ErrorCode.InvalidWaterSource);
        await RejectWith(e, cast with { BaitSlot = 0 }, ErrorCode.InsufficientItems);
        await Apply(e, cast);
        var attempt = (await Actor(e, a)).Fishing!;
        var reel = new ResolveFishingAttempt(a, attempt.Id, 5, 1);
        await RejectWith(e, reel, ErrorCode.InvalidPhase);
        await RejectWith(e, cast, ErrorCode.ResourceBusy);
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        await RejectWith(e, reel with { AttemptId = Guid.NewGuid() }, ErrorCode.StaleEntity);
        await RejectWith(e, reel with { TargetSlot = 0 }, ErrorCode.IncompatibleStack);
        var race = await Task.WhenAll(e.ExecuteAsync(reel), e.ExecuteAsync(reel));
        var w = await Snapshot(e);
        Require(race.Count(r => r.Kind == ResultKind.Applied) == 1 && Backpack(w).Version == 5
            && Backpack(w).Slots[2]!.Instance!.Durability == 99 && Backpack(w).Slots[3]!.Quantity == 1
            && Backpack(w).Slots[5] == new ItemStack("river-fish", 1)
            && w.Players[0].Activity.Counter(PlayerStat.FishCaught).Value == 1
            && w.Players[0].Skills[SkillKind.Fishing].Experience == 5 && w.Wallet.Balance(1, CurrencyKind.Voucher) == 1,
            "single catch, rod cost, bait, treasure, statistics");
        var log = (await e.EventsAsync()).Select(x => x.Payload).Where(p => p is FishingCastStarted or FishingBiteTriggered
            or FishCaught or FishingTreasureGranted or FishingAttemptEnded).ToArray();
        Require(log is [FishingCastStarted, FishingBiteTriggered, FishCaught, FishingTreasureGranted, FishingAttemptEnded],
            "timed catch order");
        InitialWorld.Validate(w);
    }

    public static async Task Interruption()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Rod(e);
        var cast = new BeginFishing(a, new(2, 3), null, 3, 1);
        await Apply(e, cast);
        var old = (await Actor(e, a)).Fishing!.Id;
        await Apply(e, new CancelFishing(a, old));
        await Apply(e, cast);
        await RejectWith(e, new CancelFishing(a, old), ErrorCode.StaleEntity);
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(28));
        await Apply(e, cast);
        await Apply(e, new ApplyPlayerMovement(a, new(1, 3), 2, 1, 1));
        await Apply(e, cast);
        await Grant(e, 5, "stone");
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(14));
        await RejectWith(e, new ResolveFishingAttempt(a, (await Actor(e, a)).Fishing!.Id, 6, 1), ErrorCode.StaleInventory);
        await Travel(e, a, "Town");
        await Apply(e, cast with { ExpectedBackpackVersion = 4, ExpectedMovementEpoch = 2 });
        await Apply(e, new LeavePlayer(a));
        var endings = (await e.EventsAsync()).Select(x => x.Payload).OfType<FishingAttemptEnded>().Select(x => x.Reason).ToArray();
        Require(endings.SequenceEqual(["cancel", "timeout", "moved", "warp", "leave"])
            && (await Snapshot(e)).Players[0].Activity.Counter(PlayerStat.FishCaught).Value == 0, "no accidental catches");
    }

    public static Task Pot() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 42 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Travel(e, a, "Town");
            await Grant(e, 2, "crab-pot");
            await Grant(e, 3, "bait");
            await RejectWith(e, new PlaceObject(a, 2, new(2, 1), 2), ErrorCode.InvalidWaterSource);
            await Apply(e, new PlaceObject(a, 2, new(1, 3), 2));
            string id = (await Snapshot(e)).Entities!.Objects.Single().Id;
            await Apply(e, new BaitCrabPot(a, id, 3, 0, 3, 1));
            await RejectWith(e, new CollectCrabPot(a, id, 3, 1, 4, 1), ErrorCode.InvalidPhase);
            await RejectWith(e, new RemoveObject(a, id, 2, 1, 4), ErrorCode.ResourceBusy);
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var b = await JoinFarm(r, 2);
        await Morning(r);
        await Morning(r);
        await Travel(r, b, "Town");
        var pot = (await Snapshot(r)).Entities!.Objects.Single();
        var collect = new CollectCrabPot(b, pot.Id, 2, 2, 0, (await Actor(r, b)).MovementEpoch);
        await Apply(r, collect);
        await RejectWith(r, collect, ErrorCode.StaleEntity);
        var w = await Snapshot(r);
        Require(Backpack(w, 2).Slots[2] == new ItemStack("lake-fish", 1)
            && (await r.EventsAsync()).Count(x => x.Payload is CrabPotCatchReady) == 1, "offline pot only produces once");
        Invalid(w with { Entities = w.Entities! with { Objects = [pot] } });
        InitialWorld.Validate(w);
    });
}
