using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private DailyConditions _conditions;

    public Task<CommandResult> SetWeatherForecastAsync(SetWeatherForecast request) => InvokeAsync(() =>
        SetWeather(request.Region, request.Kind, request.ExpectedDayId, request.ExpectedVersion, forecast: true));

    public Task<CommandResult> SetLocationWeatherAsync(SetLocationWeather request) => InvokeAsync(() =>
        SetWeather(request.Region, request.Kind, request.ExpectedDayId, request.ExpectedVersion, forecast: false));

    private ErrorCode CheckConditions(long expectedDayId)
    {
        if (_phase == WorldPhase.Stopping) return ErrorCode.ServerStopping;
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return ErrorCode.InvalidPhase;
        return expectedDayId == _calendar.DayId ? ErrorCode.None : ErrorCode.StaleEntity;
    }

    private CommandResult SetWeather(WeatherRegion region, WeatherKind kind, long dayId, long version, bool forecast)
    {
        var error = CheckConditions(dayId);
        if (error != ErrorCode.None) return Reject(error);
        if (!_conditions.Regions.TryGetValue(region, out var weather)) return Reject(ErrorCode.InvalidPayload);
        var before = forecast ? weather.Forecast : weather.Today;
        if (version != before.Version) return Reject(ErrorCode.StaleEntity);
        if (!DailyConditions.ValidWeather(before.DayId, kind)) return Reject(ErrorCode.InvalidPayload);
        if (before.Kind == kind) return NoChange();
        var after = before with { Kind = kind, Version = version + 1 };
        var updated = forecast ? weather with { Forecast = after } : weather with { Today = after };
        _conditions = _conditions with { Regions = _conditions.Regions.SetItem(region, updated) };
        _revision++;
        Broadcast(Emit(forecast ? new WeatherForecastChanged(region, before, after)
            : new LocationWeatherChanged(region, before, after)));
        if (!forecast && region == WeatherRegion.Farm && SoilTile.Raining(kind))
            ApplySoilUpdates(CaptureSoil().Select(t => t.LocationId == "Greenhouse" ? t : t.WithMoisture(true)).ToImmutableArray(), MoistureCause.Rain);
        return Applied();
    }

    public Task<CommandResult> SetDailyLuckAsync(SetDailyLuck request) => InvokeAsync(() =>
    {
        var error = CheckConditions(request.ExpectedDayId);
        if (error != ErrorCode.None) return Reject(error);
        var before = _conditions.Luck;
        if (before.Version != request.ExpectedVersion) return Reject(ErrorCode.StaleEntity);
        if (!DailyConditions.ValidLuck(request.Value)) return Reject(ErrorCode.InvalidPayload);
        if (request.Value == before.Value) return NoChange();
        var after = before with { Value = request.Value, Version = before.Version + 1 };
        _conditions = _conditions with { Luck = after };
        _revision++;
        Broadcast(Emit(new DailyLuckChanged(before, after)));
        return Applied();
    });

    private void PublishMorningConditions(DailyConditions next)
    {
        var previous = _conditions;
        _conditions = next;
        // Even a repeated value belongs to a new day and starts a fresh version sequence.
        foreach (var (region, weather) in next.Regions)
        {
            var old = previous.Regions[region];
            Broadcast(Emit(new LocationWeatherChanged(region, old.Today, weather.Today)));
            Broadcast(Emit(new WeatherForecastChanged(region, old.Forecast, weather.Forecast)));
        }
        Broadcast(Emit(new DailyLuckChanged(previous.Luck, next.Luck)));
    }
}
