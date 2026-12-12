using ValleyServer.Standalone;

static class PassoutTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    public static async Task Rescue()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(4, 4), 2, 0));
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("tool", 1), 0, "test"));
        await e.ExecuteAsync(new SelectActiveItem(a, 2, 1));
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 0));
        var key = new ResourceKey(ResourceKind.Rule, "test");
        await e.AcquireResourceLockAsync(new(a, key));
        var before = await e.InspectAsync();
        Check(before.OnlinePlayers.Single().Power != null && before.ResourceLocks.Length == 1, "fixture");
        await e.ApplyDamageAsync(new(1, 100, 0, "fall"));
        var down = await e.InspectAsync();
        var incident = down.World.Players[0].Passout!;
        Check(incident.LocationId == "Farm" && incident.Position == new Position(4, 4)
            && down.World.Revision == before.World.Revision + 1 && down.ResourceLocks.IsEmpty
            && down.OnlinePlayers.Single().Power is null, "atomic collapse");
        Check((await e.ExecuteAsync(new ApplyPlayerMovement(a, new(3, 3), 2, 1, 1))).Error == ErrorCode.InvalidPhase
            && (await e.AcquireResourceLockAsync(new(a, key))).Result.Error == ErrorCode.InvalidPhase
            && (await e.ExecuteAsync(new EnterBed(a, 1, 0))).Error == ErrorCode.InvalidPhase
            && (await e.BeginReadyCheckAsync(new(1))).Error == ErrorCode.InvalidPhase, "cannot act");
        Check((await e.RescuePlayerAsync(new(1, Guid.NewGuid()))).Error == ErrorCode.StaleEntity, "wrong incident");
        var results = await Task.WhenAll(e.RescuePlayerAsync(new(1, incident.Id)), e.RescuePlayerAsync(new(1, incident.Id)));
        var restored = await e.InspectAsync();
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.StaleEntity)
            && restored.OnlinePlayers.Single() is { LocationId: "Cabin", MovementEpoch: 2, Position: { X: 2, Y: 2 } }
            && restored.World.Players[0] is { Passout: null, Vitals.Health: 1 }, "one return");
        Check((await e.ExecuteAsync(new ApplyPlayerMovement(a, new(3, 3), 2, 2, 1))).Error == ErrorCode.StaleUpdate, "old movement");
        Check((await e.DrainOutboundAsync(a)).Last(m => m.Payload is LocationBaseline).Payload is LocationBaseline { Location.Id: "Cabin" }, "home baseline");
    }

    public static async Task Exhaustion()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var b = await Join(e, 2);
        Check((await e.ResolvePassoutAsync(new(1, 1, 0))).Error == ErrorCode.InvalidPhase, "healthy");
        await e.ChangeStaminaAsync(new(1, -270, 0, "work"));
        Check((await e.InspectAsync()).World.Players[0].Passout is null, "can still eat");
        await e.ExecuteAsync(new EnterBed(b, 1, 0));
        Check((await e.ResolvePassoutAsync(new(1, 1, 0))).Error == ErrorCode.StaleEntity
            && (await e.ResolvePassoutAsync(new(1, 2, 1))).Error == ErrorCode.StaleEntity, "stale rules");
        await e.ResolvePassoutAsync(new(1, 1, 1));
        Check((await e.ResolvePassoutAsync(new(1, 1, 1))).Kind == ResultKind.NoChange, "duplicate");
        var view = await e.InspectAsync();
        Check(view.ReadyCheck is null && view.World.Players[0].Passout?.Reason == PassoutReason.Exhaustion, "cancel sleep");
        await e.ExecuteAsync(new LeavePlayer(a));
        a = await Join(e);
        Check((await e.DrainOutboundAsync(a)).Any(m => m.Payload is JoinBaseline j && j.World.Players[0].Passout != null), "rejoin");
        await e.ExecuteAsync(new EnterBed(b, 1, 2));
        var check = (await e.InspectAsync()).ReadyCheck!;
        Check(check.Participants.SetEquals([2L]), "only conscious vote");
        await e.ExecuteAsync(new SetReady(b, check.Id, true, 3));
        var events = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Check(events.OfType<PlayerPassedOut>().Single().PlayerId == 1
            && events.OfType<PlayerRescued>().Single() is { PlayerId: 1, Overnight: true, After.Stamina: 270 }
            && (await e.InspectAsync()).World.Calendar.DayId == 2, "no collapse for sleeper");
    }

    public static async Task Retry()
    {
        var store = new MemoryStore { Fail = true };
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: InitialWorld.Create(new(1, 0, 1, 2550)));
        var a = await Join(e);
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(6, 6), 2, 0));
        Check((await e.AdvanceClockAsync(TimeSpan.FromSeconds(7))).Error == ErrorCode.StorageFailed, "failed save");
        var failed = await e.InspectAsync();
        Check(failed.World.Players[0] is { ResumeLocationId: "Farm", Passout.Reason: PassoutReason.DayBoundary }
            && !(await e.EventsAsync()).Any(x => x.Payload is PlayerRescued), "draft hidden");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new(failed.Transition!.TransitionId));
        var events = (await e.EventsAsync()).Select(x => x.Payload).Where(p =>
            p is PlayerPassedOut or DayTransitionSaveCompleted or PlayerRescued or DayStarted).ToArray();
        Check(events is [PlayerPassedOut, DayTransitionSaveCompleted, PlayerRescued, DayStarted]
            && store.Snapshot!.Players[0] is { Passout: null, ResumeLocationId: "Cabin", Vitals.Version: 0 }
            && (await e.InspectAsync()).OnlinePlayers.Single().LocationId == "Cabin", "commit before rescue even at full vitals");
    }

    public static async Task Persistence()
    {
        var w = InitialWorld.Create();
        var legacy = w with { SchemaVersion = 22, Players = w.Players.SetItem(0, w.Players[0] with
            { Vitals = PlayerVitals.Initial with { Health = 0 } }) };
        var store = new MemoryStore { Snapshot = legacy };
        await using (var e = await ServerEngine.CreateAsync(store)) await e.SaveAsync();
        var saved = store.Snapshot!;
        var player = saved.Players[0];
        Check(saved.SchemaVersion == InitialWorld.CurrentSchema && player.Passout?.Reason == PassoutReason.HealthDepleted, "legacy zero health");
        foreach (var bad in new PassoutState?[] { null, player.Passout! with { Id = Guid.Empty },
            player.Passout! with { Position = new(5, 5) }, player.Passout! with { Reason = PassoutReason.DayBoundary } })
        {
            try
            {
                InitialWorld.Validate(saved with { Players = saved.Players.SetItem(0, player with { Passout = bad }) });
                throw new Exception("invalid incident accepted");
            }
            catch (InvalidDataException) { }
        }
        await using var restarted = await ServerEngine.CreateAsync(store);
        await Join(restarted, 2);
        await restarted.BeginDayTransitionAsync(new(1));
        Check(store.Snapshot!.Players[0] is { Passout: null, Vitals.Health: 100 }
            && (await restarted.EventsAsync()).Count(x => x.Payload is PlayerRescued { PlayerId: 1 }) == 1, "offline rescue");
    }
}
