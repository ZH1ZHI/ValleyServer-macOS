using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Standalone;

static class WeatherTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    private const WeatherRegion Farm = WeatherRegion.Farm;
    private const WeatherRegion Town = WeatherRegion.Town;
    private static WeatherKind Other(WeatherKind value) => value == WeatherKind.Sunny ? WeatherKind.Wind : WeatherKind.Sunny;
    private static bool IsCondition(ServerEvent e) => e is LocationWeatherChanged or WeatherForecastChanged or DailyLuckChanged;

    public static async Task Overrides()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var before = (await e.InspectAsync()).World;
        var original = before.Conditions.Regions[Farm];
        await e.DrainOutboundAsync(a);
        var request = new SetLocationWeather(Farm, Other(original.Today.Kind), 1, 0);
        var race = await Task.WhenAll(e.SetLocationWeatherAsync(request), e.SetLocationWeatherAsync(request));
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Count(r => r.Error == ErrorCode.StaleEntity) == 1, "one weather writer");
        Check((await e.SetLocationWeatherAsync(request with { ExpectedVersion = 1 })).Kind == ResultKind.NoChange, "unchanged today");
        var forecast = new SetWeatherForecast(Farm, Other(original.Forecast.Kind), 1, 0);
        Check((await e.SetWeatherForecastAsync(forecast)).Kind == ResultKind.Applied, "independent forecast");
        Check((await e.SetWeatherForecastAsync(forecast)).Error == ErrorCode.StaleEntity, "forecast replay");
        decimal luck = before.Conditions.Luck.Value == 0.1m ? -0.1m : 0.1m;
        Check((await e.SetDailyLuckAsync(new(luck, 1, 0))).Kind == ResultKind.Applied, "luck boundary");
        Check((await e.SetDailyLuckAsync(new(luck, 1, 1))).Kind == ResultKind.NoChange, "same luck");
        foreach (decimal invalid in new[] { -0.101m, 0.101m, 0.0001m })
            Check((await e.SetDailyLuckAsync(new(invalid, 1, 1))).Error == ErrorCode.InvalidPayload, "luck limits");
        Check((await e.SetDailyLuckAsync(new(0, 1, 0))).Error == ErrorCode.StaleEntity, "stale luck");
        Check((await e.SetWeatherForecastAsync(new((WeatherRegion)99, WeatherKind.Sunny, 1, 0))).Error == ErrorCode.InvalidPayload, "region");
        Check((await e.SetLocationWeatherAsync(new(Town, (WeatherKind)99, 1, 0))).Error == ErrorCode.InvalidPayload, "weather enum");
        Check((await e.SetLocationWeatherAsync(new(Town, WeatherKind.Snow, 1, 0))).Error == ErrorCode.InvalidPayload, "spring snow");
        var w = (await e.InspectAsync()).World;
        Check(w.Revision == before.Revision + 3 && w.Conditions.Regions[Town] == before.Conditions.Regions[Town]
            && w.Conditions.Regions[Farm].Today.Kind == request.Kind && w.Conditions.Regions[Farm].Forecast.Kind == forecast.Kind,
            "no unrelated edits");
        Check((await e.DrainOutboundAsync(a)).Select(x => ((EventUpdate)x.Payload).Event.Payload).ToArray() is
            [LocationWeatherChanged { After.Version: 1 }, WeatherForecastChanged { After.DayId: 2, After.Version: 1 },
             DailyLuckChanged { After.Version: 1 }], "only changes published");
        InitialWorld.Validate(w);
    }

    public static Task Generation()
    {
        var worldId = Guid.Parse("12345678-1111-2222-3333-444444444444");
        var previous = DailyConditions.Create(worldId, 1);
        bool differentRegions = false;
        var kinds = new HashSet<WeatherKind>();
        for (long day = 2; day <= 225; day++)
        {
            var conditions = DailyConditions.Create(worldId, day, previous);
            var independent = DailyConditions.Create(worldId, day);
            Check(conditions.Regions.SequenceEqual(independent.Regions) && conditions.Luck == independent.Luck,
                "same day from direct draw and rollover");
            Check(conditions.Luck.DayId == day && conditions.Luck.Value is >= -0.1m and <= 0.1m
                && decimal.Round(conditions.Luck.Value, 3) == conditions.Luck.Value, "luck range");
            foreach (var weather in conditions.Regions.Values)
            {
                var winter = (day - 1) / 28 % 4 == 3;
                Check(winter ? weather.Today.Kind is not (WeatherKind.Rain or WeatherKind.Storm)
                    : weather.Today.Kind != WeatherKind.Snow, "season rule");
                kinds.Add(weather.Today.Kind);
            }
            differentRegions |= conditions.Regions[Farm].Today.Kind != conditions.Regions[Town].Today.Kind;
            previous = conditions;
        }
        Check(differentRegions && kinds.Count == 5, "distinct regional streams and full sample set");
        return Task.CompletedTask;
    }

    public static async Task Morning()
    {
        var seed = InitialWorld.Create(new(1, 2, 28, 2200));
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
        var a = await Join(e);
        var b = await Join(e, 2);
        Check((await e.SetWeatherForecastAsync(new(Farm, WeatherKind.Rain, 84, 0))).Error == ErrorCode.InvalidPayload, "forecast uses winter");
        await e.SetWeatherForecastAsync(new(Farm, WeatherKind.Snow, 84, 0));
        await e.SetWeatherForecastAsync(new(Town, WeatherKind.Wind, 84, 0));
        await e.SetDailyLuckAsync(new(-0.073m, 84, 0));
        var old = (await e.InspectAsync()).World.Conditions;
        await e.DrainOutboundAsync(a);
        await e.DrainOutboundAsync(b);
        await e.ExecuteAsync(new EnterBed(a, 84, 0));
        await e.ExecuteAsync(new EnterBed(b, 84, 0));
        var check = (await e.InspectAsync()).ReadyCheck!;
        await e.ExecuteAsync(new SetReady(a, check.Id, true, 1));
        Check((await e.ExecuteAsync(new SetReady(b, check.Id, true, 1))).Kind == ResultKind.Applied, "sleep");
        var w = (await e.InspectAsync()).World;
        Check(w.LastSettlement!.ClosingConditions == old && w.LastSettlement.ClosingConditions!.Luck.Value == -0.073m, "closing state");
        var next = w.Conditions;
        Check(next.Regions[Farm].Today == new WeatherReading(85, WeatherKind.Snow, 0)
            && next.Regions[Town].Today == new WeatherReading(85, WeatherKind.Wind, 0)
            && next.Regions[Farm].Forecast.DayId == 86 && next.Luck.DayId == 85, "promote forecasts");
        var generated = DailyConditions.Create(w.WorldId, 85);
        Check(next.Luck == generated.Luck && next.Regions[Farm].Forecast == generated.Regions[Farm].Forecast,
            "overrides do not perturb future draws");
        Check((await e.SetWeatherForecastAsync(new(Farm, WeatherKind.Wind, 84, 0))).Error == ErrorCode.StaleEntity, "yesterday");
        var events = (await e.DrainOutboundAsync(a)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        var observer = (await e.DrainOutboundAsync(b)).Select(m => ((EventUpdate)m.Payload).Event).ToArray();
        var updates = events.Where(x => IsCondition(x.Payload)).ToArray();
        Check(updates.Select(x => x.Payload).ToArray() is [LocationWeatherChanged { Region: Farm }, WeatherForecastChanged { Region: Farm },
            LocationWeatherChanged { Region: Town }, WeatherForecastChanged { Region: Town }, DailyLuckChanged]
            && updates.All(x => x.WorldRevision == w.Revision && x.CorrelationId == w.LastSettlement.TransitionId && observer.Contains(x)),
            "single replicated batch");
        Check(events.Single(x => x.Payload is DayTransitionSaveCompleted).Sequence < updates.First().Sequence
            && updates.Last().Sequence < events.Single(x => x.Payload is DayStarted).Sequence, "publish after commit");
    }

    public static async Task Retry()
    {
        var store = new FailingDayStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: InitialWorld.Create(new(1, 3, 28, 2550)));
        await Join(e);
        await e.SetWeatherForecastAsync(new(Farm, WeatherKind.Rain, 112, 0));
        var old = (await e.InspectAsync()).World.Conditions;
        long cursor = (await e.EventsAsync()).Last().Sequence;
        Check((await e.AdvanceClockAsync(TimeSpan.FromSeconds(7))).Error == ErrorCode.StorageFailed, "disk error");
        var pending = await e.InspectAsync();
        Check(pending.World.Conditions == old && !(await e.EventsAsync(cursor)).Any(x => IsCondition(x.Payload)), "hidden draft");
        Check((await e.SetDailyLuckAsync(new(0, 112, 0))).Error == ErrorCode.InvalidPhase
            && (await e.SetLocationWeatherAsync(new(Town, WeatherKind.Sunny, 112, 0))).Error == ErrorCode.InvalidPhase, "frozen");
        Check((await e.RetryDayTransitionAsync(new(pending.Transition!.TransitionId))).Kind == ResultKind.Applied, "retry");
        var w = (await e.InspectAsync()).World;
        Check(w.Calendar.Year == 2 && w.Conditions == store.Failed!.Conditions && w.Conditions.Regions[Farm].Today.Kind == WeatherKind.Rain
            && (await e.EventsAsync(cursor)).Count(x => IsCondition(x.Payload)) == 5, "same draft and one publication");
    }

    private sealed class FailingDayStore : ISnapshotStore
    {
        public WorldSnapshot? Failed;
        public Task<WorldSnapshot?> LoadAsync() => Task.FromResult<WorldSnapshot?>(null);
        public Task WriteAsync(Guid saveId, WorldSnapshot snapshot)
        {
            if (Failed is null) { Failed = snapshot; throw new IOException("test failure"); }
            return Task.CompletedTask;
        }
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "weather-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            DailyConditions expected;
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                await Join(e);
                await e.CreateLocationAsync(new("Garden", 8, 8, Farm));
                await e.BeginDayTransitionAsync(new(1));
                await e.SetLocationWeatherAsync(new(Town, WeatherKind.Wind, 2, 0));
                await e.SetWeatherForecastAsync(new(Farm, WeatherKind.Rain, 2, 0));
                await e.SetDailyLuckAsync(new(0.083m, 2, 0));
                expected = (await e.InspectAsync()).World.Conditions;
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var a = await Join(restored);
            var w = (await restored.DrainOutboundAsync(a)).Select(m => m.Payload).OfType<JoinBaseline>().Single().World;
            Check(w.Conditions.Regions.SequenceEqual(expected.Regions) && w.Conditions.Luck == expected.Luck
                && w.LastSettlement?.ClosingConditions?.Luck.DayId == 1, "persist and baseline");
            Check(w.Conditions.ForLocation(w.Locations.Single(l => l.Id == "Garden")) == expected.Regions[Farm]
                && w.Conditions.ForLocation(w.Locations.Single(l => l.Id == "Cabin")) is null, "regional mapping");
            Check(!(await restored.EventsAsync()).Any(x => IsCondition(x.Payload)), "no replay");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static Task Migration()
    {
        var json = JsonSerializer.SerializeToNode(InitialWorld.Create())!;
        json["SchemaVersion"] = 21;
        json.AsObject().Remove("Conditions");
        foreach (var location in json["Locations"]!.AsArray()) location!.AsObject().Remove("Region");
        var old = json.Deserialize<WorldSnapshot>()!;
        var w = InventoryModel.Upgrade(old);
        var c = w.Conditions;
        Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == old.Revision + 1 && InventoryModel.Upgrade(w) == w
            && c.Regions.SequenceEqual(InventoryModel.Upgrade(old).Conditions.Regions)
            && w.Locations.Single(l => l.Id == "Town").Region == Town, "stable migration");
        var farm = c.Regions[Farm];
        foreach (var invalid in new[] { c with { Luck = new(1, 0.2m, 0) }, c with { Luck = new(2, 0, 0) },
            c with { Regions = c.Regions.Remove(Town) },
            c with { Regions = c.Regions.SetItem(Farm, farm with { Forecast = new(1, WeatherKind.Rain, 0) }) },
            c with { Regions = c.Regions.SetItem(Farm, farm with { Today = new(1, WeatherKind.Snow, 0) }) } })
        {
            try { InitialWorld.Validate(w with { Conditions = invalid }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid conditions accepted");
        }
        return Task.CompletedTask;
    }
}
