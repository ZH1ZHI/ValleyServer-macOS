using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private WorldEvents _worldEvents;

    public Task<CommandResult> StartSpecialWeatherAsync(StartSpecialWeather c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(c.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        if (c.ExpectedDayId != _calendar.DayId) return Reject(ErrorCode.StaleEntity);
        if (_worldEvents.Mist != null) return Reject(ErrorCode.ResourceBusy);
        if (c.Steps is < 1 or > 12) return Reject(ErrorCode.InvalidPayload);
        long end = Math.Min(_calendar.DayId * 120, _calendar.Step + c.Steps);
        var mist = new FarmMist(Guid.NewGuid(), _calendar.DayId, _calendar.Step, end);
        var wet = CaptureSoil().Select(t => t.LocationId == "Greenhouse" ? t : t.WithMoisture(true)).ToImmutableArray();
        _worldEvents = _worldEvents with { Mist = mist };
        _revision++;
        Broadcast(Emit(new SpecialWeatherStarted(mist)));
        ApplySoilUpdates(wet, MoistureCause.Mist);
        return Applied();
    });

    private void ClearMist(string reason)
    {
        if (_worldEvents.Mist is not { } mist) return;
        _worldEvents = _worldEvents with { Mist = null };
        Broadcast(Emit(new SpecialWeatherEnded(mist, reason)));
    }

    public Task<CommandResult> EndSpecialWeatherAsync(EndSpecialWeather c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (_worldEvents.Mist?.Id != c.MistId) return Reject(ErrorCode.StaleEntity);
        _revision++;
        ClearMist("host");
        return Applied();
    });

    public Task<CommandResult> ResolveLightningAsync(ResolveLightning c) => InvokeAsync(() =>
    {
        var error = CheckConditions(c.ExpectedDayId);
        if (error != ErrorCode.None) return Reject(error);
        if (_worldEvents.Strike != null || _conditions.Regions[WeatherRegion.Farm].Today.Kind != WeatherKind.Storm)
            return Reject(ErrorCode.InvalidPhase);
        var key = ("Farm", c.Target);
        if (!_soil.TryGetValue(key, out var tile)) return Reject(ErrorCode.InvalidSoil);
        if (tile.Version != c.ExpectedSoilVersion || tile.Crop?.ConsumptionId != c.PlantingId) return Reject(ErrorCode.StaleEntity);
        if (tile.Giant != null || tile.Crop.IsWithered) return Reject(ErrorCode.InvalidCrop);
        var hit = new StormStrike(_calendar.DayId, tile.Position, c.PlantingId);
        var next = tile with { Version = tile.Version + 1, Crop = null };
        _revision++;
        _soil[key] = next;
        _worldEvents = _worldEvents with { Strike = hit };
        Broadcast(Emit(new LightningStrikeResolved(hit, tile, next)));
        return Applied();
    });
}
