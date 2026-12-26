using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ImmutableDictionary<string, WorldFlagState> _teamFlags;

    public Task<CommandResult> SetWorldFlagAsync(SetWorldFlag command) => InvokeAsync(() =>
        ReservedMineFlag(command.Target, command.Key) ? Reject(ErrorCode.AccessDenied) :
        UpdateFlag(command.Target, command.Key, command.Value, command.ExpectedVersion, command.Source, clear: false));

    public Task<CommandResult> ClearWorldFlagAsync(ClearWorldFlag command) => InvokeAsync(() =>
        ReservedMineFlag(command.Target, command.Key) ? Reject(ErrorCode.AccessDenied) :
        UpdateFlag(command.Target, command.Key, null, command.ExpectedVersion, command.Source, clear: true));

    private static bool ReservedMineFlag(FlagTarget target, string key) =>
        target == FlagTarget.Team && (MineSite.FromKey(key) != null || MineSite.ForVeinKey(key) != null);

    private CommandResult UpdateFlag(FlagTarget target, string key, string? value, long expectedVersion, string source, bool clear)
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (!WorldFlagState.ValidKey(key) || !ItemFlowModel.ValidReference(source) || expectedVersion < 0
            || (!clear && !ItemFlowModel.ValidReference(value))) return Reject(ErrorCode.InvalidPayload);

        PlayerRecord? owner = null;
        if (target is { Scope: FlagScope.Personal, PlayerId: long id })
        {
            if (!_players.TryGetValue(id, out owner)) return Reject(ErrorCode.RoleUnavailable);
        }
        else if (target != FlagTarget.Team) return Reject(ErrorCode.InvalidPayload);

        if (owner?.Story?.FlagKey == key) return Reject(ErrorCode.AccessDenied);
        var flags = owner is null ? _teamFlags : owner.PersonalFlags;
        var before = flags.GetValueOrDefault(key);
        if ((before?.Version ?? 0) != expectedVersion) return Reject(ErrorCode.StaleEntity);
        if (before?.Value == value) return NoChange();
        if (_revision == long.MaxValue || expectedVersion == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        var after = new WorldFlagState(value, expectedVersion + 1, source);
        var change = clear ? FlagChange.Cleared : before?.IsSet == true ? FlagChange.Changed : FlagChange.Set;
        var updated = flags.SetItem(key, after);
        if (owner is null) _teamFlags = updated;
        else _players[owner.Id] = owner with { PersonalFlags = updated };
        _revision++;
        var envelope = Emit(new WorldFlagChanged(target, key, change, before, after));
        if (owner is null) Broadcast(envelope);
        else if (_online.TryGetValue(owner.Id, out var online)) Send(_sessions[online.SessionId], new EventUpdate(envelope));
        return Applied();
    }
}
