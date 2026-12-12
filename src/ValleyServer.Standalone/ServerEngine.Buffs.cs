namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> ApplyBuffAsync(ApplyBuff command) => InvokeAsync(() =>
        SetBuff(command.SessionId, command.BuffId, command.Strength, command.DurationSteps,
            command.Source, command.ExpectedVersion, refresh: false));

    public Task<CommandResult> RefreshBuffAsync(RefreshBuff command) => InvokeAsync(() =>
        SetBuff(command.SessionId, command.BuffId, command.Strength, command.DurationSteps,
            command.Source, command.ExpectedVersion, refresh: true));

    private ErrorCode CheckBuffRequest(Guid sessionId, string id, string source, long expectedVersion, out OnlinePlayer player)
    {
        player = null!;
        if (_phase == WorldPhase.Stopping) return ErrorCode.ServerStopping;
        if (_phase != WorldPhase.Running) return ErrorCode.InvalidPhase;
        if (!TryPlayer(sessionId, out player)) return ErrorCode.InvalidSession;
        if (player.BuffVersion != expectedVersion) return ErrorCode.StaleEntity;
        if (!ItemFlowModel.ValidReference(id) || !ItemFlowModel.ValidReference(source)) return ErrorCode.InvalidPayload;
        return ErrorCode.None;
    }

    private CommandResult SetBuff(Guid sessionId, string id, int strength, int durationSteps,
        string source, long expectedVersion, bool refresh)
    {
        var error = CheckBuffRequest(sessionId, id, source, expectedVersion, out var player);
        if (error != ErrorCode.None) return Reject(error);
        if (strength <= 0 || durationSteps <= 0) return Reject(ErrorCode.InvalidPayload);
        player.Buffs.TryGetValue(id, out var before);
        if (refresh && before is null) return Reject(ErrorCode.InvalidBuff);
        if (!refresh && before is not null) return Reject(ErrorCode.BuffAlreadyActive);

        var buff = PlanBuff(id, strength, durationSteps, source, before);
        if (before == buff) return NoChange();
        if (player.BuffVersion == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        CommitBuff(player, before, buff);
        return Applied();
    }

    private PlayerBuff PlanBuff(string id, int strength, int durationSteps, string source, PlayerBuff? before) =>
        new(id, strength, source, before?.AppliedAtStep ?? _calendar.Step, _calendar.Step + durationSteps);

    private void CommitBuff(OnlinePlayer player, PlayerBuff? before, PlayerBuff buff)
    {
        var updated = player with { Buffs = player.Buffs.SetItem(buff.Id, buff), BuffVersion = player.BuffVersion + 1 };
        _online[player.PlayerId] = updated;
        Broadcast(Emit(before is null
            ? new BuffApplied(player.PlayerId, player.SessionId, updated.BuffVersion, buff)
            : new BuffRefreshed(player.PlayerId, player.SessionId, updated.BuffVersion, before, buff)));
    }

    public Task<CommandResult> RemoveBuffAsync(RemoveBuff command) => InvokeAsync(() =>
    {
        var error = CheckBuffRequest(command.SessionId, command.BuffId, command.Reason, command.ExpectedVersion, out var player);
        if (error != ErrorCode.None) return Reject(error);
        if (!player.Buffs.TryGetValue(command.BuffId, out var buff)) return NoChange();
        EndBuff(player, buff, command.Reason);
        return Applied();
    });

    private void EndBuff(OnlinePlayer player, PlayerBuff buff, string? reason)
    {
        var updated = player with { Buffs = player.Buffs.Remove(buff.Id), BuffVersion = player.BuffVersion + 1 };
        _online[player.PlayerId] = updated;
        Broadcast(Emit(reason is null
            ? new BuffExpired(player.PlayerId, player.SessionId, updated.BuffVersion, buff)
            : new BuffRemoved(player.PlayerId, player.SessionId, updated.BuffVersion, buff, reason)));
    }

    private void ExpireBuffs()
    {
        // Read current deadlines so a refresh or removal cannot leave a stale timer behind.
        foreach (var player in _online.Values.Where(p => p.Buffs.Count > 0).OrderBy(p => p.PlayerId).ToArray())
            foreach (var buff in player.Buffs.Values)
                if (buff.ExpiresAtStep <= _calendar.Step) EndBuff(_online[player.PlayerId], buff, null);
    }
}
