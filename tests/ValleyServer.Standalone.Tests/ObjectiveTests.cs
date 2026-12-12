using ValleyServer.Standalone;
using static FarmFixture;

static class ObjectiveTests
{
    public static async Task Personal()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Apply(e, new AcceptQuest(a, ObjectiveKind.Delivery, 1));
        await RejectWith(e, new AcceptQuest(a, ObjectiveKind.Delivery, 1), ErrorCode.ResourceBusy);
        var q = (await Snapshot(e)).Players[0].Quests.Single();
        await RejectWith(e, new SubmitQuestItem(b, q.Id, 0, 0, 0), ErrorCode.StaleEntity);
        await RejectWith(e, new SubmitQuestItem(a, q.Id, 0, 1, 0), ErrorCode.InsufficientItems);
        await Apply(e, new SubmitQuestItem(a, q.Id, 0, 0, 0));
        await Apply(e, new AcceptQuest(a, ObjectiveKind.Fishing, 1));
        var fishing = (await Snapshot(e)).Players[0].Quests.Last();
        await Apply(e, new CancelQuest(a, fishing.Id, 0));
        await Apply(e, new AcceptQuest(a, ObjectiveKind.Harvest, 1));
        await Morning(e);
        await Morning(e);
        var claim = new ClaimQuestReward(a, q.Id, 1, 2, 1);
        await RejectWith(e, claim with { TargetSlot = 0 }, ErrorCode.IncompatibleStack);
        await Apply(e, claim);
        await RejectWith(e, claim, ErrorCode.StaleEntity);
        var w = await Snapshot(e);
        Require(w.Players[0].Quests.Select(q => q.Stage).SequenceEqual([QuestStage.Claimed, QuestStage.Cancelled, QuestStage.Expired])
            && w.Players[0].Activity.Counter(PlayerStat.QuestsCompleted).Value == 1 && Backpack(w).Slots[0]!.Quantity == 7,
            "only unfinished objectives expire");
        InitialWorld.Validate(w);
        Invalid(w with { ItemFlows = w.ItemFlows!.RemoveAt(1) });
    }

    public static async Task Team()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new() { JournalCapacity = 1 });
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Apply(e, new AcceptQuest(a, ObjectiveKind.Fishing, 1));
        await Host(e.OfferSpecialOrderAsync(new(ObjectiveKind.Fishing, 1)));
        var order = (await Snapshot(e)).Orders.Single();
        await Apply(e, new AcceptSpecialOrder(b, order.Id, 0));
        var fact = new RecordCollectionEntry(1, CollectionKind.Caught, "river-fish", 2, ItemQuality.Normal, 0, "fixture");
        await Host(e.RecordCollectionEntryAsync(fact));
        await Host(e.RecordCollectionEntryAsync(fact), ErrorCode.StaleEntity);
        await Host(e.RecordCollectionEntryAsync(fact with { PlayerId = 2 }));
        var claim = new ClaimQuestReward(a, order.Id, 3, 2, 0);
        var race = await Task.WhenAll(e.ExecuteAsync(claim), e.ExecuteAsync(claim with { SessionId = b }));
        var w = await Snapshot(e);
        Require(w.Players[0].Quests.Single().Stage == QuestStage.Completed && w.Players[1].Quests.IsEmpty
            && w.Orders.Single() is { Stage: QuestStage.Claimed, Count: 4, LastCounters.Count: 2 }
            && race.Count(x => x.Kind == ResultKind.Applied) == 1, "direct progression independent of journal retention");
        InitialWorld.Validate(w);
    }

    public static Task Offline() => WithDisk(async store =>
    {
        var m = new MemoryStore { Fail = true, Snapshot = InitialWorld.Create() with { SchemaVersion = 46 } };
        var mail = new ScheduleMail(Guid.NewGuid(), 1, "gift", 2, new("wood", 2));
        await using (var e = await ServerEngine.CreateAsync(m))
        {
            var a = await JoinFarm(e);
            await JoinFarm(e, 2);
            await Apply(e, new AcceptQuest(a, ObjectiveKind.Monsters, 1));
            await Host(e.OfferSpecialOrderAsync(new(ObjectiveKind.Harvest, 1)));
            await Host(e.ScheduleMailAsync(mail));
            await RejectWith(e, new ReadMail(a, mail.MailId), ErrorCode.InvalidPhase);
            await Apply(e, new LeavePlayer(a));
            await Host(e.IncrementStatAsync(new(1, PlayerStat.MonstersDefeated, 1, 0, "fixture")));
            await e.BeginDayTransitionAsync(new(1));
            Require((await Snapshot(e)).Players[0].Mail.Single().Status == MailStatus.Scheduled, "no early delivery");
            m.Fail = false;
            await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
            await store.WriteAsync(Guid.NewGuid(), await Snapshot(e));
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var owner = await JoinFarm(r);
        await Morning(r);
        await Morning(r);
        var w = await Snapshot(r);
        Require(w.Players[0].Quests.Single().Stage == QuestStage.Completed && w.Players[0].Mail.Single().Status == MailStatus.Delivered
            && w.Orders.Single().Stage == QuestStage.Expired, "offline completion, mail and team failure");
        await Apply(r, new ReadMail(owner, mail.MailId));
    });

    public static async Task Mail()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var letter = new ScheduleMail(Guid.NewGuid(), 1, "parcel", 1, new("hat", 1));
        await Host(e.ScheduleMailAsync(letter));
        await Host(e.ScheduleMailAsync(letter with { PlayerId = 2 }), ErrorCode.InvalidPayload);
        var b = await JoinFarm(e, 2);
        var baseline = (await e.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
        Require(baseline.World.Players[0].Mail.IsEmpty, "mail privacy");
        await RejectWith(e, new ReadMail(b, letter.MailId), ErrorCode.StaleEntity);
        var claim = new ClaimMailAttachment(a, letter.MailId, 2, 0);
        await RejectWith(e, claim, ErrorCode.InvalidPhase);
        await Apply(e, new ReadMail(a, letter.MailId));
        await RejectWith(e, claim with { TargetSlot = 0 }, ErrorCode.IncompatibleStack);
        await Apply(e, claim);
        await RejectWith(e, claim, ErrorCode.InvalidPhase);
        Require((await e.ScheduleMailAsync(letter)).Kind == ResultKind.NoChange && Backpack(await Snapshot(e)).Slots[2]!.Instance != null,
            "duplicate scheduling cannot regrant");
        InitialWorld.Validate(await Snapshot(e));
    }
}
