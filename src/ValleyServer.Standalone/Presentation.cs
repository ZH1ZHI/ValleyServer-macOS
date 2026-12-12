namespace ValleyServer.Standalone;

// A cue is a logical identifier understood by clients. No media or animation data is loaded here.
public readonly record struct PresentationOrigin(string LocationId, Position Position, Guid? InstanceId = null);

// Host rule inputs only. A null radius means all current occupants of this location.
public abstract record PresentationRequest(Guid OperationId, double? Radius);
public sealed record TriggerSharedSound(Guid OperationId, PresentationOrigin Origin, string SoundId,
    double Volume = 1, double? Radius = null) : PresentationRequest(OperationId, Radius);
public sealed record TriggerSharedVisualEffect(Guid OperationId, PresentationOrigin Origin, string EffectId,
    int DurationMs, double? Radius = null) : PresentationRequest(OperationId, Radius);
public sealed record TriggerPlayerActionPresentation(Guid OperationId, Guid SessionId, long ExpectedMovementEpoch,
    string ActionId, int DurationMs, double? Radius = null) : PresentationRequest(OperationId, Radius);

public abstract record PresentationEvent(PresentationOrigin Origin) : ServerEvent;
public sealed record SharedSoundTriggered(PresentationOrigin Origin, string SoundId, double Volume) : PresentationEvent(Origin);
public sealed record SharedVisualEffectTriggered(PresentationOrigin Origin, string EffectId, int DurationMs) : PresentationEvent(Origin);
public sealed record PlayerActionPresentationTriggered(PresentationOrigin Origin, long PlayerId, Guid SessionId,
    long MovementEpoch, int Facing, string ActionId, int DurationMs, Position? Target = null,
    Guid? ToolInstanceId = null, int PowerLevel = 0) : PresentationEvent(Origin);
