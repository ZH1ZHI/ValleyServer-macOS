namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    // Bounded retry protection within this run. Automatic cues share their owning command's replay guard.
    private readonly Dictionary<Guid, PresentationRequest> _recentPresentations = [];
    private readonly Queue<Guid> _presentationOrder = new();

    public Task<CommandResult> TriggerSharedSoundAsync(TriggerSharedSound request) => TriggerPresentationAsync(request);
    public Task<CommandResult> TriggerSharedVisualEffectAsync(TriggerSharedVisualEffect request) => TriggerPresentationAsync(request);
    public Task<CommandResult> TriggerPlayerActionPresentationAsync(TriggerPlayerActionPresentation request) => TriggerPresentationAsync(request);

    private Task<CommandResult> TriggerPresentationAsync(PresentationRequest request) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (request.OperationId == Guid.Empty || (request.Radius is double radius && (!double.IsFinite(radius) || radius <= 0)))
            return Reject(ErrorCode.InvalidPayload);
        if (_recentPresentations.TryGetValue(request.OperationId, out var previous))
            return previous == request ? NoChange() : Reject(ErrorCode.InvalidPayload);

        PresentationEvent signal;
        switch (request)
        {
            case TriggerSharedSound sound:
                if (!ValidCue(sound.SoundId) || !double.IsFinite(sound.Volume) || sound.Volume is <= 0 or > 1)
                    return Reject(ErrorCode.InvalidPayload);
                signal = new SharedSoundTriggered(sound.Origin, sound.SoundId, sound.Volume);
                break;
            case TriggerSharedVisualEffect effect:
                if (!ValidCue(effect.EffectId) || effect.DurationMs is < 1 or > 60000)
                    return Reject(ErrorCode.InvalidPayload);
                signal = new SharedVisualEffectTriggered(effect.Origin, effect.EffectId, effect.DurationMs);
                break;
            case TriggerPlayerActionPresentation action:
                if (!TryPlayer(action.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
                if (_players[actor.PlayerId].Passout is not null) return Reject(ErrorCode.InvalidPhase);
                if (actor.MovementEpoch != action.ExpectedMovementEpoch) return Reject(ErrorCode.StaleUpdate);
                if (!ValidCue(action.ActionId) || action.DurationMs is < 1 or > 60000)
                    return Reject(ErrorCode.InvalidPayload);
                signal = ActionSignal(actor, action.ActionId, action.DurationMs);
                break;
            default: return Reject(ErrorCode.InvalidPayload);
        }

        var origin = signal.Origin;
        var error = CheckLocation(origin.LocationId, origin.InstanceId);
        if (error != ErrorCode.None) return Reject(error);
        if (!_locations[origin.LocationId].Contains(origin.Position)) return Reject(ErrorCode.InvalidPayload);
        if (!IsActive(origin.LocationId)) return Reject(ErrorCode.InvalidPhase);

        if (_presentationOrder.Count == _options.PresentationHistoryCapacity)
            _recentPresentations.Remove(_presentationOrder.Dequeue());
        _presentationOrder.Enqueue(request.OperationId);
        _recentPresentations.Add(request.OperationId, request);
        PublishPresentation(signal, request.Radius);
        return Applied();
    });

    private static bool ValidCue(string id) => id is { Length: > 0 and <= 128 }
        && char.IsAsciiLetterOrDigit(id[0]) && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private PlayerActionPresentationTriggered ActionSignal(OnlinePlayer actor, string id, int durationMs) =>
        new(new(actor.LocationId, actor.Position, _locations[actor.LocationId].InstanceId), actor.PlayerId,
            actor.SessionId, actor.MovementEpoch, actor.Facing, id, durationMs);

    private void PublishPresentation(PresentationEvent signal, double? radius = null)
    {
        var update = new EventUpdate(Emit(signal));
        var origin = signal.Origin;
        foreach (long id in _members[origin.LocationId].Order())
        {
            if (signal is PlayerActionPresentationTriggered action && action.PlayerId == id
                || signal is PlayerEmoteTriggered emote && emote.PlayerId == id) continue;
            var listener = _online[id];
            if (radius is double range && double.Hypot(listener.Position.X - origin.Position.X,
                listener.Position.Y - origin.Position.Y) > range) continue;
            var session = _sessions[listener.SessionId];
            if (session.Outbox.Count == _options.OutboundCapacity) continue;
            MakePresentationRoom(session);
            session.Presentations.Enqueue(new(++_outboundSequence, _revision, update));
        }
    }

    // Reliable updates always take priority over queued one-shot signals.
    private void MakePresentationRoom(Session session)
    {
        if (session.Outbox.Count + session.Presentations.Count >= _options.OutboundCapacity)
            session.Presentations.TryDequeue(out _);
    }

    private void PresentToolUse(OnlinePlayer actor, Position target, ItemInstance tool, int level)
    {
        bool watering = tool.Charge.HasValue;
        var action = ActionSignal(actor, watering ? "water" : "tool.use", 450) with
            { Target = target, ToolInstanceId = tool.Id, PowerLevel = level };
        var impact = action.Origin with { Position = target };
        PublishPresentation(action);
        PublishPresentation(new SharedSoundTriggered(impact, watering ? "water.pour" : "tool.hit", 1), 12);
        PublishPresentation(new SharedVisualEffectTriggered(impact, watering ? "water.splash" : "tool.dust", 350), 12);
    }
}
