using ValleyServer.Standalone;

static class BuffTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }
    private static Task<CommandResult> Tick(ServerEngine e, int seconds) =>
        e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(seconds)));
    private static async Task<OnlinePlayer> Current(ServerEngine e) =>
        (await e.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);

    public static async Task Refresh()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var b = await Join(e, 2);
        await e.DrainOutboundAsync(b);
        await e.SaveAsync();
        var before = (await e.InspectAsync()).World;
        var request = new ApplyBuff(a, "speed", 1, 2, "meal", 0);
        Check((await e.ApplyBuffAsync(request)).Kind == ResultKind.Applied, "apply");
        var initial = await Current(e);
        Check(initial.Buffs["speed"].ExpiresAtStep == 2 && !(await e.InspectAsync()).Save.Dirty, "runtime only");
        Check((await e.ApplyBuffAsync(request with { ExpectedVersion = 1 })).Error == ErrorCode.BuffAlreadyActive, "one active ID");
        Check((await e.InspectAsync()).World.Revision == before.Revision, "world revision isolated");
        await Tick(e, 7);
        var refresh = new RefreshBuff(a, "speed", 3, 3, "drink", 1);
        Check((await e.RefreshBuffAsync(refresh)).Kind == ResultKind.Applied, "refresh");
        Check((await e.RefreshBuffAsync(refresh with { ExpectedVersion = 2 })).Kind == ResultKind.NoChange, "identical refresh");
        await Tick(e, 7);
        var current = await Current(e);
        Check(current.Buffs["speed"] is { Strength: 3, AppliedAtStep: 0, ExpiresAtStep: 4, Source: "drink" }
            && initial.Buffs["speed"].Strength == 1, "old deadline ignored, prior snapshot immutable");
        await Tick(e, 13);
        Check((await Current(e)).Buffs.Count == 1, "fractional clock step");
        await Tick(e, 1);
        Check((await Current(e)) is { BuffVersion: 3, Buffs.Count: 0 }, "expired at new boundary");
        await Tick(e, 14);
        var changes = (await e.DrainOutboundAsync(b)).Select(x => ((EventUpdate)x.Payload).Event.Payload)
            .Where(x => x is BuffApplied or BuffRefreshed or BuffExpired or BuffRemoved).ToArray();
        Check(changes is [BuffApplied { Version: 1 }, BuffRefreshed { Before.Strength: 1, After.Strength: 3 },
            BuffExpired { Version: 3, Buff.Source: "drink" }], "replicate exactly once");
    }

    public static async Task Removal()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.ApplyBuffAsync(new(a, "focus", 2, 2, "meal", 0));
        var remove = new RemoveBuff(a, "focus", "cleansed", 1);
        var race = await Task.WhenAll(e.RemoveBuffAsync(remove), e.RefreshBuffAsync(new(a, "focus", 5, 2, "drink", 1)));
        Check(race[0].Kind == ResultKind.Applied && race[1].Error == ErrorCode.StaleEntity, "single winner");
        Check((await e.RemoveBuffAsync(remove with { ExpectedVersion = 2 })).Kind == ResultKind.NoChange, "missing effect");
        await e.ApplyBuffAsync(new(a, "focus", 1, 4, "meal", 2));
        Check((await e.RemoveBuffAsync(remove)).Error == ErrorCode.StaleEntity, "old removal cannot remove replacement");
        await Tick(e, 14);
        Check((await Current(e)).Buffs["focus"].Strength == 1, "old expiry cannot remove replacement");
        var log = await e.EventsAsync();
        Check(log.Count(x => x.Payload is BuffRemoved { Reason: "cleansed" }) == 1 && !log.Any(x => x.Payload is BuffExpired), "no double removal");
    }

    public static async Task Baselines()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Join(e);
        await e.ApplyBuffAsync(new(a, "speed", 1, 3, "meal", 0));
        var b = await Join(e, 2);
        var join = (await e.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
        Check(join.OnlinePlayers.Single(p => p.PlayerId == 1).Buffs.ContainsKey("speed"), "join snapshot");
        await e.ApplyBuffAsync(new(b, "speed", 2, 4, "drink", 0));
        await e.DrainOutboundAsync(a);
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Town", new(1, 1), 2, 0));
        var scene = (await e.DrainOutboundAsync(a)).Select(x => x.Payload).OfType<LocationBaseline>().Single();
        Check(scene.Players.Single().Buffs["speed"].Strength == 1, "warp keeps effects");
        await e.SaveAsync();
        await using (var restored = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = store.Snapshot }))
        {
            await Join(restored);
            Check((await Current(restored)).Buffs.IsEmpty, "runtime effects not saved");
        }
        await e.ExecuteAsync(new LeavePlayer(a));
        var fresh = await Join(e);
        Check((await Current(e)) is { BuffVersion: 0, Buffs.Count: 0 }, "reconnect clean");
        Check((await e.ApplyBuffAsync(new(a, "speed", 9, 1, "old", 0))).Error == ErrorCode.InvalidSession, "old session");
        Check((await e.InspectAsync()).OnlinePlayers.Single(p => p.SessionId == b).Buffs["speed"].Strength == 2, "other player independent");
        var log = await e.EventsAsync();
        Check(log.Single(x => x.Payload is BuffRemoved { PlayerId: 1 }).Sequence < log.Single(x => x.Payload is PlayerLeft { PlayerId: 1 }).Sequence, "cleanup before departure");
        await e.ShutdownAsync();
        Check((await e.EventsAsync()).Count(x => x.Payload is BuffRemoved) == 2, "shutdown cleanup");
        Check((await e.RemoveBuffAsync(new(fresh, "speed", "end", 0))).Error == ErrorCode.ServerStopping, "stop guard");
    }

    public static async Task Boundary()
    {
        var world = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var a = await Join(e);
        await e.ApplyBuffAsync(new(a, "z", 1, 1, "test", 0));
        await e.ApplyBuffAsync(new(a, "a", 1, 1, "test", 1));
        await e.ApplyBuffAsync(new(a, "next", 1, 2, "test", 2));
        await Tick(e, 21);
        await Tick(e, 21);
        var log = await e.EventsAsync();
        var expired = log.Select(x => x.Payload).OfType<BuffExpired>().ToArray();
        Check(expired is [BuffExpired { Buff.Id: "a", Version: 4 }, BuffExpired { Buff.Id: "z", Version: 5 }], "deterministic simultaneous expiry");
        Check(log.Last(x => x.Payload is BuffExpired).Sequence < log.Single(x => x.Payload is DayBoundaryReached).Sequence, "resolve before transition");
        Check((await Current(e)).Buffs.Single().Key == "next", "clock pause");
        Check((await e.RemoveBuffAsync(new(a, "next", "end", 5))).Error == ErrorCode.InvalidPhase, "frozen phase");
    }

    public static async Task Guards()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.DrainOutboundAsync(a);
        var request = new ApplyBuff(a, "focus", 1, 1, "meal", 0);
        foreach (var invalid in new[] { request with { Strength = 0 }, request with { DurationSteps = -1 },
            request with { BuffId = " " }, request with { Source = "" }, request with { DurationSteps = 0 } })
            Check((await e.ApplyBuffAsync(invalid)).Error == ErrorCode.InvalidPayload, "invalid effect");
        Check((await e.RefreshBuffAsync(new(a, "focus", 1, 1, "meal", 0))).Error == ErrorCode.InvalidBuff, "missing refresh");
        Check((await Current(e)).BuffVersion == 0 && (await e.DrainOutboundAsync(a)).IsEmpty, "rejections atomic");
        var results = await Task.WhenAll(e.ApplyBuffAsync(request), e.ApplyBuffAsync(request));
        Check(results.Count(x => x.Kind == ResultKind.Applied) == 1 && results.Count(x => x.Error == ErrorCode.StaleEntity) == 1, "concurrent replay");
    }
}
