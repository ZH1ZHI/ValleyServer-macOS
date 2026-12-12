using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Standalone;

static class SleepTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    private static async Task<ReadyCheck> Pending(ServerEngine e) =>
        (await e.InspectAsync()).ReadyCheck ?? throw new Exception("missing check");

    public static async Task Quorum()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Join(e);
        var b = await Join(e, 2);
        await e.ExecuteAsync(new ApplyPlayerMovement(a, new(1, 2), 1, 0, 0));
        await e.SaveAsync();
        await e.DrainOutboundAsync(a);
        await e.DrainOutboundAsync(b);
        Check((await e.ExecuteAsync(new EnterBed(a, 1, 0))).Kind == ResultKind.Applied, "first sleeper");
        var check = await Pending(e);
        Check(check.Participants.SetEquals([1L, 2L]) && check.ReadyPlayers.IsEmpty, "snapshot all players");
        Check((await e.ExecuteAsync(new SetReady(b, check.Id, true, 0))).Error == ErrorCode.InvalidPhase, "awake cannot vote");
        await e.ExecuteAsync(new EnterBed(b, 1, 0));
        Check(!(await e.InspectAsync()).Save.Dirty, "waiting is runtime only");
        var votes = await Task.WhenAll(e.ExecuteAsync(new SetReady(a, check.Id, true, 1)),
            e.ExecuteAsync(new SetReady(b, check.Id, true, 1)));
        Check(votes.All(x => x.Kind == ResultKind.Applied), "independent votes");
        var view = await e.InspectAsync();
        Check(view.ReadyCheck is null && view.World.Calendar == new Calendar(1, 0, 2, 600) && view.OnlinePlayers.All(p =>
            p.Sleep == SleepState.Awake && p.SleepCheckId is null && p.SleepVersion == 4 && p.MovementEpoch == 1), "awake next morning");
        Check(view.OnlinePlayers[0].Position == new Position(2, 2)
            && store.Snapshot!.Players[0].ResumePosition == new Position(2, 2), "bed destination durable");
        var mine = (await e.DrainOutboundAsync(a)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        var other = (await e.DrainOutboundAsync(b)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        Check(mine.SequenceEqual(other) && mine.Count(x => x.Payload is PlayerReadyChanged { Ready: true }) == 2
            && mine.Count(x => x.Payload is PlayerSleepStateChanged { After: SleepState.Sleeping }) == 2, "same events");
        Check(mine.Select(x => x.Payload).Where(x => x is ReadyCheckStarted or ReadyCheckCompleted or ReadyCheckCancelled
            or DayTransitionStarted or DayStarted).ToArray() is [ReadyCheckStarted, ReadyCheckCompleted completed, DayTransitionStarted, DayStarted]
            && completed.Check.ReadyPlayers.SetEquals(check.Participants), "one transition");
        Check((await e.ExecuteAsync(new ApplyPlayerMovement(a, new(1, 2), 1, 1, 0))).Error == ErrorCode.StaleUpdate, "old movement");
        Check((await e.ExecuteAsync(new SetReady(a, check.Id, true, 1))).Error == ErrorCode.StaleEntity, "old vote");
        Check((await e.ExecuteAsync(new EnterBed(a, 1, 4))).Error == ErrorCode.StaleEntity, "old day");
    }

    public static async Task Cancel()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        Check((await e.BeginReadyCheckAsync(new(1))).Error == ErrorCode.InvalidPhase, "empty world");
        var a = await Join(e);
        var b = await Join(e, 2);
        await e.BeginReadyCheckAsync(new(1));
        var id = (await Pending(e)).Id;
        Check((await e.BeginReadyCheckAsync(new(1))).Kind == ResultKind.NoChange, "only one check");
        await e.ExecuteAsync(new EnterBed(a, 1, 0));
        await e.ExecuteAsync(new EnterBed(b, 1, 0));
        var vote = new SetReady(a, id, true, 1);
        await e.ExecuteAsync(vote);
        Check((await Pending(e)).ReadyPlayers.SetEquals([1L]), "not all ready");
        Check((await e.ExecuteAsync(vote with { ExpectedSleepVersion = 2 })).Kind == ResultKind.NoChange, "no duplicate");
        await e.ExecuteAsync(new SetReady(a, id, false, 2));
        Check((await Pending(e)).ReadyPlayers.IsEmpty && (await e.InspectAsync()).OnlinePlayers[0].Sleep == SleepState.InBed, "withdraw");
        Check((await e.ExecuteAsync(vote)).Error == ErrorCode.StaleEntity, "delayed vote rejected");
        await e.ExecuteAsync(new SetReady(b, id, true, 1));
        await e.ExecuteAsync(new LeaveBed(a, id, 3));
        var view = await e.InspectAsync();
        Check(view.ReadyCheck is null && view.OnlinePlayers.All(p => p.Sleep == SleepState.Awake)
            && view.World.Calendar.DayId == 1, "leaving cancels all");
        await e.ExecuteAsync(new EnterBed(a, 1, 4));
        var next = (await Pending(e)).Id;
        Check(next != id && (await e.CancelReadyCheckAsync(new(id))).Error == ErrorCode.StaleEntity
            && (await e.ExecuteAsync(new LeaveBed(a, id, 5))).Error == ErrorCode.StaleEntity, "previous round isolated");
        Check((await e.CancelReadyCheckAsync(new(next))).Kind == ResultKind.Applied, "host cancel");
        var log = await e.EventsAsync();
        Check(log.Select(x => x.Payload).OfType<ReadyCheckCancelled>().ToArray() is [
            { Reason: SleepCancellation.LeftBed, PlayerId: 1 }, { Reason: SleepCancellation.Host }]
            && !log.Any(x => x.Payload is DayTransitionStarted), "cancel events");
    }

    public static async Task Guards()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var enter = new EnterBed(a, 1, 0);
        Check((await e.ExecuteAsync(enter with { SessionId = Guid.Empty })).Error == ErrorCode.InvalidSession, "session");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 0));
        Check((await e.ExecuteAsync(enter)).Error == ErrorCode.OutOfReach, "wrong home");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Cabin", new(9, 9), 2, 1));
        Check((await e.ExecuteAsync(enter)).Error == ErrorCode.OutOfReach && (await e.InspectAsync()).ReadyCheck is null, "far away");
        await e.ExecuteAsync(new ApplyPlayerMovement(a, new(2, 2), 2, 0, 2));
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("tool", 1), 0, "test"));
        await e.ExecuteAsync(new SelectActiveItem(a, 2, 1));
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 0));
        await e.ExecuteAsync(new OpenChest(a, "starter"));
        var before = await e.InspectAsync();
        Check(before.ChestAccess.Length == 1 && before.OnlinePlayers[0].Power is not null, "fixture");
        await e.ExecuteAsync(enter);
        var view = await e.InspectAsync();
        Check(view.ChestAccess.IsEmpty && view.OnlinePlayers[0].Power is null, "release and interrupt");
        foreach (var input in new ServerCommand[] { new ApplyPlayerMovement(a, new(3, 3), 2, 1, 2),
            new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 2), new UseTool(a, new(2, 3), 2, 0, 2, 2),
            new DropItems(a, 0, 1, 2), new OpenChest(a, "starter") })
            Check((await e.ExecuteAsync(input)).Error == ErrorCode.InvalidPhase, "sleep guards");
        Check((await e.AcquireResourceLockAsync(new(a, new(ResourceKind.Rule, "board")))).Result.Error == ErrorCode.InvalidPhase, "lock");
        await e.ExecuteAsync(new LeaveBed(a, view.ReadyCheck!.Id, 1));
        Check((await e.ExecuteAsync(new OpenChest(a, "starter"))).Kind == ResultKind.Applied, "actions restored");
    }

    public static async Task Membership()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.ExecuteAsync(new EnterBed(a, 1, 0));
        var b = await Join(e, 2);
        Check((await e.InspectAsync()).ReadyCheck is null, "late join cancels");
        await e.ExecuteAsync(new EnterBed(a, 1, 2));
        var id = (await Pending(e)).Id;
        await e.ExecuteAsync(new SetReady(a, id, true, 3));
        await e.ExecuteAsync(new LeavePlayer(b));
        var view = await e.InspectAsync();
        Check(view.ReadyCheck is null && view.OnlinePlayers.Single().Sleep == SleepState.Awake
            && view.World.Calendar.DayId == 1, "disconnect cannot force sleep");
        await Join(e, 2);
        Check((await e.ExecuteAsync(new SetReady(b, id, true, 0))).Error == ErrorCode.InvalidSession, "old session");
        Check((await e.EventsAsync()).Select(x => x.Payload).OfType<ReadyCheckCancelled>().ToArray() is [
            { Reason: SleepCancellation.PlayerJoined }, { Reason: SleepCancellation.PlayerLeft }], "membership reasons");
    }

    public static async Task Boundary()
    {
        var seed = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
        var a = await Join(e);
        await Join(e, 2);
        await e.ExecuteAsync(new EnterBed(a, 1, 0));
        var id = (await Pending(e)).Id;
        await e.ExecuteAsync(new SetReady(a, id, true, 1));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        var view = await e.InspectAsync();
        Check(view.World.Calendar.DayId == 2 && view.ReadyCheck is null && view.OnlinePlayers.All(p => p.Sleep == SleepState.Awake),
            "forced end");
        var log = await e.EventsAsync();
        Check(log.Count(x => x.Payload is ReadyCheckCancelled { Reason: SleepCancellation.DayBoundary }) == 1
            && log.Count(x => x.Payload is DayStarted) == 1 && !log.Any(x => x.Payload is ReadyCheckCompleted), "no false quorum");
    }

    public static async Task Retry()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Join(e);
        await e.ExecuteAsync(new EnterBed(a, 1, 0));
        var id = (await Pending(e)).Id;
        store.Fail = true;
        var result = await e.ExecuteAsync(new SetReady(a, id, true, 1));
        store.Fail = false;
        var pending = await e.InspectAsync();
        Check(result.Error == ErrorCode.StorageFailed && pending.OnlinePlayers[0].Sleep == SleepState.Sleeping
            && pending.ReadyCheck is null && pending.Transition is not null, "committed vote stays frozen");
        Check((await e.ExecuteAsync(new LeaveBed(a, id, 3))).Error == ErrorCode.InvalidPhase, "too late to leave bed");
        Check((await e.RetryDayTransitionAsync(new(pending.Transition!.TransitionId))).Kind == ResultKind.Applied, "retry");
        Check((await e.InspectAsync()).OnlinePlayers[0].Sleep == SleepState.Awake &&
            (await e.EventsAsync()).Count(x => x.Payload is ReadyCheckCompleted) == 1, "wake once");
    }

    public static async Task Persistence()
    {
        var json = JsonSerializer.SerializeToNode(InitialWorld.Create())!;
        json["SchemaVersion"] = 20;
        foreach (var player in json["Players"]!.AsArray()) player!.AsObject().Remove("BedPosition");
        var legacy = json.Deserialize<WorldSnapshot>()!;
        var upgraded = InventoryModel.Upgrade(legacy);
        Check(upgraded.SchemaVersion == InitialWorld.CurrentSchema && upgraded.Players[0].BedPosition == new Position(2, 2)
            && upgraded.Players[1].BedPosition == new Position(3, 2)
            && upgraded.Revision == legacy.Revision + 1 && InventoryModel.Upgrade(upgraded) == upgraded, "v20 upgrade");
        foreach (var bed in new Position?[] { null, new(-1, 0), new(1.5, 2) })
        {
            try { InitialWorld.Validate(upgraded with { Players = upgraded.Players.SetItem(0, upgraded.Players[0] with { BedPosition = bed }) }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid bed");
        }
        var store = new MemoryStore();
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: upgraded))
        {
            var a = await Join(e);
            await e.ExecuteAsync(new EnterBed(a, 1, 0));
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        await Join(restored);
        var view = await restored.InspectAsync();
        Check(view.OnlinePlayers[0].Sleep == SleepState.Awake && view.ReadyCheck is null && view.World.Calendar.DayId == 1,
            "no restored votes or automatic sleep");
    }
}
