namespace ValleyServer.Standalone;

// Power is tied to the online session and the selected instance. Time is server simulation time.
public sealed record ToolPower(Guid InstanceId, int Slot, int MaxLevel, TimeSpan Elapsed)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
    public int Level => (int)(Elapsed.Ticks / Interval.Ticks);
}

public sealed record BeginToolCharge(Guid SessionId, long ExpectedBackpackVersion, long ExpectedPowerVersion) : AwakePlayerCommand(SessionId);
public sealed record CancelToolCharge(Guid SessionId, long ExpectedPowerVersion) : AwakePlayerCommand(SessionId);
public abstract record TargetedToolCommand(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record UseTool(Guid SessionId, Position Target, long ExpectedBackpackVersion, long ExpectedVitalsVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch)
    : TargetedToolCommand(SessionId, Target, ExpectedBackpackVersion, ExpectedVitalsVersion, ExpectedPowerVersion, ExpectedMovementEpoch);

public enum ToolPowerReason { Started, Increased, Cancelled, Used, SelectionChanged, AttributesChanged, Warped, Left, DayEnded, EnteredBed, PassedOut }
public sealed record ToolPowerChanged(long PlayerId, Guid SessionId, long Version, ToolPower? Before,
    ToolPower? After, ToolPowerReason Reason) : ServerEvent;
public sealed record ToolUseResolved(long PlayerId, Guid InstanceId, string LocationId, Position Target,
    int PowerLevel, decimal StaminaSpent, int RemainingDurability) : ServerEvent;

public sealed record RefillTool(Guid SessionId, Position Source, long ExpectedBackpackVersion,
    long ExpectedPowerVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public enum ToolChargeReason { Used, Refilled }
public sealed record ToolChargeChanged(long PlayerId, Guid InstanceId, int Before, int After, int Capacity,
    ToolChargeReason Reason, string LocationId, Position Target, InventoryVersion BackpackVersion) : ServerEvent;
