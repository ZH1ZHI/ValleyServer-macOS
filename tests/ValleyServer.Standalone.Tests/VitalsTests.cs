using System.Collections.Immutable;
using ValleyServer.Standalone;

static class VitalsTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }
    private static PlayerVitals Stats(WorldSnapshot world, long id = 1) => world.Players.Single(p => p.Id == id).Vitals!;

    public static async Task Health()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        await Join(e);
        var observer = await Join(e, 2);
        await e.DrainOutboundAsync(observer);
        var before = (await e.InspectAsync()).World;
        Check((await e.ApplyHealingAsync(new(1, 1, 0, "rest"))).Kind == ResultKind.NoChange, "already full");
        Check((await e.ApplyDamageAsync(new(1, int.MaxValue, 0, "fall"))).Kind == ResultKind.Applied, "damage");
        var empty = (await e.InspectAsync()).World;
        Check(Stats(empty).Health == 0 && Stats(before).Health == 100 && Stats(empty, 2) == PlayerVitals.Initial, "floor and isolation");
        Check((await e.ApplyDamageAsync(new(1, 5, 1, "fall"))).Error == ErrorCode.InvalidPhase, "already down");
        Check((await e.ApplyHealingAsync(new(1, 20, 1, "rest"))).Error == ErrorCode.InvalidPhase, "rescue required");
        await e.RescuePlayerAsync(new(1, empty.Players[0].Passout!.Id));
        await e.ApplyHealingAsync(new(1, int.MaxValue, 2, "rest"));
        var w = (await e.InspectAsync()).World;
        Check(w.Revision == before.Revision + 3 && Stats(w) == (PlayerVitals.Initial with { Version = 3 }), "cap, version and no-ops");
        var events = (await e.DrainOutboundAsync(observer)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        Check(events.Length == 9 && events[0].Payload is PlayerHealthChanged { Before.Health: 100, After.Health: 0 }
            && events[1].Payload is PlayerDamaged { Applied: 100, Requested: int.MaxValue, Source: "fall" }
            && events[2].Payload is PlayerPassedOut { Incident.Reason: PassoutReason.HealthDepleted }
            && events[5].Payload is PlayerHealed { Applied: 1, Source: "rescue" }
            && events[6].Payload is PlayerRescued { Overnight: false }
            && events[8].Payload is PlayerHealed { Applied: 99 }, "observer receives actual settlement");
        Check(events[0].CausationId == events[1].CausationId && events[0].WorldRevision == events[1].WorldRevision, "one transaction");
    }

    public static async Task Stamina()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.DrainOutboundAsync(a);
        await e.ChangeStaminaAsync(new(1, -269.99m, 0, "tool"));
        Check((await e.ChangeStaminaAsync(new(1, -0.02m, 1, "tool"))).Error == ErrorCode.InsufficientStamina, "no partial payment");
        Check(Stats((await e.InspectAsync()).World).Stamina == 0.01m, "fraction retained");
        await e.ChangeStaminaAsync(new(1, -0.01m, 1, "tool"));
        Check(Stats((await e.InspectAsync()).World).Exhausted, "exact exhaustion");
        Check((await e.ChangeStaminaAsync(new(1, decimal.MinValue, 2, "tool"))).Error == ErrorCode.InsufficientStamina, "extreme cost");
        await e.ChangeStaminaAsync(new(1, 0.25m, 2, "rest"));
        await e.ChangeStaminaAsync(new(1, decimal.MaxValue, 3, "rest"));
        Check((await e.ChangeStaminaAsync(new(1, 1, 4, "rest"))).Kind == ResultKind.NoChange, "full");
        Check(Stats((await e.InspectAsync()).World) == (PlayerVitals.Initial with { Version = 4 }), "bounded recovery");
        var events = (await e.DrainOutboundAsync(a)).Select(x => ((EventUpdate)x.Payload).Event.Payload).ToArray();
        Check(events is [PlayerStaminaChanged, PlayerStaminaChanged { After.Stamina: 0 }, PlayerExhaustionChanged { Exhausted: true },
            PlayerStaminaChanged, PlayerExhaustionChanged { Exhausted: false }, PlayerStaminaChanged { After.Stamina: 270 }], "edge events only");
    }

    public static async Task Guards()
    {
        var world = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        Check((await e.ApplyDamageAsync(new(1, 1, 0, "fall"))).Error == ErrorCode.RoleUnavailable, "offline");
        var a = await Join(e);
        await e.DrainOutboundAsync(a);
        var before = (await e.InspectAsync()).World;
        Check((await e.ApplyDamageAsync(new(1, -1, 0, "fall"))).Error == ErrorCode.InvalidPayload, "negative damage");
        Check((await e.ApplyHealingAsync(new(1, 0, 0, "rest"))).Error == ErrorCode.InvalidPayload, "zero healing");
        Check((await e.ChangeStaminaAsync(new(1, 1, 0, " "))).Error == ErrorCode.InvalidPayload, "missing reason");
        Check((await e.ChangeStaminaAsync(new(1, -0.001m, 0, "tool"))).Error == ErrorCode.InvalidPayload, "precision");
        Check((await e.InspectAsync()).World.Revision == before.Revision && (await e.DrainOutboundAsync(a)).IsEmpty, "atomic rejection");
        var damage = new ApplyDamage(1, 10, 0, "fall");
        var results = await Task.WhenAll(e.ApplyDamageAsync(damage), e.ChangeStaminaAsync(new(1, -10, 0, "tool")));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.StaleEntity), "shared version");
        Check((await e.ApplyDamageAsync(damage)).Error == ErrorCode.StaleEntity, "replay");
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        Check((await e.ApplyHealingAsync(new(1, 2, 1, "rest"))).Error == ErrorCode.InvalidPhase, "day boundary");
        await e.ShutdownAsync();
        Check((await e.ChangeStaminaAsync(new(1, 1, 1, "rest"))).Error == ErrorCode.ServerStopping, "stopping");
    }

    public static async Task Persistence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vitals-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var old = InitialWorld.Create();
            var room = new LocationDefinition("Room", 8, 8, false, Guid.NewGuid());
            var obj = new WorldObjectState("sign1", "Room", new(1, 1), new("sign", 1));
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 10, Locations = old.Locations.Add(room),
                Players = old.Players.Select(p => p with { Vitals = null }).ToImmutableArray(), Entities = old.Entities! with { Objects = [obj] } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var w = (await e.InspectAsync()).World;
                Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == 1 && Stats(w) == PlayerVitals.Initial
                    && w.Entities!.Objects.Single() == obj && w.Locations.Contains(room), "v10 upgrade");
                var a = await Join(e);
                await e.ApplyDamageAsync(new(1, 30, 0, "fall"));
                await e.ChangeStaminaAsync(new(1, -270, 1, "tool"));
                await e.ExecuteAsync(new ChangePlayerLocation(a, "Room", new(2, 2), 2, 0));
                await e.ExecuteAsync(new LeavePlayer(a));
                var b = await Join(e);
                var baseline = (await e.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
                Check(Stats(baseline.World) is { Health: 70, Exhausted: true, Version: 2 }, "rejoin baseline");
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            await Join(restored);
            Check(Stats((await restored.InspectAsync()).World) is { Health: 70, Exhausted: true, Version: 2 }, "restart");
            Check((await restored.ChangeStaminaAsync(new(1, 1, 1, "rest"))).Error == ErrorCode.StaleEntity, "persistent version");
            Check((await restored.ChangeStaminaAsync(new(1, 2.5m, 2, "rest"))).Kind == ResultKind.Applied, "resume");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    public static Task Validation()
    {
        var w = InitialWorld.Create();
        var v = PlayerVitals.Initial;
        foreach (var bad in new PlayerVitals?[] { null, v with { Version = -1 }, v with { Health = -1 }, v with { Health = 101 },
            v with { MaxHealth = 0 }, v with { Stamina = -1 }, v with { Stamina = 271 }, v with { MaxStamina = 0 }, v with { Stamina = 0.001m } })
        {
            try { InitialWorld.Validate(w with { Players = w.Players.SetItem(0, w.Players[0] with { Vitals = bad }) }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid vitals accepted");
        }
        return Task.CompletedTask;
    }
}
