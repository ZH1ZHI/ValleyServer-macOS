using System.Text.Json;
using ValleyServer.Standalone;

static class PresentationTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    private static readonly PresentationOrigin Cabin = new("Cabin", new(2, 2));
    private static TriggerSharedSound Sound() => new(Guid.NewGuid(), Cabin, "bell", 0.75);
    private static TriggerPlayerActionPresentation Action(Guid session) => new(Guid.NewGuid(), session, 0, "wave", 600);
    private static async Task<EventEnvelope[]> Signals(ServerEngine e, Guid session) =>
        (await e.DrainOutboundAsync(session)).Select(m => m.Payload).OfType<EventUpdate>()
            .Select(m => m.Event).Where(m => m.Payload is PresentationEvent).ToArray();

    public static async Task Audience()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var b = await Join(e, 2);
        var lobby = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(lobby));
        await e.DrainOutboundAsync(a);
        await e.DrainOutboundAsync(b);
        await e.DrainOutboundAsync(lobby);
        await e.SaveAsync();
        var before = (await e.InspectAsync()).World;
        await e.TriggerSharedSoundAsync(Sound() with { Radius = 1 });
        await e.TriggerSharedVisualEffectAsync(new(Guid.NewGuid(), Cabin, "glow", 250, 0.9));
        await e.TriggerPlayerActionPresentationAsync(Action(a));
        var mine = await Signals(e, a);
        var theirs = await Signals(e, b);
        Check(mine.Select(m => m.Payload).ToArray() is [SharedSoundTriggered { Volume: 0.75 }, SharedVisualEffectTriggered
            { EffectId: "glow", DurationMs: 250 }] && theirs.Length == 2 && theirs[0] == mine[0], "inclusive radius and shared envelope");
        Check(theirs[1].Payload is PlayerActionPresentationTriggered { PlayerId: 1, Facing: 2, ActionId: "wave", MovementEpoch: 0 } action
            && action.SessionId == a && action.Origin == Cabin && action.DurationMs == 600, "server actor identity");
        Check((await e.DrainOutboundAsync(lobby)).IsEmpty && (await e.DrainOutboundAsync(a)).IsEmpty, "no lobby or repeated delivery");
        var view = await e.InspectAsync();
        Check(!view.Save.Dirty && JsonSerializer.Serialize(before) == JsonSerializer.Serialize(view.World)
            && mine.Concat(theirs).All(m => m.WorldRevision == before.Revision), "no persistent writes");
    }

    public static async Task Warp()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var b = await Join(e, 2);
        await e.TriggerSharedSoundAsync(Sound());
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(4, 4), 3, 0));
        Check((await Signals(e, a)).Length == 0, "discard old scene queue");
        await Signals(e, b);
        Check((await e.TriggerPlayerActionPresentationAsync(Action(a))).Error == ErrorCode.StaleUpdate, "stale actor epoch");
        await e.TriggerSharedSoundAsync(Sound() with { Origin = new("Farm", new(4, 4)) });
        await e.TriggerSharedVisualEffectAsync(new(Guid.NewGuid(), Cabin, "glow", 200));
        await e.TriggerPlayerActionPresentationAsync(Action(a) with { ExpectedMovementEpoch = 1 });
        Check((await Signals(e, a)).Select(x => x.Payload).ToArray() is [SharedSoundTriggered { Origin.LocationId: "Farm" }]
            && (await Signals(e, b)).Select(x => x.Payload).ToArray() is [SharedVisualEffectTriggered { Origin.LocationId: "Cabin" }],
            "always-active subscriptions do not leak signals");
    }

    public static async Task Validation()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.DrainOutboundAsync(a);
        foreach (var bad in new[] { Sound() with { OperationId = Guid.Empty }, Sound() with { SoundId = "../file" },
            Sound() with { Volume = double.NaN }, Sound() with { Volume = 1.1 }, Sound() with { Radius = double.PositiveInfinity },
            Sound() with { Radius = 0 }, Sound() with { Origin = new("Cabin", new(-1, 2)) },
            Sound() with { Origin = new("Cabin", new(2, double.NaN)) } })
            Check((await e.TriggerSharedSoundAsync(bad)).Error == ErrorCode.InvalidPayload, "bad sound");
        Check((await e.TriggerSharedVisualEffectAsync(new(Guid.NewGuid(), Cabin, "flash", 0))).Error == ErrorCode.InvalidPayload, "duration");
        Check((await e.TriggerPlayerActionPresentationAsync(Action(a) with { DurationMs = 60001 })).Error == ErrorCode.InvalidPayload, "too long");
        Check((await e.TriggerPlayerActionPresentationAsync(Action(Guid.Empty))).Error == ErrorCode.InvalidSession, "missing actor");
        Check((await e.TriggerSharedSoundAsync(Sound() with { Origin = new("missing", new(1, 1)) })).Error == ErrorCode.InvalidLocation, "missing scene");
        Check((await e.TriggerSharedSoundAsync(Sound() with { Origin = new("Town", new(1, 1)) })).Error == ErrorCode.InvalidPhase, "inactive");
        Check((await e.DrainOutboundAsync(a)).IsEmpty && !(await e.EventsAsync()).Any(m => m.Payload is PresentationEvent), "no signals");
        await e.CreateLocationAsync(new("room", 8, 8));
        var old = (await e.InspectAsync()).World.Locations.Single(x => x.Id == "room").InstanceId!.Value;
        await e.RetireLocationAsync(new("room", old));
        await e.CreateLocationAsync(new("room", 8, 8));
        await e.ExecuteAsync(new ChangePlayerLocation(a, "room", new(2, 2), 2, 0));
        var request = Sound() with { Origin = new("room", new(2, 2), old) };
        Check((await e.TriggerSharedSoundAsync(request)).Error == ErrorCode.StaleEntity, "old instance");
        var current = (await e.InspectAsync()).World.Locations.Single(x => x.Id == "room").InstanceId;
        Check((await e.TriggerSharedSoundAsync(request with { Origin = request.Origin with { InstanceId = current } })).Kind == ResultKind.Applied
            && ((SharedSoundTriggered)(await Signals(e, a)).Single().Payload).Origin.InstanceId == current, "corrected retry and instance");
    }

    public static async Task Retries()
    {
        var seed = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new() { PresentationHistoryCapacity = 2 }, seed);
        var a = await Join(e);
        var sound = Sound();
        var race = await Task.WhenAll(e.TriggerSharedSoundAsync(sound), e.TriggerSharedSoundAsync(sound));
        Check(race.Count(x => x.Kind == ResultKind.Applied) == 1 && race.Count(x => x.Kind == ResultKind.NoChange) == 1, "one signal");
        Check((await e.TriggerSharedVisualEffectAsync(new(sound.OperationId, Cabin, "flash", 100))).Error == ErrorCode.InvalidPayload,
            "conflicting operation");
        Check((await Signals(e, a)).Length == 1, "no duplicate");
        await e.TriggerSharedSoundAsync(Sound());
        await e.ExecuteAsync(new LeavePlayer(a));
        Check((await e.DrainOutboundAsync(a)).IsEmpty, "pending cues discarded");
        var b = await Join(e);
        Check((await Signals(e, b)).Length == 0 && (await e.TriggerSharedSoundAsync(sound)).Kind == ResultKind.NoChange, "no reconnect replay");
        await e.TriggerSharedSoundAsync(Sound());
        Check((await e.TriggerSharedSoundAsync(sound)).Kind == ResultKind.Applied, "bounded history evicts oldest");
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        Check((await e.TriggerSharedSoundAsync(Sound())).Error == ErrorCode.InvalidPhase, "day boundary");
    }

    public static async Task Backpressure()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new() { OutboundCapacity = 2 });
        var a = await Join(e);
        await e.TriggerSharedSoundAsync(Sound());
        Check((await e.DrainOutboundAsync(a)).Select(m => m.Payload).ToArray() is [AvailablePlayers, JoinBaseline], "baseline has priority");
        for (int i = 0; i < 6; i++) await e.TriggerSharedSoundAsync(Sound() with { SoundId = $"bell{i}" });
        await e.ExecuteAsync(new ApplyPlayerMovement(a, new(2, 3), 1, 1, 0));
        var messages = await e.DrainOutboundAsync(a);
        Check(messages.Length == 2 && messages[0].Sequence < messages[1].Sequence
            && messages.Select(m => ((EventUpdate)m.Payload).Event.Payload).ToArray()
                is [SharedSoundTriggered { SoundId: "bell5" }, PlayerPositionChanged]
            && (await e.InspectAsync()).OnlinePlayers.Length == 1, "bounded, ordered, reliable update wins");
    }

    public static async Task Persistence()
    {
        var store = new MemoryStore();
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await Join(e);
            await e.TriggerSharedSoundAsync(Sound());
            await e.TriggerSharedVisualEffectAsync(new(Guid.NewGuid(), Cabin, "spark", 200));
            await e.TriggerPlayerActionPresentationAsync(Action(a));
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var session = await Join(restored);
        Check((await Signals(restored, session)).Length == 0 && !(await restored.EventsAsync()).Any(x => x.Payload is PresentationEvent),
            "no saved signals");
    }
}
