using ValleyServer.Standalone;
using static FarmFixture;

static class ObjectiveTests
{
    public static async Task Boards()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        async Task<UseTaskBoard> Command(Guid session, TaskAction action, bool team = false)
        {
            var actor = await Actor(e, session);
            var w = await Snapshot(e);
            return new(session, actor.MovementEpoch, w.Calendar.DayId, team, ObjectiveKind.Delivery, action,
                Backpack(w, actor.PlayerId).Version, 12);
        }
        async Task<TaskRow> Status(Guid session, bool team = false) =>
            (await e.GetTaskBoardAsync(session, team))!.Entries.Single(row => row.Kind == ObjectiveKind.Delivery);

        Require(await e.GetTaskBoardAsync(Guid.NewGuid(), true) == null, "no session should see the board");
        var take = await Command(a, TaskAction.Take);
        await RejectWith(e, take with { ExpectedDayId = 2 }, ErrorCode.StaleEntity);
        await RejectWith(e, take with { ExpectedMovementEpoch = 99 }, ErrorCode.StaleUpdate);
        await RejectWith(e, take with { Kind = (ObjectiveKind)44 }, ErrorCode.InvalidPayload);
        await Apply(e, take);
        await RejectWith(e, take, ErrorCode.ResourceBusy);
        Require((await Status(a)).Stage == QuestStage.Active && (await Status(b)).Stage == QuestStage.Offered,
            "private quest became visible to a second player");
        var pay = await Command(a, TaskAction.Submit);
        await RejectWith(e, pay with { ExpectedBackpackVersion = 13 }, ErrorCode.StaleInventory);
        await RejectWith(e, pay with { Kind = ObjectiveKind.Harvest }, ErrorCode.InvalidPhase);
        await Apply(e, pay);
        await RejectWith(e, pay, ErrorCode.InvalidPhase);
        var claim = await Command(a, TaskAction.Claim);
        await RejectWith(e, claim with { VisibleSlots = 1 }, ErrorCode.InventoryFull);
        await RejectWith(e, await Command(b, TaskAction.Claim), ErrorCode.InvalidPhase);
        Require((await Status(a)).Stage == QuestStage.Completed, "no space lost reward");
        await Apply(e, claim);
        await RejectWith(e, claim, ErrorCode.InvalidPhase);
        Require((await Status(a)).Stage == QuestStage.Claimed, "claim not shown");
        await Apply(e, take with { Kind = ObjectiveKind.Harvest });
        await Apply(e, take with { Kind = ObjectiveKind.Harvest, Action = TaskAction.Cancel });
        await RejectWith(e, take with { Kind = ObjectiveKind.Harvest }, ErrorCode.ResourceBusy);

        await Apply(e, take with { Team = true });
        await RejectWith(e, await Command(b, TaskAction.Take, true), ErrorCode.ResourceBusy);
        await RejectWith(e, await Command(b, TaskAction.Cancel, true), ErrorCode.InvalidPhase);
        Require((await Status(b, true)) is { Target: 6, Count: 0, Stage: QuestStage.Active }, "missing team order");
        await Apply(e, await Command(b, TaskAction.Submit, true));
        Require((await Status(a, true)) is { Count: 6, Stage: QuestStage.Completed }, "team hand-in");
        var first = await Command(a, TaskAction.Claim, true);
        var second = await Command(b, TaskAction.Claim, true);
        var results = await Task.WhenAll(e.ExecuteAsync(first), e.ExecuteAsync(second));
        var done = await Snapshot(e);
        Require(results.Count(t => t.Kind == ResultKind.Applied) == 1 &&
            done.Orders.Single().Stage == QuestStage.Claimed && Backpack(done).Slots[0]!.Quantity == 7 &&
            Backpack(done, 2).Slots[0]!.Quantity == 4 &&
            done.ItemFlows!.Count(f => f.RuleReference.StartsWith("quest:", StringComparison.Ordinal)) == 4,
            "team replay or lost delivery");
        InitialWorld.Validate(done);
        await Morning(e);
        Require((await Status(a, true)).Stage == QuestStage.Offered && (await Status(a)).Stage == QuestStage.Offered,
            "next-day availability");
        await RejectWith(e, first, ErrorCode.StaleUpdate);
    }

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

    public static Task Parcels() => WithDisk(async store =>
    {
        Guid packageId;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var sender = await Actor(e, a);
            var before = await Snapshot(e);
            var send = new SendSupplyParcel(a, sender.MovementEpoch, 1, 2, "wood", 3, Backpack(before).Version, 12);
            await RejectWith(e, send with { Recipient = 1 }, ErrorCode.InvalidPayload);
            await RejectWith(e, send with { Recipient = 90 }, ErrorCode.RoleUnavailable);
            await RejectWith(e, send with { Quantity = 0 }, ErrorCode.InvalidPayload);
            await RejectWith(e, send with { Quantity = 11 }, ErrorCode.InsufficientItems);
            await RejectWith(e, send with { ItemId = "tool" }, ErrorCode.InvalidPayload);
            await RejectWith(e, send with { ExpectedDayId = 3 }, ErrorCode.StaleEntity);
            await RejectWith(e, send with { ExpectedBackpackVersion = 99 }, ErrorCode.StaleInventory);
            await Host(e.SetPlayerPermissionAsync(new(1, PlayerPermissions.Containers, 0)));
            await RejectWith(e, send, ErrorCode.AccessDenied);
            await Host(e.SetPlayerPermissionAsync(new(1, PlayerPermissions.All, 1)));
            await Apply(e, send);
            var posted = await Snapshot(e);
            var mail = posted.Players.Single(p => p.Id == 2).Mail.Single();
            packageId = mail.Id;
            Require(Backpack(posted).Slots[0]!.Quantity == 7 && posted.ItemFlows!.Count == 1 &&
                mail is { Parcel.Sender: 1, DeliveryDay: 2, Status: MailStatus.Scheduled, Attachment.Quantity: 3 },
                "sender payment or offline delivery");
            await RejectWith(e, send with { ExpectedBackpackVersion = Backpack(posted).Version }, ErrorCode.PurchaseLimit);
            var b = await JoinFarm(e, 2);
            Require(await e.GetDeliveredMailAsync(b, 1) == null && await e.GetDeliveredMailAsync(a, 1) == null,
                "early delivery or privacy leak");
            await RejectWith(e, new ReadMail(b, packageId), ErrorCode.InvalidPhase);
            var later = new ScheduleMail(Guid.NewGuid(), 2, "already delivered", 1, new("stone", 1));
            await Host(e.ScheduleMailAsync(later));
            Require((await e.GetMailPageAsync(b, 1))!.Letters.Single().Number == 2, "inbox index skipped pending mail");
            await Apply(e, new LeavePlayer(b));
            await e.CheckpointAsync("mail before midnight");
            InitialWorld.Validate(posted);
            Invalid(posted with { ItemFlows = posted.ItemFlows!.RemoveAt(0) });
            var owner = posted.Players.Single(p => p.Id == 2);
            foreach (var broken in new[] { mail with { Parcel = mail.Parcel! with { Sender = 2 } },
                mail with { Attachment = new("stone", 3) }, mail with { Parcel = mail.Parcel! with { CostId = Guid.Empty } } })
                Invalid(posted with { Players = posted.Players.Replace(owner, owner with { Mail = [broken] }) });
        }

        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Morning(e);
            var b = await JoinFarm(e, 2);
            var delivered = await e.GetDeliveredMailAsync(b, 1);
            Require(delivered?.Id == packageId && delivered.Status == MailStatus.Delivered &&
                (await e.GetDeliveredMailAsync(b, 2))?.Key == "already delivered" &&
                (await e.GetMailPageAsync(a, 1))!.Letters.IsEmpty, "delivery after restart or private index");
            var claim = new CollectMail(b, packageId, Backpack(await Snapshot(e), 2).Version, 12);
            await RejectWith(e, claim, ErrorCode.InvalidPhase);
            await RejectWith(e, new ReadMail(a, packageId), ErrorCode.StaleEntity);
            await Apply(e, new ReadMail(b, packageId));
            await RejectWith(e, claim with { ExpectedBackpackVersion = 99 }, ErrorCode.StaleInventory);
            await Apply(e, claim);
            await RejectWith(e, claim, ErrorCode.InvalidPhase);
            await e.CheckpointAsync("mail claimed");
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var saved = await Snapshot(restored);
        Require(Backpack(saved, 2).Slots[0]?.Quantity == 13 && saved.ItemFlows!.Count == 2 &&
            saved.Players.Single(p => p.Id == 2).Mail[0].Status == MailStatus.Claimed, "duplicate or lost mail");
        InitialWorld.Validate(saved);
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
