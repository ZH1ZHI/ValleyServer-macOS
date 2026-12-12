using System.Collections.Immutable;
using System.Text.Json;
using ValleyServer.Standalone;

static class ToolChargeTests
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
        Check((await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("watering-can", 1), 0, "test"))).Kind == ResultKind.Applied, "grant");
        Check((await e.ExecuteAsync(new SelectActiveItem(a, 2, 1))).Kind == ResultKind.Applied, "hold");
        return a;
    }

    private static Task<CommandResult> Tick(ServerEngine e, int ms) =>
        e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(ms)));
    private static async Task<OnlinePlayer> Current(ServerEngine e) =>
        (await e.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 1);

    private static readonly Position Source = new(2, 3);
    private static readonly Position Target = new(1, 2);

    public static async Task Refill()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        var b = await Join(e, 2);
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 0));
        var initial = (await e.InspectAsync()).World;
        var id = Bag(initial).Slots[2]!.Instance!.Id;
        var fill = new RefillTool(a, Source, 2, 0, 1);
        await e.DrainOutboundAsync(b);
        Check((await e.ExecuteAsync(fill)).Kind == ResultKind.NoChange, "full");
        var use = new UseTool(a, Target, 2, 0, 0, 1);
        var race = await Task.WhenAll(e.ExecuteAsync(use), e.ExecuteAsync(use));
        Check(race.Count(x => x.Kind == ResultKind.Applied) == 1 && race.Count(x => x.Error == ErrorCode.StaleInventory) == 1, "one use");
        var spent = (await e.InspectAsync()).World;
        Check(spent.Revision == initial.Revision + 1 && Bag(spent).Slots[2]!.Instance is { Charge: 5, Durability: 99 }
            && spent.Players[0].Vitals!.Stamina == 268, "combined costs");
        var events = (await e.DrainOutboundAsync(b)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        Check(events.All(x => x.WorldRevision == spent.Revision) && events.Select(x => x.CausationId).Distinct().Count() == 1
            && events.Select(x => x.Payload).ToArray() is [ToolChargeChanged
                { Before: 6, After: 5, Reason: ToolChargeReason.Used } used, PlayerStaminaChanged, ToolUseResolved, StatChanged { Stat: PlayerStat.ToolsUsed, After.Value: 1 }]
            && used.InstanceId == id && used.Target == Target, "observer use");
        var cues = (await e.EventsAsync()).Where(x => x.CausationId == events[0].CausationId)
            .Select(x => x.Payload).OfType<PresentationEvent>().ToArray();
        Check(cues is [PlayerActionPresentationTriggered { ActionId: "water" } action,
            SharedSoundTriggered { SoundId: "water.pour" }, SharedVisualEffectTriggered { EffectId: "water.splash" }]
            && action.ToolInstanceId == id && action.Target == Target && cues.All(c => c.Origin.LocationId == "Farm"),
            "one water presentation for the winning use only");
        Check((await e.EventsAsync()).Count(x => x.Payload is PresentationEvent) == 3, "no cues for replay or full refill");
        fill = fill with { ExpectedBackpackVersion = 3 };
        race = await Task.WhenAll(e.ExecuteAsync(fill), e.ExecuteAsync(fill));
        Check(race.Count(x => x.Kind == ResultKind.Applied) == 1 && race.Count(x => x.Error == ErrorCode.StaleInventory) == 1, "one refill");
        var full = (await e.InspectAsync()).World;
        Check(Bag(full).Slots[2]!.Instance is { Charge: 6, Durability: 99 } && Bag(full).Version == 4
            && full.Players[0].Vitals == spent.Players[0].Vitals && full.Revision == spent.Revision + 1, "only water restored");
        var facts = (await e.DrainOutboundAsync(b)).Select(x => ((EventUpdate)x.Payload).Event.Payload).ToArray();
        Check(facts is [ToolChargeChanged { Before: 5, After: 6, Capacity: 6,
            Reason: ToolChargeReason.Refilled, LocationId: "Farm", BackpackVersion.InventoryId: "" } filled]
            && filled.Target == Source && filled.InstanceId == id, "observer refill");
    }

    public static async Task Depletion()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.ChangeItemAttributesAsync(new("player:1", 2, 2, ItemQuality.Normal, 2));
        await e.ExecuteAsync(new BeginToolCharge(a, 3, 0));
        await Tick(e, 1500);
        Check((await e.ExecuteAsync(new UseTool(a, Target, 3, 0, 4, 0))).Kind == ResultKind.Applied, "charged use");
        await e.ExecuteAsync(new BeginToolCharge(a, 4, 5));
        await Tick(e, 1500);
        var before = (await e.InspectAsync()).World;
        Check(Bag(before).Slots[2]!.Instance is { Charge: 2, Durability: 99 } && before.Players[0].Vitals!.Stamina == 265, "level three costs");
        await e.DrainOutboundAsync(a);
        Check((await e.ExecuteAsync(new UseTool(a, Target, 4, 1, 9, 0))).Error == ErrorCode.InsufficientToolCharge, "short");
        Check(JsonSerializer.Serialize(before) == JsonSerializer.Serialize((await e.InspectAsync()).World)
            && (await Current(e)).Power?.Level == 3 && (await e.DrainOutboundAsync(a)).IsEmpty, "no partial changes");
        await e.ExecuteAsync(new CancelToolCharge(a, 9));
        await e.ExecuteAsync(new BeginToolCharge(a, 4, 10));
        await Tick(e, 500);
        Check((await e.ExecuteAsync(new UseTool(a, Target, 4, 1, 12, 0))).Kind == ResultKind.Applied, "last water");
        Check((await e.ExecuteAsync(new UseTool(a, Target, 5, 2, 13, 0))).Error == ErrorCode.InsufficientToolCharge
            && (await e.ExecuteAsync(new BeginToolCharge(a, 5, 13))).Error == ErrorCode.InsufficientToolCharge, "empty");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 0));
        Check((await e.ExecuteAsync(new RefillTool(a, Source, 5, 13, 1))).Kind == ResultKind.Applied, "empty refill");
        Check((await e.ExecuteAsync(new UseTool(a, Target, 6, 2, 13, 1))).Kind == ResultKind.Applied, "usable again");
    }

    public static async Task Guards()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.ExecuteAsync(new UseTool(a, Target, 2, 0, 0, 0));
        var refill = new RefillTool(a, Source, 3, 0, 0);
        Check((await e.ExecuteAsync(refill)).Error == ErrorCode.InvalidWaterSource, "same coordinates in cabin");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 0));
        Check((await e.ExecuteAsync(refill)).Error == ErrorCode.StaleUpdate, "old location");
        refill = refill with { ExpectedMovementEpoch = 1 };
        foreach (var (command, error) in new[] {
            (refill with { SessionId = Guid.Empty }, ErrorCode.InvalidSession),
            (refill with { ExpectedPowerVersion = 1 }, ErrorCode.StaleEntity),
            (refill with { Source = Target }, ErrorCode.InvalidWaterSource),
            (refill with { Source = new(2.5, 3) }, ErrorCode.InvalidPayload),
            (refill with { Source = new(20, 20) }, ErrorCode.OutOfReach) })
            Check((await e.ExecuteAsync(command)).Error == error, error.ToString());
        await e.ExecuteAsync(new BeginToolCharge(a, 3, 0));
        Check((await e.ExecuteAsync(refill with { ExpectedPowerVersion = 1 })).Error == ErrorCode.InvalidPhase, "charging");
        await e.ExecuteAsync(new CancelToolCharge(a, 1));
        await e.ExecuteAsync(new ApplyPlayerMovement(a, new(8, 8), 2, 1, 1));
        Check((await e.ExecuteAsync(refill with { ExpectedPowerVersion = 2 })).Error == ErrorCode.OutOfReach, "distant source");
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 3, new("tool", 1), 3, "test"));
        await e.ExecuteAsync(new SelectActiveItem(a, 3, 4));
        Check((await e.ExecuteAsync(new RefillTool(a, Source, 5, 2, 1))).Error == ErrorCode.InvalidTool, "ordinary tool");
        Check(Bag((await e.InspectAsync()).World).Slots[2]!.Instance!.Charge == 5, "no refill");
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "water-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            ItemStack expected;
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await Ready(e);
                await e.ExecuteAsync(new UseTool(a, Target, 2, 0, 0, 0));
                expected = Bag((await e.InspectAsync()).World).Slots[2]!;
                await e.ExecuteAsync(new DropItems(a, 2, 1, 3));
                var drop = (await e.InspectAsync()).World.Entities!.Drops.Single();
                Check(drop.Item == expected && expected.Instance!.Charge == 5, "drop");
                await e.ExecuteAsync(new PickUpDrop(a, drop.Id, 8, 1, 0, 4));
                await e.ExecuteAsync(new OpenChest(a, "starter"));
                var lease = (await e.InspectAsync()).ChestAccess.Single();
                await e.ExecuteAsync(new TransferItems(a, "player:1", 8, "chest:starter", 2, 1, 5, 0, lease.LeaseId));
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var w = (await restored.InspectAsync()).World;
            Check(w.Entities!.Inventories.Single(i => i.Id == "chest:starter").Slots[2] == expected
                && w.Locations.Single(l => l.Id == "Farm").WaterSource == Source, "persist exact instance and source");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static Task Migration()
    {
        var seed = InitialWorld.Create();
        var entities = seed.Entities!;
        var old = seed with { SchemaVersion = 14, Entities = entities with
            { ItemDefinitions = entities.ItemDefinitions.RemoveAll(d => d.WaterCapacity.HasValue) },
            Locations = seed.Locations.Select(l => l with { WaterSource = null }).ToImmutableArray() };
        var upgraded = InventoryModel.Upgrade(old);
        Check(upgraded.SchemaVersion == InitialWorld.CurrentSchema && upgraded.Revision == old.Revision + 1
            && upgraded.Locations.Single(l => l.Id == "Farm").WaterSource == Source
            && upgraded.Entities!.ItemDefinitions.Single(d => d.Id == "watering-can").WaterCapacity == 6
            && InventoryModel.Upgrade(upgraded) == upgraded, "upgrade once");
        var custom = old with { Entities = old.Entities with
            { ItemDefinitions = old.Entities.ItemDefinitions.Add(new("watering-can", "Existing", 10)) } };
        Check(InventoryModel.Upgrade(custom).Entities!.ItemDefinitions.Single(d => d.Id == "watering-can").WaterCapacity is null, "collision");
        var bag = Bag(seed);
        void Invalid(WorldSnapshot world)
        {
            try { InitialWorld.Validate(world); }
            catch (InvalidDataException) { return; }
            throw new Exception("invalid reservoir accepted");
        }
        foreach (var (id, charge) in new (string, int?)[] { ("tool", 1), ("watering-can", -1), ("watering-can", 7), ("watering-can", null) })
        {
            var item = new ItemStack(id, 1, Instance: new(Guid.NewGuid(), Charge: charge));
            Invalid(seed with { Entities = entities with { Inventories = entities.Inventories.Replace(bag,
                bag with { Slots = bag.Slots.SetItem(2, item) }) } });
        }
        Invalid(seed with { Locations = seed.Locations.SetItem(0, seed.Locations[0] with { WaterSource = new(-1, 0) }) });
        Invalid(seed with { Entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(new("bad", "Bad", 1, WaterCapacity: 0)) } });
        return Task.CompletedTask;
    }
}
