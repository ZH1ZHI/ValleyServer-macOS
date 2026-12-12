using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum NightOutcome { Dew, LuckyStar }
public sealed record NightResult(Guid TransitionId, long DayId, NightOutcome Outcome);
public sealed record FarmMist(Guid Id, long DayId, long StartStep, long EndStep);
public sealed record StormStrike(long DayId, Position Position, Guid PlantingId);
public sealed record WorldEvents(FarmMist? Mist = null, StormStrike? Strike = null, NightResult? LastNight = null)
{
    private static NightOutcome Outcome(Guid world, long day) =>
        (DailyConditions.Draw(world, day, "harbor-night") & 1) == 0 ? NightOutcome.Dew : NightOutcome.LuckyStar;

    internal static WorldSnapshot Morning(WorldSnapshot w, Guid transition)
    {
        // One independent draw per new day after the harbor opens. Retries use the same draft.
        if (!w.Community.Island.HasValue) return w with { Events = new() };
        long day = w.Calendar.DayId;
        var night = new NightResult(transition, day, Outcome(w.WorldId, day));
        var conditions = w.Conditions;
        if (night.Outcome == NightOutcome.LuckyStar)
            conditions = conditions with { Luck = conditions.Luck with { Value = Math.Min(0.1m, conditions.Luck.Value + 0.02m) } };
        return w with { Events = new(LastNight: night), Conditions = conditions };
    }

    internal static void Validate(WorldSnapshot w)
    {
        var events = w.Events;
        var clock = w.Calendar;
        if (events == null || w.SchemaVersion < 55 && events != new WorldEvents()) throw new InvalidDataException("Invalid world events.");
        if (events.Mist is { } mist && (mist.Id == Guid.Empty || mist.DayId != clock.DayId || mist.StartStep > clock.Step
            || mist.StartStep < (clock.DayId - 1) * 120 || mist.EndStep <= clock.Step || mist.EndStep > clock.DayId * 120
            || mist.EndStep - mist.StartStep > 12 || w.Entities!.Soil.Any(t => !t.IsWet)))
            throw new InvalidDataException("Invalid farm mist.");
        if (events.Strike is { } strike && (strike.DayId != clock.DayId || strike.PlantingId == Guid.Empty
            || !w.Locations.Any(l => l.Id == "Farm" && SoilTile.CanTill(l, strike.Position))
            || w.Entities!.Soil.Any(t => t.Crop?.ConsumptionId == strike.PlantingId)
            || !w.ItemFlows!.Any(f => f.OperationId == strike.PlantingId && f.Kind == ItemFlowKind.Consume
                && f.RuleReference == CropState.Destination(new("Farm", strike.Position, 1, false, 0)))))
            throw new InvalidDataException("Invalid storm damage.");
        if (events.LastNight is { } n && (w.Community.Island == null || n.DayId != clock.DayId
            || n.TransitionId != w.LastSettlement?.TransitionId || n.Outcome != Outcome(w.WorldId, n.DayId)))
            throw new InvalidDataException("Invalid overnight result.");
    }
}

public sealed record StartSpecialWeather(long ExpectedDayId, long ExpectedRevision, int Steps);
public sealed record EndSpecialWeather(Guid MistId);
public sealed record ResolveLightning(long ExpectedDayId, Position Target, Guid PlantingId, long ExpectedSoilVersion);
public sealed record SpecialWeatherStarted(FarmMist Mist) : ServerEvent;
public sealed record SpecialWeatherEnded(FarmMist Mist, string Reason) : ServerEvent;
public sealed record LightningStrikeResolved(StormStrike Strike, SoilTile Before, SoilTile After) : ServerEvent;
public sealed record OvernightRandomEventResolved(NightResult Result) : ServerEvent;
