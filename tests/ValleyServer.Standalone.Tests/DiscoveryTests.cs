using ValleyServer.Standalone;
using static FarmFixture;

static class DiscoveryTests
{
    public static Task Progress() => WithDisk(async store =>
    {
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await e.DrainOutboundAsync(b);
            await RejectWith(e, new ResolveTreasure(a, 2, 0, 0), ErrorCode.MissingPrerequisite);
            await RejectWith(e, new ClaimMasteryReward(a, 2, 0, 0), ErrorCode.MissingPrerequisite);
            await Grant(e, 2, "field-guide", 2);
            await Apply(e, new ReadBook(a, 2, 1, 0));
            await RejectWith(e, new ReadBook(a, 2, 1, 0), ErrorCode.StaleInventory);
            Require((await e.ExecuteAsync(new ReadBook(a, 2, 2, 0))).Kind == ResultKind.NoChange, "guide once");
            await Host(e.GrantSkillExperienceAsync(new(1, SkillKind.Fishing, 2249, 0, "demo")));
            await Host(e.GrantSkillExperienceAsync(new(2, SkillKind.Fishing, 2249, 0, "demo")));
            var w = await Snapshot(e);
            Require(Backpack(w).Slots[2]!.Quantity == 1 && w.Players[0].MasteryExperience == 100 && w.Players[1].MasteryExperience == 99,
                "power applies to reader");
            await RejectWith(e, new ClaimMasteryReward(a, 0, 2, 0), ErrorCode.IncompatibleStack);
            await Apply(e, new ClaimMasteryReward(a, 3, 2, 0));
            await Apply(e, new ReadSecretNote(a, 3, 3, 0));
            await RejectWith(e, new ResolveTreasure(a, 3, 4, 0), ErrorCode.OutOfReach);
            await Travel(e, a, "Farm", 6, 6);
            await Apply(e, new ResolveTreasure(a, 3, 4, 1));
            var log = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
            Require(log.OfType<MasteryExperienceGained>().First().Amount == 100
                && log.OfType<AchievementUnlocked>().Select(x => x.Key).SequenceEqual([Milestone.Reader, Milestone.Mastery, Milestone.Treasure])
                && log.OfType<PerfectionProgressChanged>().Last().Earned == 3, "achievement deltas");
            Require(!(await e.DrainOutboundAsync(b)).Select(m => m.Payload).OfType<EventUpdate>()
                .Any(x => x.Event.Payload is AchievementUnlocked or SecretNoteRead or TreasureResolved or BookRead), "private discoveries");
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var s = await JoinFarm(restored);
        var saved = await Snapshot(restored);
        Require((await restored.ExecuteAsync(new ResolveTreasure(s, 3, 5, 0))).Kind == ResultKind.NoChange
            && (await restored.ExecuteAsync(new ClaimMasteryReward(s, 3, 5, 0))).Kind == ResultKind.NoChange
            && Backpack(saved).Slots[3] is { DefinitionId: "ore", Quantity: 5 }, "no replay after restore");
        var p = saved.Players[0];
        Invalid(saved with { Players = saved.Players.SetItem(0, p with { Discoveries = p.Discoveries with { Note = null } }) });
        Invalid(saved with { Players = saved.Players.SetItem(0, p with { Achievements = p.Achievements.Add(Milestone.Keepsake) }) });
    });

    public static async Task Evaluation()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        await UnlockIsland(e, a);
        await Host(e.EvaluateAchievementAsync(new(1, 0)), ErrorCode.StaleEntity);
        await Host(e.EvaluateAchievementAsync(new(1, (await Snapshot(e)).Revision)));
        Require((await e.EvaluateAchievementAsync(new(1, (await Snapshot(e)).Revision))).Kind == ResultKind.NoChange,
            "repeat evaluation");
        store.Fail = true;
        await e.BeginDayTransitionAsync(new(1));
        Require((await Snapshot(e)).Players[1].Achievements.IsEmpty, "pending evaluation hidden");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        await Morning(e);
        Require((await Snapshot(e)).Players.All(p => p.Achievements.SetEquals([Milestone.Island]))
            && (await e.EventsAsync()).Count(x => x.Payload is AchievementUnlocked) == 2, "offline achievement once");
    }
}
