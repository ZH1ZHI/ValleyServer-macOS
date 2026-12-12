using ValleyServer.Standalone;
using static FarmFixture;

static class StoryTests
{
    public static Task Story() => WithDisk(async store =>
    {
        Guid id;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Host(e.StartStoryEventAsync(new(1, 1)), ErrorCode.MissingPrerequisite);
            await UnlockIsland(e, a);
            await Travel(e, a, "Town");
            await Host(e.StartStoryEventAsync(new(1, (await Snapshot(e)).Revision)));
            var active = (await Snapshot(e)).Players[0].Story!;
            id = active.Id;
            await Host(e.CompleteStoryEventAsync(new(1, id)), ErrorCode.MissingPrerequisite);
            await Host(e.ScheduleMailAsync(new(id, 2, "duplicate", 1)), ErrorCode.AccessDenied);
            await Host(e.SetWorldFlagAsync(new(FlagTarget.Personal(1), active.FlagKey, "bad", 0, "test")), ErrorCode.AccessDenied);
            await Apply(e, new ChooseStoryOption(a, id, StoryOption.Angler));
            await RejectWith(e, new ChooseStoryOption(a, id, StoryOption.Grower), ErrorCode.InvalidPhase);
            await e.SaveAsync();
        }
        await using var loaded = await ServerEngine.CreateAsync(store);
        await Host(loaded.CompleteStoryEventAsync(new(1, id)));
        var s = await JoinFarm(loaded);
        Require((await loaded.ExecuteAsync(new SkipStoryEvent(s, id))).Kind == ResultKind.NoChange, "no duplicate skip");
        await Apply(loaded, new ReadMail(s, id));
        await Apply(loaded, new ClaimMailAttachment(s, id, 2, 0));
        var b = await JoinFarm(loaded, 2);
        await Travel(loaded, b, "Town");
        await Host(loaded.StartStoryEventAsync(new(2, (await Snapshot(loaded)).Revision)));
        var story = (await Snapshot(loaded)).Players[1].Story!;
        await Apply(loaded, new SkipStoryEvent(b, story.Id));
        var w = await Snapshot(loaded);
        Require(Backpack(w).Slots[2] is { DefinitionId: "bait", Quantity: 2 }
            && w.Players[1].Story is { Skipped: true, Choice: StoryOption.Grower }
            && w.Players[1].Mail.Single().Attachment?.DefinitionId == "turnip-seed", "choice or default mail");
        var facts = await loaded.EventsAsync();
        Require(facts.Count(x => x.Payload is StoryEventCompleted) == 2 && facts.Count(x => x.Payload is StoryEventSkipped) == 1
            && facts.Count(x => x.Payload is WorldFlagChanged) == 2, "one outcome per story");
        InitialWorld.Validate(w);
        Invalid(w with { Players = w.Players.SetItem(1, w.Players[1] with { PersonalFlags = w.Players[1].PersonalFlags.Clear() }) });
    });

    private static async Task Win(ServerEngine e, Guid a, bool first)
    {
        await Apply(e, new StartMinigame(a, 1));
        for (int i = 0; i < 3; i++)
        {
            var run = (await Actor(e, a)).Minigame!;
            var c = new SubmitMinigameAction(a, run.Id, i, run.Signal, 2, 0);
            if (first && i == 2)
            {
                await RejectWith(e, c with { TargetSlot = 0 }, ErrorCode.IncompatibleStack);
                Require((await Actor(e, a)).Minigame == run, "retry a failed payout");
            }
            await Apply(e, c);
            await RejectWith(e, c, ErrorCode.StaleEntity);
            if (i < 2)
            {
                await RejectWith(e, c with { Round = i + 1 }, ErrorCode.InvalidPhase);
                await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
            }
        }
    }

    public static async Task Arcade()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Travel(e, a, "Town");
        await Win(e, a, true);
        await Win(e, a, false);
        var w = await Snapshot(e);
        Require(w.Players[0].Arcade.Best == 3 && Backpack(w).Slots[2]!.Quantity == 1
            && (await e.EventsAsync()).Count(x => x.Payload is MinigameRewardGranted) == 1, "only first win pays");
        InitialWorld.Validate(w);
        Invalid(w with { Players = w.Players.SetItem(0, w.Players[0] with { Arcade = new(3) }) });
        await Apply(e, new StartMinigame(a, 1));
        var run = (await Actor(e, a)).Minigame!;
        await Apply(e, new SubmitMinigameAction(a, run.Id, 0, (SignalColor)(((int)run.Signal + 1) % 3), 2, 1));
        await Apply(e, new StartMinigame(a, 1));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(28));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Require((await Actor(e, a)).Minigame == null, "timeout");
        await Apply(e, new StartMinigame(a, 1));
        await Apply(e, new LeavePlayer(a));
        a = await JoinFarm(e);
        Require((await Actor(e, a)).Minigame == null && (await e.EventsAsync()).Count(x => x.Payload is MinigameSessionEnded) == 5,
            "session released on exit");
    }
}
