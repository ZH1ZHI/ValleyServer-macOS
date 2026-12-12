using System.Text.Json;
using ValleyServer.Standalone;

static class FoodTests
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

    private static async Task Grant(ServerEngine e, string food = "stew", int count = 1) =>
        Check((await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2,
            new(food, count, ItemQuality.Gold), 0, "fixture"))).Kind == ResultKind.Applied, "grant");

    private static Task<CommandResult> Tick(ServerEngine e, int seconds) =>
        e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(seconds)));

    public static async Task Meal()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var observer = await Join(e, 2);
        await Grant(e);
        await e.ExecuteAsync(new SelectActiveItem(a, 2, 1));
        await e.ApplyDamageAsync(new(1, 7, 0, "fall"));
        await e.ChangeStaminaAsync(new(1, -270, 1, "work"));
        await e.DrainOutboundAsync(observer);
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(new ConsumeFood(a, 2, 2, 2, 0))).Kind == ResultKind.Applied, "eat");
        var world = (await e.InspectAsync()).World;
        Check(world.Revision == before.Revision + 1 && Bag(world) is { Version: 3, ActiveSlot: null }
            && Bag(world).Slots[2] is null && Bag(before).Slots[2]?.Quantity == 1, "one commit");
        var vitals = world.Players.Single(p => p.Id == 1).Vitals;
        Check(vitals is { Health: 100, Stamina: 50, Version: 3, Exhausted: false }, "combined restoration");
        var flow = world.ItemFlows![^1];
        Check(flow is { Kind: ItemFlowKind.Consume, RuleReference: "food:stew", Item.Quantity: 1,
            Item.Quality: ItemQuality.Gold } && flow.WorldRevision == world.Revision, "traceable consumption");
        var events = (await e.DrainOutboundAsync(observer)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        Check(events.All(x => x.WorldRevision == world.Revision) && events.Select(x => x.CausationId).Distinct().Count() == 1, "causation");
        var facts = events.Select(x => x.Payload).ToArray();
        Check(!facts.OfType<ItemsConsumed>().Any() && facts.OfType<ActiveItemChanged>().Single() is
            { BeforeSlot: null, AfterSlot: null, Item: null, BackpackVersion.InventoryId: "" }
            && facts.OfType<PlayerHealthChanged>().Single().After == vitals && facts.OfType<PlayerStaminaChanged>().Single().After == vitals
            && facts.OfType<PlayerHealed>().Single() is { Requested: 20, Applied: 7 }
            && !facts.OfType<PlayerExhaustionChanged>().Single().Exhausted, "observer changes");
        Check((await e.DrainOutboundAsync(a)).Select(m => m.Payload).OfType<EventUpdate>()
            .Select(m => m.Event.Payload).OfType<ItemsConsumed>().Single().Flow == flow, "owner sees exact food cost");
        Check(facts.OfType<FoodConsumed>().Single() == new FoodConsumed(1, flow.OperationId, flow.Item, 7, 50,
            facts.OfType<BuffApplied>().Single().Buff), "meal summary");
        InitialWorld.Validate(world);
    }

    public static async Task Refresh()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await Grant(e, count: 2);
        Check((await e.ExecuteAsync(new ConsumeFood(a, 2, 1, 0, 0))).Kind == ResultKind.Applied, "buff only");
        var next = new ConsumeFood(a, 2, 2, 0, 1);
        Check((await e.ExecuteAsync(next)).Kind == ResultKind.NoChange, "identical effect");
        await Tick(e, 7);
        Check((await e.ExecuteAsync(next)).Kind == ResultKind.Applied, "refresh");
        await Tick(e, 14);
        var view = await e.InspectAsync();
        Check(view.OnlinePlayers.Single().Buffs["focus"] is { Strength: 2, AppliedAtStep: 0, ExpiresAtStep: 4, Source: "food:stew" }
            && view.World.Players[0].Vitals == PlayerVitals.Initial && Bag(view.World).Slots[2] is null, "new deadline");
        await Tick(e, 7);
        Check((await e.InspectAsync()).OnlinePlayers.Single() is { BuffVersion: 3, Buffs.Count: 0 }, "expiry");
        var events = await e.EventsAsync();
        Check(events.Count(x => x.Payload is BuffRefreshed) == 1 && events.Count(x => x.Payload is BuffExpired) == 1
            && !events.Any(x => x.Payload is PlayerHealthChanged or PlayerStaminaChanged), "only buff changes");
    }

    public static async Task Berry()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await Grant(e, "berry", 2);
        Check((await e.ExecuteAsync(new ConsumeFood(a, 2, 1, 0, 0))).Kind == ResultKind.NoChange, "full");
        await e.ChangeStaminaAsync(new(1, -12.25m, 0, "work"));
        var request = new ConsumeFood(a, 2, 1, 1, 0);
        var results = await Task.WhenAll(e.ExecuteAsync(request), e.ExecuteAsync(request));
        Check(results.Count(x => x.Kind == ResultKind.Applied) == 1 && results.Count(x => x.Error == ErrorCode.StaleInventory) == 1, "one winner");
        var view = await e.InspectAsync();
        Check(Bag(view.World).Slots[2]?.Quantity == 1 && view.OnlinePlayers.Single().BuffVersion == 0
            && view.World.Players[0].Vitals is { Stamina: 270, Version: 2 }, "partial stack");
        Check((await e.EventsAsync()).Select(x => x.Payload).OfType<FoodConsumed>().Single()
            is { HealthRestored: 0, StaminaRestored: 12.25m, ChangedBuff: null }, "actual gains");
    }

    public static async Task Rejections()
    {
        var world = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var a = await Join(e);
        await Grant(e);
        var request = new ConsumeFood(a, 2, 1, 0, 0);
        await e.DrainOutboundAsync(a);
        var before = JsonSerializer.Serialize((await e.InspectAsync()).World);
        foreach (var (invalid, error) in new[] {
            (request with { SessionId = Guid.Empty }, ErrorCode.InvalidSession),
            (request with { ExpectedBackpackVersion = 0 }, ErrorCode.StaleInventory),
            (request with { ExpectedVitalsVersion = 1 }, ErrorCode.StaleEntity),
            (request with { ExpectedBuffVersion = 1 }, ErrorCode.StaleEntity),
            (request with { SourceSlot = -1 }, ErrorCode.InvalidSlot),
            (request with { SourceSlot = 0 }, ErrorCode.NotEdible),
            (request with { SourceSlot = 3 }, ErrorCode.InsufficientItems) })
            Check((await e.ExecuteAsync(invalid)).Error == error, error.ToString());
        Check(JsonSerializer.Serialize((await e.InspectAsync()).World) == before && (await e.DrainOutboundAsync(a)).IsEmpty, "rollback");
        await Tick(e, 7);
        Check((await e.ExecuteAsync(request)).Error == ErrorCode.InvalidPhase, "day transition");
    }

    public static async Task Persistence()
    {
        var w = InitialWorld.Create();
        var entities = w.Entities!;
        var defs = entities.ItemDefinitions.RemoveAll(d => d.Food is not null);
        foreach (var effect in new FoodEffect[] { new(0, 0), new(-1, 0), new(1, 0.001m), new(0, 0, new("focus", 1, 0)) })
        {
            var invalid = entities with { ItemDefinitions = defs.Add(new("bad", "Bad", 9, Food: effect)) };
            try { InitialWorld.Validate(w with { Entities = invalid }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid food accepted");
        }
        var old = w with { SchemaVersion = 13, Entities = entities with { ItemDefinitions = defs.Add(new("berry", "Custom", 5)) },
            Players = w.Players.SetItem(0, w.Players[0] with { KnownRecipes = ["sign"] }) };
        string path = Path.Combine(Path.GetTempPath(), "food-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            await store.WriteAsync(Guid.NewGuid(), old);
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var migrated = (await e.InspectAsync()).World;
                Check(migrated.SchemaVersion == InitialWorld.CurrentSchema && migrated.Revision == 1
                    && migrated.Entities!.ItemDefinitions.Single(d => d.Id == "berry").Food is null, "preserve custom definition");
                var a = await Join(e);
                await Grant(e);
                await e.ApplyDamageAsync(new(1, 30, 0, "fall"));
                await e.ExecuteAsync(new ConsumeFood(a, 2, 1, 1, 0));
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            await Join(restored);
            var view = await restored.InspectAsync();
            Check(view.World.Players[0].KnownRecipes.SequenceEqual(["sign"]) && view.World.Players[0].Vitals!.Health == 90
                && Bag(view.World).Slots[2] is null && view.World.ItemFlows![^1].RuleReference == "food:stew"
                && view.OnlinePlayers.Single().Buffs.IsEmpty, "persistent meal, transient buff");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
