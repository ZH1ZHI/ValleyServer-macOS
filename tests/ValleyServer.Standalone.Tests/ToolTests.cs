using System.Text.Json;
using ValleyServer.Standalone;

static class ToolTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static InventoryState Bag(WorldSnapshot world) => world.Entities!.Inventories.Single(i => i.Id == "player:1");
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    private static async Task<Guid> Ready(ServerEngine e)
    {
        var a = await Join(e);
        Check((await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("tool", 1), 0, "test"))).Kind == ResultKind.Applied, "grant");
        Check((await e.ExecuteAsync(new SelectActiveItem(a, 2, 1))).Kind == ResultKind.Applied, "hold");
        return a;
    }

    private static Task<CommandResult> Tick(ServerEngine e, int ms) =>
        e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(ms)));
    private static async Task<OnlinePlayer> Current(ServerEngine e) =>
        (await e.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);

    public static async Task Direct()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.ChangeStaminaAsync(new(1, -268, 0, "test"));
        var before = (await e.InspectAsync()).World;
        var request = new UseTool(a, new(2, 3), 2, 1, 0, 0);
        var results = await Task.WhenAll(e.ExecuteAsync(request), e.ExecuteAsync(request));
        Check(results.Count(x => x.Kind == ResultKind.Applied) == 1 && results.Count(x => x.Error == ErrorCode.StaleInventory) == 1, "one winner");
        var w = (await e.InspectAsync()).World;
        Check(w.Revision == before.Revision + 1 && w.Players[0].Vitals is { Version: 2, Exhausted: true }
            && Bag(w) is { Version: 3, ActiveSlot: 2 } && Bag(w).Slots[2]?.Instance?.Durability == 99, "one commit");
        var facts = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Check(facts.OfType<PlayerExhaustionChanged>().Single().Exhausted
            && facts.OfType<ToolUseResolved>().Single() is { PowerLevel: 0, StaminaSpent: 2 }
            && !facts.OfType<ToolPowerChanged>().Any(), "no charge needed");
    }

    public static async Task Charged()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.ChangeItemAttributesAsync(new("player:1", 2, 2, ItemQuality.Gold, 2, 1));
        var observer = await Join(e, 2);
        await e.SaveAsync();
        var before = (await e.InspectAsync()).World;
        var start = new BeginToolCharge(a, 3, 0);
        Check((await e.ExecuteAsync(start)).Kind == ResultKind.Applied, "start");
        Check((await e.ExecuteAsync(start)).Error == ErrorCode.StaleEntity, "start replay");
        await Tick(e, 499);
        Check((await Current(e)) is { Power.Level: 0, PowerVersion: 1 }, "fraction");
        await Tick(e, 1);
        Check((await Current(e)) is { Power.Level: 1, PowerVersion: 2 }, "boundary");
        await Tick(e, 2000);
        Check((await Current(e)) is { Power.Level: 3, PowerVersion: 4 } && !(await e.InspectAsync()).Save.Dirty, "cap, runtime only");
        var levels = (await e.EventsAsync()).Select(x => x.Payload).OfType<ToolPowerChanged>().Select(x => x.After!.Level);
        Check(levels.SequenceEqual([0, 1, 2, 3]), "every crossed threshold");
        await e.DrainOutboundAsync(observer);
        var use = new UseTool(a, new(1, 2), 3, 0, 4, 0);
        Check((await e.ExecuteAsync(use)).Kind == ResultKind.Applied, "release");
        var w = (await e.InspectAsync()).World;
        var id = Bag(before).Slots[2]!.Instance!.Id;
        Check(w.Revision == before.Revision + 1 && Bag(w).Slots[2] is { Quality: ItemQuality.Gold, Instance.Durability: 0 }
            && w.Players[0].Vitals!.Stamina == 265 && (await Current(e)) is { Power: null, PowerVersion: 5 }, "power spent");
        var events = (await e.DrainOutboundAsync(observer)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        Check(events.All(x => x.WorldRevision == w.Revision) && events.Select(x => x.CausationId).Distinct().Count() == 1, "one request");
        Check(events.Select(x => x.Payload).ToArray() is [ToolPowerChanged { Reason: ToolPowerReason.Used },
            PlayerStaminaChanged { RequestedDelta: -5 },
            ToolUseResolved { PowerLevel: 3, RemainingDurability: 0 } result, StatChanged { Stat: PlayerStat.ToolsUsed, After.Value: 1 },
            PlayerActionPresentationTriggered { PowerLevel: 3, ActionId: "tool.use" } action,
            SharedSoundTriggered { SoundId: "tool.hit" } sound, SharedVisualEffectTriggered { EffectId: "tool.dust" } effect]
            && result.InstanceId == id && action.ToolInstanceId == id && action.Target == use.Target
            && sound.Origin.Position == use.Target && effect.Origin == sound.Origin, "observer events");
        Check((await e.ExecuteAsync(new UseTool(a, new(1, 2), 4, 1, 5, 0))).Error == ErrorCode.ToolBroken, "broken");
        InitialWorld.Validate(w);
    }

    public static async Task Rejections()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        var b = await Join(e, 2);
        Check((await e.ExecuteAsync(new BeginToolCharge(b, 0, 0))).Error == ErrorCode.InvalidTool, "empty hand");
        await e.ExecuteAsync(new SelectActiveItem(b, 0, 0));
        Check((await e.ExecuteAsync(new UseTool(b, new(3, 3), 1, 0, 0, 0))).Error == ErrorCode.InvalidTool, "wood");
        await e.ChangeStaminaAsync(new(1, -268, 0, "test"));
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 0));
        await Tick(e, 1500);
        var power = await Current(e);
        Check(power.Power?.Level == 1, "base cap");
        var request = new UseTool(a, new(2, 3), 2, 1, 2, 0);
        var before = JsonSerializer.Serialize((await e.InspectAsync()).World);
        await e.DrainOutboundAsync(a);
        foreach (var (input, error) in new[] {
            (request with { SessionId = Guid.Empty }, ErrorCode.InvalidSession),
            (request with { ExpectedBackpackVersion = 1 }, ErrorCode.StaleInventory),
            (request with { ExpectedVitalsVersion = 0 }, ErrorCode.StaleEntity),
            (request with { ExpectedPowerVersion = 1 }, ErrorCode.StaleEntity),
            (request with { ExpectedMovementEpoch = 1 }, ErrorCode.StaleUpdate),
            (request with { Target = new(2.5, 3) }, ErrorCode.InvalidPayload),
            (request with { Target = new(double.NaN, 1) }, ErrorCode.InvalidPayload),
            (request with { Target = new(12, 12) }, ErrorCode.OutOfReach),
            (request, ErrorCode.InsufficientStamina) })
            Check((await e.ExecuteAsync(input)).Error == error, error.ToString());
        Check((await Current(e)) == power && JsonSerializer.Serialize((await e.InspectAsync()).World) == before
            && (await e.DrainOutboundAsync(a)).IsEmpty, "no partial cost or reset");
    }

    public static async Task Cancel()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 0));
        Check((await e.ExecuteAsync(new CancelToolCharge(a, 1))).Kind == ResultKind.Applied, "cancel");
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 2));
        Check((await e.ExecuteAsync(new CancelToolCharge(a, 1))).Error == ErrorCode.StaleEntity, "old cancel");
        await e.ChangeItemAttributesAsync(new("player:1", 2, 2, ItemQuality.Normal, 1));
        Check((await Current(e)) is { Power: null, PowerVersion: 4 }, "attribute change");
        await e.ExecuteAsync(new BeginToolCharge(a, 3, 4));
        await e.ExecuteAsync(new SelectActiveItem(a, 0, 3));
        var w = (await e.InspectAsync()).World;
        Check((await Current(e)) is { Power: null, PowerVersion: 6 } && w.Players[0].Vitals == PlayerVitals.Initial
            && Bag(w).Slots[2]!.Instance!.Durability == 100, "switch, free cancellation");
    }

    public static async Task Lifecycle()
    {
        var w = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: w);
        var a = await Ready(e);
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 0));
        var b = await Join(e, 2);
        var baseline = (await e.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
        Check(baseline.OnlinePlayers.Single(p => p.PlayerId == 1).Power is not null
            && baseline.OnlinePlayers.Single(p => p.PlayerId == 2).Power is null, "baseline");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 0));
        Check((await Current(e)) is { Power: null, PowerVersion: 2 }, "warp");
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 2));
        await e.ExecuteAsync(new LeavePlayer(a));
        a = await Join(e);
        Check((await Current(e)) is { Power: null, PowerVersion: 0 }, "new session");
        await e.ExecuteAsync(new BeginToolCharge(a, 2, 0));
        await Tick(e, 7000);
        Check((await Current(e)).Power is null && (await e.ExecuteAsync(new BeginToolCharge(a, 2, 2))).Error == ErrorCode.InvalidPhase, "day end");
        var reasons = (await e.EventsAsync()).Select(x => x.Payload).OfType<ToolPowerChanged>().Where(x => x.After is null).Select(x => x.Reason);
        Check(reasons.SequenceEqual([ToolPowerReason.Warped, ToolPowerReason.Left, ToolPowerReason.DayEnded]), "interruptions");
    }

    public static async Task Persistence()
    {
        var store = new MemoryStore();
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await Ready(e);
            await e.ExecuteAsync(new UseTool(a, new(2, 3), 2, 0, 0, 0));
            await e.ExecuteAsync(new BeginToolCharge(a, 3, 0));
            await Tick(e, 500);
            await e.SaveAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        await Join(restored);
        var w = (await restored.InspectAsync()).World;
        Check(Bag(w).Slots[2]!.Instance!.Durability == 99 && w.Players[0].Vitals!.Stamina == 268
            && (await Current(restored)) is { Power: null, PowerVersion: 0 }, "only costs persisted");
    }
}
