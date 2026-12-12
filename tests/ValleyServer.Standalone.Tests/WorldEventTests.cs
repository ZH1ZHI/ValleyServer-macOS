using ValleyServer.Standalone;
using static FarmFixture;

static class WorldEventTests
{
    public static Task Weather() => WithDisk(async store =>
    {
        Guid mist;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await CropTests.Setup(e, weather: WeatherKind.Sunny);
            await Apply(e, new PlantCrop(a, CropTests.Tile, 5, 5, 1, 0));
            var revision = (await Snapshot(e)).Revision;
            await Host(e.StartSpecialWeatherAsync(new(1, revision, 13)), ErrorCode.InvalidPayload);
            await Host(e.StartSpecialWeatherAsync(new(1, revision, 2)));
            var w = await Snapshot(e);
            mist = w.Events.Mist!.Id;
            Require(w.Entities!.Soil.Single().IsWet, "mist irrigates");
            Invalid(w with { Events = new(w.Events.Mist with { DayId = 2 }) });
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        await JoinFarm(r);
        await Host(r.EndSpecialWeatherAsync(new(Guid.NewGuid())), ErrorCode.StaleEntity);
        await r.AdvanceClockAsync(TimeSpan.FromSeconds(14));
        await Host(r.EndSpecialWeatherAsync(new(mist)), ErrorCode.StaleEntity);
        var before = await Snapshot(r);
        var tile = before.Entities!.Soil.Single();
        Require(before.Events.Mist == null && tile.IsWet, "expired mist leaves wet soil");
        var request = new ResolveLightning(1, tile.Position, tile.Crop!.ConsumptionId, tile.Version);
        await Host(r.ResolveLightningAsync(request), ErrorCode.InvalidPhase);
        await Host(r.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Storm, 1,
            before.Conditions.Regions[WeatherRegion.Farm].Today.Version)));
        await Host(r.ResolveLightningAsync(request with { PlantingId = Guid.NewGuid() }), ErrorCode.StaleEntity);
        await Host(r.ResolveLightningAsync(request));
        await Host(r.ResolveLightningAsync(request), ErrorCode.InvalidPhase);
        var w2 = await Snapshot(r);
        Require(w2.Entities!.Soil.Single().Crop == null && w2.Events.Strike!.PlantingId == request.PlantingId
            && (await r.EventsAsync()).Count(x => x.Payload is LightningStrikeResolved) == 1, "one verified impact");
        InitialWorld.Validate(w2);
        await Morning(r);
        Require((await Snapshot(r)).Events == new WorldEvents(), "day-scoped storm reset");
    });

    public static async Task Night()
    {
        var m = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(m);
        var a = await JoinFarm(e);
        await UnlockIsland(e, a);
        var before = await Snapshot(e);
        m.Fail = true;
        await e.BeginDayTransitionAsync(new(1));
        var id = (await e.InspectAsync()).Transition!.TransitionId;
        Require((await Snapshot(e)).Events.LastNight == null && !(await e.EventsAsync()).Any(x => x.Payload is OvernightRandomEventResolved),
            "no publication before commit");
        m.Fail = false;
        await Host(e.RetryDayTransitionAsync(new(id)));
        var after = await Snapshot(e);
        var result = after.Events.LastNight!;
        Require(result.TransitionId == id && result.DayId == 2 && (await e.EventsAsync()).Count(x => x.Payload is OvernightRandomEventResolved) == 1,
            "committed outcome");
        Invalid(after with { Events = new(LastNight: result with { TransitionId = Guid.NewGuid() }) });
        await using var replay = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: before);
        await JoinFarm(replay);
        await Morning(replay);
        var again = await Snapshot(replay);
        Require(again.Events.LastNight!.Outcome == result.Outcome && again.Conditions.Luck == after.Conditions.Luck
            && again.Events.LastNight.TransitionId != id, "draw independent of retry and transaction ID");
    }
}
