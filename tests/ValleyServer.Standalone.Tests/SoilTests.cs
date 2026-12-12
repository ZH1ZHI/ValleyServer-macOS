using System.Collections.Immutable;
using ValleyServer.Standalone;

static class SoilTests
{
    private static readonly Position Tile = new(1, 2);
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    internal static async Task<Guid> Ready(ServerEngine e, long player = 1, string location = "Farm")
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        await e.ExecuteAsync(new JoinPlayer(id, player));
        await e.ExecuteAsync(new ChangePlayerLocation(id, location, new(2, 2), 2, 0));
        await e.GrantItemsAsync(new(Guid.NewGuid(), $"player:{player}", 2, new("tool", 1), 0, "test"));
        await e.GrantItemsAsync(new(Guid.NewGuid(), $"player:{player}", 3, new("watering-can", 1), 1, "test"));
        Check((await e.ExecuteAsync(new SelectActiveItem(id, 2, 2))).Kind == ResultKind.Applied, "hold hoe");
        return id;
    }

    private static InventoryState Bag(WorldSnapshot world) => world.Entities!.Inventories.Single(i => i.Id == "player:1");
    private static async Task<SoilTile> Current(ServerEngine e) => (await e.InspectAsync()).World.Entities!.Soil.Single();

    public static async Task Tools()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(new TillSoil(a, Tile, 3, 0, 0, 1))).Kind == ResultKind.Applied, "till");
        var tilled = (await e.InspectAsync()).World;
        Check(tilled.Entities!.Soil.Single() == new SoilTile("Farm", Tile, 1, false, 0)
            && before.Entities!.Soil.IsEmpty && tilled.Revision == before.Revision + 1
            && Bag(tilled).Slots[2]!.Instance!.Durability == 99 && tilled.Players[0].Vitals!.Stamina == 268, "one hoe cost");
        Check((await e.ExecuteAsync(new WaterSoil(a, Tile, 4, 1, 0, 1, 0))).Error == ErrorCode.InvalidTool, "wrong tool");
        await e.ExecuteAsync(new SelectActiveItem(a, 3, 4));
        await e.ExecuteAsync(new BeginToolCharge(a, 5, 0));
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(500)));
        var water = new WaterSoil(a, Tile, 5, 1, 2, 1, 0);
        Check((await e.ExecuteAsync(water with { ExpectedSoilVersion = 1 })).Error == ErrorCode.StaleEntity, "stale soil");
        Check((await e.ExecuteAsync(water with { Target = new(3, 2) })).Error == ErrorCode.InvalidSoil, "no soil");
        Check((await e.ExecuteAsync(water)).Kind == ResultKind.Applied, "charge retained");
        var wet = (await e.InspectAsync()).World;
        Check(wet.Entities!.Soil.Single() is { Version: 1, IsWet: true } && Bag(wet).Slots[3]!.Instance is { Charge: 4, Durability: 99 }
            && wet.Players[0].Vitals is { Stamina: 265, Version: 2 }, "one charged cost");
        Check((await e.ExecuteAsync(new WaterSoil(a, Tile, 6, 2, 3, 1, 1))).Error == ErrorCode.AlreadyWatered
            && (await e.InspectAsync()).World.Revision == wet.Revision, "no double spend");
        var facts = await e.EventsAsync();
        var watered = facts.Single(x => x.Payload is SoilWatered);
        Check(facts.Count(x => x.Payload is SoilTilled) == 1 && facts.Count(x => x.Payload is ToolUseResolved) == 2
            && facts.Where(x => x.CausationId == watered.CausationId && x.WorldRevision == wet.Revision)
                .Count(x => x.Payload is ToolChargeChanged or ToolUseResolved or PlayerStaminaChanged or SoilMoistureChanged) == 4,
            "shared transaction");
    }

    public static async Task Guards()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        var b = await Ready(e, 2);
        var till = new TillSoil(a, Tile, 3, 0, 0, 1);
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(till with { Target = new(2, 3) })).Error == ErrorCode.PositionBlocked
            && (await e.ExecuteAsync(till with { Target = new(2, 2) })).Error == ErrorCode.PositionBlocked
            && (await e.ExecuteAsync(till with { Target = new(1.5, 2) })).Error == ErrorCode.InvalidPayload
            && (await e.ExecuteAsync(till with { Target = new(9, 2) })).Error == ErrorCode.OutOfReach
            && (await e.InspectAsync()).World.Revision == before.Revision, "invalid tiles free");
        var results = await Task.WhenAll(e.ExecuteAsync(till), e.ExecuteAsync(till with { SessionId = b }));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.PositionBlocked)
            && (await e.InspectAsync()).World.Revision == before.Revision + 1, "one till winner");
        var bag = Bag((await e.InspectAsync()).World);
        Check((await e.ExecuteAsync(new PlaceChest(a, 4, Tile, bag.Version))).Error == ErrorCode.PositionBlocked, "soil blocks chest");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Town", new(2, 2), 2, 1));
        Check((await e.ExecuteAsync(till with { ExpectedMovementEpoch = 2, ExpectedBackpackVersion = bag.Version,
            ExpectedVitalsVersion = (await e.InspectAsync()).World.Players[0].Vitals!.Version })).Error == ErrorCode.PositionBlocked, "town");
    }

    public static async Task Costs()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        await e.ExecuteAsync(new TillSoil(a, Tile, 3, 0, 0, 1));
        await e.ExecuteAsync(new SelectActiveItem(a, 3, 4));
        await e.ChangeStaminaAsync(new(1, -268, 1, "work"));
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(new WaterSoil(a, Tile, 5, 2, 0, 1, 0))).Error == ErrorCode.InsufficientStamina
            && (await e.InspectAsync()).World.Revision == before.Revision, "no stamina");
        await e.ChangeStaminaAsync(new(1, 270, 2, "rest"));
        for (int i = 0; i < 6; i++)
            Check((await e.ExecuteAsync(new UseTool(a, new(3, 2), 5+i, 3+i, 0, 1))).Kind == ResultKind.Applied, "empty can");
        before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(new WaterSoil(a, Tile, 11, 9, 0, 1, 0))).Error == ErrorCode.InsufficientToolCharge,
            "no water");
        var after = (await e.InspectAsync()).World;
        Check(after.Revision == before.Revision && Bag(after) == Bag(before) && after.Players[0].Vitals == before.Players[0].Vitals
            && !(await Current(e)).IsWet && !(await e.EventsAsync()).Any(x => x.Payload is SoilWatered), "no partial payment");
        await e.ExecuteAsync(new RefillTool(a, new(2, 3), 11, 0, 1));
        Check((await e.ExecuteAsync(new WaterSoil(a, Tile, 12, 9, 0, 1, 0))).Kind == ResultKind.Applied, "refill and retry");
    }

    public static async Task Winter()
    {
        var world = InitialWorld.Create(new(1, 2, 28, 2550));
        var tiles = Enumerable.Range(0, 300).Select(i => new SoilTile("Farm", new(i % 50, 10 + i / 50),
            world.Calendar.DayId, true, 0)).ToImmutableArray();
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(),
            initialWorld: world with { Entities = world.Entities! with { Soil = tiles } });
        var a = await Ready(e);
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Snow, world.Calendar.DayId, 0));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        var view = await e.InspectAsync();
        Check(view.OnlinePlayers.Length == 1 && view.World.Calendar.Season == 3
            && view.World.Entities!.Soil.All(t => !t.IsWet && t.Version == 1), "snow leaves soil dry");
        var batch = (await e.DrainOutboundAsync(a)).Select(x => x.Payload).OfType<EventUpdate>()
            .Select(x => x.Event.Payload).OfType<SoilMoistureChanged>().Single();
        Check(batch.Changes.Length == 300, "single batch");
    }

    public static async Task Weather()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Ready(e);
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        await e.ExecuteAsync(new TillSoil(a, Tile, 3, 0, 0, 1));
        await e.SetLocationWeatherAsync(new(WeatherRegion.Town, WeatherKind.Storm, 1, 0));
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 1, 0));
        Check(!(await Current(e)).IsWet, "forecast and town cannot water farm");
        var version = (await e.InspectAsync()).World.Conditions.Regions[WeatherRegion.Farm].Today.Version;
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Storm, 1, version));
        Check((await Current(e)) is { IsWet: true, Version: 1 }, "storm");
        await e.ExecuteAsync(new TillSoil(a, new(3, 2), 4, 1, 0, 1));
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, version + 1));
        Check((await e.InspectAsync()).World.Entities!.Soil is [{ IsWet: true }, { IsWet: true, Version: 0 }]
            && (await e.EventsAsync()).Count(x => x.Payload is SoilMoistureChanged { Cause: MoistureCause.Rain }) == 1,
            "rain at creation, stays wet until morning");
    }

    public static async Task Overnight()
    {
        var store = new MemoryStore { Fail = true };
        await using var e = await ServerEngine.CreateAsync(store);
        await e.CreateLocationAsync(new("Field", 10, 10, WeatherRegion.Farm));
        var a = await Ready(e, location: "Field");
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 1, 0));
        await e.ExecuteAsync(new TillSoil(a, Tile, 3, 0, 0, 1));
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Cabin", new(2, 2), 2, 1));
        var field = (await e.InspectAsync()).World.Locations.Single(l => l.Id == "Field");
        Check((await e.RetireLocationAsync(new("Field", field.InstanceId!.Value))).Error == ErrorCode.LocationBusy, "soil pins inactive location");
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        Check((await e.BeginDayTransitionAsync(new(1))).Error == ErrorCode.StorageFailed && (await Current(e)).IsWet
            && !(await e.EventsAsync()).Any(x => x.Payload is SoilMoistureChanged), "draft hidden");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId));
        Check((await Current(e)) is { IsWet: false, Version: 1 } && store.Snapshot!.Entities!.Soil.Single() == await Current(e), "dry once");
        var log = (await e.EventsAsync()).Select(x => x.Payload).Where(x => x is DayTransitionSaveCompleted or SoilMoistureChanged or DayStarted).ToArray();
        Check(log is [DayTransitionSaveCompleted, SoilMoistureChanged { DayId: 2, Cause: MoistureCause.Overnight }, DayStarted], "ordered commit");
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 2, 0));
        await e.BeginDayTransitionAsync(new(2));
        Check((await Current(e)) is { IsWet: true, Version: 2 }, "forecast becomes rain");
    }

    public static async Task Persistence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "soil-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var old = InitialWorld.Create();
            var incident = new PassoutState(Guid.NewGuid(), PassoutReason.Exhaustion, old.Calendar, "Cabin", old.Players[1].ResumePosition);
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 23, Entities = old.Entities! with { Soil = default },
                Players = old.Players.SetItem(1, old.Players[1] with { Passout = incident, Vitals = PlayerVitals.Initial with { Stamina = 0 } }) });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var upgraded = (await e.InspectAsync()).World;
                Check(upgraded.Entities!.Soil.IsEmpty && upgraded.Players[1].Passout == incident, "upgrade");
                var a = await Ready(e);
                await e.ExecuteAsync(new TillSoil(a, Tile, 3, 0, 0, 1));
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var world = (await restored.InspectAsync()).World;
            var tile = world.Entities!.Soil.Single();
            var session = Guid.NewGuid();
            await restored.ExecuteAsync(new OpenSession(session));
            await restored.ExecuteAsync(new JoinPlayer(session, 1));
            Check((await restored.DrainOutboundAsync(session)).Any(x => x.Payload is JoinBaseline baseline
                && baseline.World.Entities!.Soil.Single() == tile), "baseline");
            Check((await restored.ExecuteAsync(new PlaceChest(session, 4, Tile, 4))).Error == ErrorCode.PositionBlocked, "rebuilt index");
            foreach (var invalid in new ImmutableArray<SoilTile>[] { default, [tile, tile], [tile with { Position = new(2, 3) }],
                [tile with { Version = -1 }], [tile with { TilledDayId = 2 }], [tile with { LocationId = "Town" }] })
            {
                try
                {
                    InitialWorld.Validate(world with { Entities = world.Entities with { Soil = invalid } });
                    throw new Exception("bad soil accepted");
                }
                catch (InvalidDataException) { }
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
