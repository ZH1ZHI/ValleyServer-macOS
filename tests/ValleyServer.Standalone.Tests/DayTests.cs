using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Standalone;

static class DayTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    public static async Task EndDay()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var request = new BeginDayTransition(1);
        Check((await e.BeginDayTransitionAsync(request)).Error == ErrorCode.InvalidPhase, "empty running world stays paused");
        var a = await Join(e);
        var b = await Join(e, 2);
        await e.ApplyDamageAsync(new(1, 17, 0, "fall"));
        await e.ChangeStaminaAsync(new(1, -270, 1, "work"));
        await e.ApplyBuffAsync(new(a, "focus", 1, 200, "test", 0));
        await e.SetWorldFlagAsync(new(FlagTarget.Personal(1), "story.a", "yes", 0, "test"));
        await e.ExecuteAsync(new OpenChest(a, "starter"));
        await e.ExecuteAsync(new DropItems(a, 0, 1, 0));
        await e.DrainOutboundAsync(a);
        await e.DrainOutboundAsync(b);
        var before = (await e.InspectAsync()).World;
        Check(before.Entities!.Drops.Length == 1, "drop fixture");
        Check((await e.BeginDayTransitionAsync(request)).Kind == ResultKind.Applied, "early boundary");
        var view = await e.InspectAsync();
        var world = view.World;
        Check(view.Phase == WorldPhase.Running && view.Transition is null && !view.Save.Dirty
            && world.Calendar == new Calendar(1, 0, 2, 600) && world.Revision == before.Revision + 2, "next morning");
        Check(world.Players[0].Vitals is { Health: 100, Stamina: 270, Version: 3 }
            && world.Players[1].Vitals == PlayerVitals.Initial && view.OnlinePlayers.All(p => p.Buffs.IsEmpty)
            && view.ResourceLocks.IsEmpty && world.Entities!.Drops.IsEmpty, "recovery, locks and deadlines");
        Check(world.Players[0].PersonalFlags["story.a"].IsSet && world.LastSettlement is { DayId: 1 }
            && world.LastSettlement == store.Snapshot!.LastSettlement && store.Snapshot.Revision == world.Revision, "durable marker");
        var log = (await e.DrainOutboundAsync(a)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        var facts = log.Where(x => x.Payload is DayBoundaryReached or DayTransitionStarted or DaySettlementCompleted
            or OvernightWorldUpdated or DayTransitionSaveCompleted or DayStarted).ToArray();
        Check(facts.Select(x => x.Payload).ToArray() is [DayBoundaryReached, DayTransitionStarted, DaySettlementCompleted,
            OvernightWorldUpdated { RecoveredPlayers: 1 }, DayTransitionSaveCompleted, DayStarted { Calendar.DayId: 2 }]
            && facts.Skip(1).All(x => x.CorrelationId == world.LastSettlement!.TransitionId), "ordered day events");
        var other = (await e.DrainOutboundAsync(b)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        Check(facts.All(other.Contains) && log.Any(x => x.Payload is PlayerExhaustionChanged { Exhausted: false }), "both participants");
        Check((await e.BeginDayTransitionAsync(request)).Error == ErrorCode.StaleEntity, "cannot end tomorrow");
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Check((await e.InspectAsync()).World.Calendar.TimeOfDay == 610, "clock resumed");
    }

    public static async Task Calendar()
    {
        foreach (int season in new[] { 0, 3 })
        {
            var seed = InitialWorld.Create(new(2, season, 28, 2550));
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
            await Join(e);
            await e.AdvanceClockAsync(TimeSpan.FromSeconds(20));
            var expected = season == 3 ? new Calendar(3, 0, 1, 600) : new Calendar(2, 1, 1, 600);
            var w = (await e.InspectAsync()).World;
            Check(w.Calendar == expected && w.Calendar.DayId == seed.Calendar.DayId + 1, "rollover");
            var events = await e.EventsAsync();
            Check(events.Count(x => x.Payload is SeasonChanged) == 1 && events.Count(x => x.Payload is YearChanged) == (season == 3 ? 1 : 0),
                "calendar events once");
            await e.AdvanceClockAsync(TimeSpan.FromSeconds(6));
            Check((await e.InspectAsync()).World.Calendar.TimeOfDay == 600, "discard elapsed debt");
        }
    }

    public static async Task Retry()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Join(e);
        await e.ApplyDamageAsync(new(1, 20, 0, "test"));
        await e.SaveAsync();
        store.Fail = true;
        Check((await e.BeginDayTransitionAsync(new(1))).Error == ErrorCode.StorageFailed, "failed write");
        var pending = await e.InspectAsync();
        Check(pending.Phase == WorldPhase.TransitionPending && pending.World.Calendar.TimeOfDay == 2600
            && pending.World.Players[0].Vitals!.Health == 80 && pending.World.LastSettlement is null
            && pending.Transition is { Stage: DayStage.Saving, Failure: not null } && store.Snapshot!.Calendar.DayId == 1, "uncommitted");
        Check((await e.ExecuteAsync(new ApplyPlayerMovement(a, new(4, 4), 2, 0, 0))).Error == ErrorCode.InvalidPhase, "frozen");
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Check((await e.BeginDayTransitionAsync(new(1))).Error == ErrorCode.InvalidPhase
            && (await e.RetryDayTransitionAsync(new(Guid.NewGuid()))).Error == ErrorCode.StaleEntity, "only retry same ID");
        var retry = new RetryDayTransition(pending.Transition!.TransitionId);
        Check((await e.RetryDayTransitionAsync(retry)).Error == ErrorCode.StorageFailed, "repeat failure");
        store.Fail = false;
        await e.ExecuteAsync(new LeavePlayer(a));
        var boundarySave = await e.SaveAsync();
        Check((await e.RetryDayTransitionAsync(retry)).Kind == ResultKind.Applied, "recover");
        Check(store.Snapshot!.Revision > boundarySave.Revision && !(await e.InspectAsync()).Save.Dirty, "retry ahead of boundary save");
        Check((await e.RetryDayTransitionAsync(retry)).Error == ErrorCode.StaleEntity, "no double commit");
        var events = await e.EventsAsync();
        Check(events.Count(x => x.Payload is DayTransitionStarted) == 1 && events.Count(x => x.Payload is DaySettlementCompleted) == 1
            && events.Count(x => x.Payload is OvernightWorldUpdated) == 1 && events.Count(x => x.Payload is DayTransitionFailed) == 2
            && events.Count(x => x.Payload is DayStarted) == 1 && events.Count(x => x.Payload is PlayerHealed) == 1
            && store.Snapshot!.LastSettlement?.TransitionId == retry.TransitionId, "no repeat effects");
    }

    public static async Task Concurrent()
    {
        var store = new GateStore();
        var e = await ServerEngine.CreateAsync(store);
        var a = await Join(e);
        var prior = e.SaveAsync();
        var first = await store.Next();
        var end = e.BeginDayTransitionAsync(new(1));
        var frozen = await e.InspectAsync();
        Check(!end.IsCompleted && frozen.Phase == WorldPhase.TransitionPending, "wait for earlier write");
        first.Finish.SetResult();
        await prior;
        var commit = await store.Next();
        Check(commit.Snapshot.Calendar.DayId == 2 && (await e.InspectAsync()).World.Calendar.DayId == 1, "draft not yet visible");
        Check((await e.BeginDayTransitionAsync(new(1))).Error == ErrorCode.InvalidPhase, "single in-flight commit");
        await e.ExecuteAsync(new LeavePlayer(a));
        var stop = e.ShutdownAsync();
        await e.InspectAsync();
        Check(!stop.IsCompleted, "shutdown waits");
        commit.Finish.SetResult();
        Check((await end).Kind == ResultKind.Applied, "commit");
        var final = await store.Next();
        Check(final.Snapshot.Calendar.DayId == 2 && final.Snapshot.LastSettlement == commit.Snapshot.LastSettlement
            && final.Snapshot.Revision > commit.Snapshot.Revision, "shutdown cannot overwrite new day with old date");
        final.Finish.SetResult();
        await stop;
        Check(store.MaxConcurrent == 1, "one writer");
        await e.DisposeAsync();
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "day-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            await using (var e = await ServerEngine.CreateAsync(store, initialWorld: InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) }))
            {
                await Join(e);
                await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
                await e.SaveAsync();
            }
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var boundary = await e.InspectAsync();
                var pending = boundary.World.Players[0].Passout;
                Check(boundary.Phase == WorldPhase.TransitionPending && pending?.Reason == PassoutReason.DayBoundary, "load boundary");
                await e.AdvanceClockAsync(TimeSpan.Zero);
                Check((await e.InspectAsync()).World.Calendar.DayId == 2, "resume pending without joining");
                Check((await e.EventsAsync()).Select(x => x.Payload).OfType<PlayerRescued>().Single().Incident == pending,
                    "recover the original incident");
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            await restored.AdvanceClockAsync(TimeSpan.FromHours(1));
            var current = await restored.InspectAsync();
            Check(current.World.Calendar == new Calendar(1, 0, 2, 600) && current.World.LastSettlement?.DayId == 1
                && !(await restored.EventsAsync()).Any(x => x.Payload is DayStarted or DaySettlementCompleted or PlayerRescued), "no replay on restart");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static async Task OvernightFailure()
    {
        var seed = InitialWorld.Create(new(int.MaxValue, 3, 28, 2550));
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
        await Join(e);
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        var view = await e.InspectAsync();
        Check(view.Transition is { Failure: not null, Stage: DayStage.Overnight } && view.World.LastSettlement is null, "overflow");
        await e.RetryDayTransitionAsync(new(view.Transition!.TransitionId));
        var events = await e.EventsAsync();
        Check(events.Count(x => x.Payload is DaySettlementCompleted) == 1 && events.Count(x => x.Payload is DayTransitionFailed) == 2
            && !events.Any(x => x.Payload is DayStarted), "retry from failed stage");
    }

    public static Task Migration()
    {
        var json = JsonSerializer.SerializeToNode(InitialWorld.Create())!;
        json["SchemaVersion"] = 19;
        json.AsObject().Remove("LastSettlement");
        var legacy = json.Deserialize<WorldSnapshot>()!;
        var w = InventoryModel.Upgrade(legacy);
        Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.LastSettlement is null && w.Revision == 1
            && InventoryModel.Upgrade(w) == w, "upgrade once without fictitious settlement");
        foreach (var invalid in new[] { new DaySettlement(Guid.Empty, 1, 1), new DaySettlement(Guid.NewGuid(), 2, 1),
            new DaySettlement(Guid.NewGuid(), 1, 2) })
        {
            try { InitialWorld.Validate(w with { Calendar = new(1, 0, 2, 600), Conditions = DailyConditions.Create(w.WorldId, 2), Revision = 2, LastSettlement = invalid }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid commit marker");
        }
        return Task.CompletedTask;
    }
}
