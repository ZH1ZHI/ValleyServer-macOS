using ValleyServer.Standalone;
using static FarmFixture;

static class IslandTests
{
    private static async Task<Guid> Resort(ServerEngine e)
    {
        var a = await JoinFarm(e);
        await Host(e.SpawnNpcAsync(new("Willow", "Town", new(5, 6), 1)));
        await Host(e.RecordWalnutAsync(new(1, WalnutSource.Beach, 0)), ErrorCode.OutOfReach);
        await UnlockIsland(e, a);
        await RejectWith(e, new SetResortState(a, 0, 2, true), ErrorCode.MissingPrerequisite);
        await Host(e.RecordWalnutAsync(new(1, WalnutSource.Beach, 0)));
        Require((await e.RecordWalnutAsync(new(1, WalnutSource.Beach, 1))).Kind == ResultKind.NoChange, "unique discovery");
        await RejectWith(e, new PurchaseIslandUpgrade(a, 1, 2, IslandUpgrade.Resort), ErrorCode.InsufficientFunds);
        await Walk(e, a, new(2, 5));
        await Host(e.RecordWalnutAsync(new(1, WalnutSource.Puzzle, 1)), ErrorCode.InvalidPayload);
        await RejectWith(e, new SolveIslandPuzzle(a, 1, 2, "123"), ErrorCode.InvalidPayload);
        await Apply(e, new SolveIslandPuzzle(a, 1, 2, "312"));
        await Walk(e, a, new(2, 2));
        await Apply(e, new PurchaseIslandUpgrade(a, 2, 2, IslandUpgrade.Resort));
        await Apply(e, new SetResortState(a, 3, 2, true));
        return a;
    }

    public static async Task Visitors()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Resort(e);
        await Host(e.ScheduleIslandVisitorsAsync(new(4, 1)));
        var w = await Snapshot(e);
        var npc = w.Entities!.Npcs.Single();
        Require(npc.LocationId == w.Community.IslandId && w.Island.Visitors.Single() == npc.Id, "visit starts");
        InitialWorld.Validate(w);
        Invalid(w with { Island = w.Island with { Visitors = [Guid.NewGuid()] } });
        await Host(e.RemoveNpcAsync(new(npc.Id, npc.Version)), ErrorCode.ResourceBusy);
        await Apply(e, new SetResortState(a, 5, 2, false));
        Require((await Snapshot(e)).Entities!.Npcs.Single().LocationId == "Town", "resort closed");
        await Apply(e, new SetResortState(a, 6, 2, true));
        Require((await e.ScheduleIslandVisitorsAsync(new(7, 1))).Kind == ResultKind.NoChange, "no second visit");
        store.Fail = true;
        await e.BeginDayTransitionAsync(new(1));
        Require((await Snapshot(e)).Island.Visitors.IsEmpty, "failed morning hidden");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        Require((await Snapshot(e)).Island.Visitors.Length == 1, "new visitors after commit");
        for (int i = 0; i < 18; i++) await e.AdvanceClockAsync(TimeSpan.FromSeconds(28));
        w = await Snapshot(e);
        Require(w.Calendar.TimeOfDay == 1800 && w.Island.Visitors.IsEmpty && w.Entities!.Npcs.Single().LocationId == "Town",
            "evening return");
        InitialWorld.Validate(w);
        await Host(e.UpdateRouteAsync(new(false, 2)));
        await Morning(e);
        Require((await Snapshot(e)).Island.Visitors.IsEmpty, "closed route blocks morning visits");
    }

    public static Task Requests() => WithDisk(async store =>
    {
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await Resort(e);
            await Walk(e, a, new(5, 5));
            await Host(e.RecordWalnutAsync(new(1, WalnutSource.Spring, 4)));
            await Walk(e, a, new(5, 2));
            await Host(e.RecordWalnutAsync(new(1, WalnutSource.Grove, 5)));
            await Walk(e, a, new(2, 2));
            await Apply(e, new PurchaseIslandUpgrade(a, 6, 2, IslandUpgrade.Workshop));
            await Grant(e, 2, "turnip");
            await Grant(e, 3, "egg");
            await RejectWith(e, new SubmitRaccoonRequest(a, 7, 2, 3, 2), ErrorCode.InsufficientItems);
            await Apply(e, new SubmitRaccoonRequest(a, 7, 2, 2, 2));
            await RejectWith(e, new SubmitRaccoonRequest(a, 7, 2, 3, 3), ErrorCode.StaleEntity);
            await Apply(e, new SubmitRaccoonRequest(a, 8, 2, 3, 3));
            var log = await e.EventsAsync();
            Require(log.Count(x => x.Payload is RaccoonRequestCompleted) == 2 && log.Count(x => x.Payload is GoldenWalnutFound) == 4
                && log.Count(x => x.Payload is SpecialCollectibleFound) == 1, "unique rewards");
            await e.SaveAsync();
        }
        await using var loaded = await ServerEngine.CreateAsync(store);
        var s = await JoinFarm(loaded);
        var w = await Snapshot(loaded);
        Require(w.Island is { Balance: 0, HasKeepsake: true } && w.Island.Finds.Count == 4, "island restore");
        await RejectWith(loaded, new SubmitRaccoonRequest(s, 9, 0, 3, 4), ErrorCode.MissingPrerequisite);
        Invalid(w with { Island = w.Island with { Finds = w.Island.Finds.Remove(WalnutSource.Beach) } });
        Invalid(w with { Island = w.Island with { Requests = [w.Island.Requests[1]] } });
    });
}
