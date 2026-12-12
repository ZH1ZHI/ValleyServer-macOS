using ValleyServer.Standalone;
using static FarmFixture;

static class FestivalTests
{
    private static async Task<Guid> Start(ServerEngine e)
    {
        await Host(e.ScheduleFestivalAsync(new(1, (await Snapshot(e)).Revision)));
        var id = (await Snapshot(e)).Festivals.Single().Id;
        await Host(e.StartFestivalAsync(new(id, 0)));
        return id;
    }

    public static async Task Readiness()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var id = await Start(e);
        await RejectWith(e, new JoinFestival(a, id, 1, 0), ErrorCode.OutOfReach);
        await Travel(e, a, "Town");
        await Travel(e, b, "Town");
        await Apply(e, new JoinFestival(a, id, 1, 1));
        await Apply(e, new JoinFestival(b, id, 2, 1));
        await Apply(e, new SetFestivalReady(a, id, 3, 1, true));
        await Host(e.AdvanceFestivalPhaseAsync(new(id, 4)), ErrorCode.ResourceBusy);
        await Walk(e, a, new(9, 9));
        Require((await Actor(e, a)).ReadyFestival == null, "walking away cancels readiness");
        await Walk(e, a, new(2, 2));
        await Apply(e, new SetFestivalReady(a, id, 4, 1, true));
        await Apply(e, new LeavePlayer(b));
        await Host(e.AdvanceFestivalPhaseAsync(new(id, 5)));
        b = await JoinFarm(e, 2);
        await RejectWith(e, new SubmitFestivalAction(b, id, 6, 0, 0, 0), ErrorCode.InvalidPhase);
        await RejectWith(e, new SubmitFestivalAction(a, id, 6, 1, 0, 0), ErrorCode.InvalidPayload);
        await Host(e.AdvanceFestivalPhaseAsync(new(id, 6)));
        await RejectWith(e, new ClaimFestivalReward(a, id, 7, 1, 2, 0), ErrorCode.MissingPrerequisite);
        await Host(e.EndFestivalAsync(new(id, 7)));
        await Host(e.EndFestivalAsync(new(id, 8)), ErrorCode.InvalidPhase);
        await Host(e.ScheduleFestivalAsync(new(1, (await Snapshot(e)).Revision)), ErrorCode.ResourceBusy);
        await Host(e.ScheduleFestivalAsync(new(2, (await Snapshot(e)).Revision)));
        await Host(e.StartFestivalAsync(new((await Snapshot(e)).Festivals[^1].Id, 0)), ErrorCode.InvalidPhase);
        InitialWorld.Validate(await Snapshot(e));
    }

    public static Task Restore() => WithDisk(async store =>
    {
        Guid id;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var s = await JoinFarm(e);
            id = await Start(e);
            await Travel(e, s, "Town");
            await Apply(e, new JoinFestival(s, id, 1, 1));
            await Apply(e, new SetFestivalReady(s, id, 2, 1, true));
            await e.SaveAsync();
        }
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var s = await JoinFarm(e);
            await Host(e.AdvanceFestivalPhaseAsync(new(id, 3)), ErrorCode.ResourceBusy);
            await Apply(e, new SetFestivalReady(s, id, 3, 0, true));
            await Host(e.AdvanceFestivalPhaseAsync(new(id, 4)));
            await Grant(e, 2, "turnip", 3);
            var give = new SubmitFestivalAction(s, id, 5, 0, 2, 1);
            await Apply(e, give);
            await RejectWith(e, give, ErrorCode.StaleEntity);
            await Apply(e, give with { ExpectedVersion = 6, ExpectedBackpackVersion = 2 });
            await RejectWith(e, new ClaimFestivalReward(s, id, 7, 0, 3, 3), ErrorCode.InvalidPhase);
            await Host(e.AdvanceFestivalPhaseAsync(new(id, 7)));
            await RejectWith(e, new ClaimFestivalReward(s, id, 8, 0, 2, 3), ErrorCode.IncompatibleStack);
            await Apply(e, new ClaimFestivalReward(s, id, 8, 0, 3, 3));
            await Morning(e);
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(restored);
        await Travel(restored, a, "Town");
        await RejectWith(restored, new ClaimFestivalReward(a, id, 10, 1, 3, 4), ErrorCode.MissingPrerequisite);
        var w = await Snapshot(restored);
        var f = w.Festivals.Single();
        Require(f.Phase == FestivalPhase.Ended && f.Entries[1].Score == 4 && w.Players[0].Achievements.Contains(Milestone.Fair)
            && Backpack(w).Slots[3] is { DefinitionId: "berry", Quantity: 3 }, "contest results");
        Invalid(w with { Festivals = [f with { Entries = f.Entries.SetItem(1, f.Entries[1] with { Produce = [] }) }] });
    });

    public static async Task Retry()
    {
        var m = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(m);
        await JoinFarm(e);
        await Start(e);
        m.Fail = true;
        await e.BeginDayTransitionAsync(new(1));
        Require((await Snapshot(e)).Festivals.Single().Phase == FestivalPhase.Gathering
            && !(await e.EventsAsync()).Any(x => x.Payload is FestivalEnded), "end deferred");
        m.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        Require((await Snapshot(e)).Festivals.Single().Phase == FestivalPhase.Ended
            && (await e.EventsAsync()).Count(x => x.Payload is FestivalEnded) == 1, "day not blocked");
    }
}
