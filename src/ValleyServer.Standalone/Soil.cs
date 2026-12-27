using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public sealed record SoilTile(string LocationId, Position Position, long TilledDayId,
    [property: JsonRequired] bool IsWet, [property: JsonRequired] long Version)
{
    public GiantCrop? Giant { get; init; }
    public CropState? Crop { get; init; }
    public FertilizerState? Fertilizer { get; init; }

    internal static bool CanTill(LocationDefinition location, Position target) =>
        location.Region == WeatherRegion.Farm && location.WaterSource != target && location.Contains(target)
        && (location.Id != "Greenhouse" || target is { X: >= 4 and <= 15, Y: >= 10 and <= 19 })
        && target.X == Math.Floor(target.X) && target.Y == Math.Floor(target.Y);

    internal static bool Raining(WeatherKind weather) => weather is WeatherKind.Rain or WeatherKind.Storm;

    internal SoilTile WithMoisture(bool wet) =>
        IsWet == wet ? this : this with { IsWet = wet, Version = checked(Version + 1) };
}

// One field operation affects distinct tiles. Every target carries the last
// soil version observed by its caller. The server chooses actual bag slots.
public readonly record struct FarmTarget(Position Position, long SoilVersion);
public enum FarmOperation { ApplyItem, RemoveFertilizer, Harvest, Scythe }
public sealed record CultivateFarm(Guid SessionId, long ExpectedMovementEpoch, FarmOperation Operation,
    ImmutableArray<FarmTarget> Targets, int VisibleSlots, string? ItemId = null) : AwakePlayerCommand(SessionId);

public abstract record SoilAction(Guid SessionId, Position Target, long ExpectedMovementEpoch, long ExpectedSoilVersion)
    : AwakePlayerCommand(SessionId);
public abstract record SoilItemAction(Guid SessionId, Position Target, int SourceSlot, long ExpectedBackpackVersion,
    long ExpectedMovementEpoch, long ExpectedSoilVersion) : SoilAction(SessionId, Target, ExpectedMovementEpoch, ExpectedSoilVersion);

public sealed record TillSoil(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);
public sealed record WaterSoil(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch, long ExpectedSoilVersion)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);

public sealed record SoilTilled(long PlayerId, Guid ToolId, SoilTile Tile) : ServerEvent;
public sealed record SoilWatered(long PlayerId, Guid ToolId, SoilTile Tile) : ServerEvent;
public enum MoistureCause { WateringCan, Rain, Overnight, Mist }
public sealed record MoistureChange(SoilTile Before, SoilTile After);
public sealed record SoilMoistureChanged(long DayId, MoistureCause Cause, ImmutableArray<MoistureChange> Changes) : ServerEvent;
