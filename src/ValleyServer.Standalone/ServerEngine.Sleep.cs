using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record SleepPresence(Guid SessionId, long PlayerId, SleepState Sleep, long SleepVersion, Guid? SleepCheckId);
public sealed record SleepRoster(long DayId, WorldPhase Phase, ReadyCheck? Check, ImmutableArray<SleepPresence> Players);

public sealed partial class ServerEngine
{
    private ReadyCheck? _readyCheck;

    public Task<SleepRoster> GetSleepRosterAsync() => InvokeAsync(() => new SleepRoster(_calendar.DayId, _phase,
        _readyCheck, _online.Values.OrderBy(p => p.PlayerId).Select(p =>
            new SleepPresence(p.SessionId, p.PlayerId, p.Sleep, p.SleepVersion, p.SleepCheckId)).ToImmutableArray()));

    public Task<CommandResult> BeginReadyCheckAsync(BeginReadyCheck command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running || !_online.Keys.Any(id => _players[id].Passout is null)) return Reject(ErrorCode.InvalidPhase);
        if (command.ExpectedDayId != _calendar.DayId) return Reject(ErrorCode.StaleEntity);
        if (_readyCheck is not null) return NoChange();
        StartSleepCheck();
        return Applied();
    });

    public Task<CommandResult> CancelReadyCheckAsync(CancelReadyCheck command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (_readyCheck?.Id != command.CheckId) return Reject(ErrorCode.StaleEntity);
        CancelSleep(SleepCancellation.Host);
        return Applied();
    });

    private void StartSleepCheck()
    {
        _readyCheck = new(Guid.NewGuid(), _calendar.DayId, _online.Keys.Where(id => _players[id].Passout is null).ToImmutableSortedSet(), []);
        Broadcast(Emit(new ReadyCheckStarted(_readyCheck)));
    }

    private void ChangeSleep(long playerId, Guid checkId, SleepState state)
    {
        var player = _online[playerId];
        if (player.Sleep == state) return;
        var updated = player with { Sleep = state, SleepVersion = player.SleepVersion + 1,
            SleepCheckId = state == SleepState.Awake ? null : checkId };
        _online[playerId] = updated;
        Broadcast(Emit(new PlayerSleepStateChanged(checkId, playerId, player.SessionId, player.Sleep, state, updated.SleepVersion)));
        if (state == SleepState.Ready || (player.Sleep == SleepState.Ready && state != SleepState.Sleeping))
            Broadcast(Emit(new PlayerReadyChanged(checkId, playerId, state == SleepState.Ready, updated.SleepVersion)));
    }

    private CommandResult Enter(EnterBed command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (command.ExpectedDayId != _calendar.DayId || command.ExpectedSleepVersion != player.SleepVersion)
            return Reject(ErrorCode.StaleEntity);
        if (player.Sleep != SleepState.Awake) return NoChange();
        var record = _players[player.PlayerId];
        if (record.Passout is not null) return Reject(ErrorCode.InvalidPhase);
        if (player.LocationId != record.HomeLocationId || !CanReachPosition(player, record.BedPosition!.Value))
            return Reject(ErrorCode.OutOfReach);
        if (_readyCheck is null) StartSleepCheck();
        InterruptCharge(player.PlayerId, ToolPowerReason.EnteredBed);
        ReleaseLocks(player, "entered bed");
        ChangeSleep(player.PlayerId, _readyCheck!.Id, SleepState.InBed);
        return Applied();
    }

    private CommandResult ExitBed(LeaveBed command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (_readyCheck?.Id != command.CheckId || player.SleepVersion != command.ExpectedSleepVersion)
            return Reject(ErrorCode.StaleEntity);
        if (player.Sleep == SleepState.Awake) return NoChange();
        CancelSleep(SleepCancellation.LeftBed, player.PlayerId);
        return Applied();
    }

    private void CancelSleep(SleepCancellation reason, long? playerId = null)
    {
        if (_readyCheck is not { } check) return;
        _readyCheck = null;
        foreach (var id in check.Participants) ChangeSleep(id, check.Id, SleepState.Awake);
        Broadcast(Emit(new ReadyCheckCancelled(check, reason, playerId)));
    }

    private Task<CommandResult> RespondToSleepCheck(SetReady command)
    {
        if (_phase == WorldPhase.Stopping) return Task.FromResult(Reject(ErrorCode.ServerStopping));
        if (!TryPlayer(command.SessionId, out var player)) return Task.FromResult(Reject(ErrorCode.InvalidSession));
        if (_phase != WorldPhase.Running) return Task.FromResult(Reject(ErrorCode.InvalidPhase));
        if (_readyCheck is not { } check || check.Id != command.CheckId || player.SleepVersion != command.ExpectedSleepVersion)
            return Task.FromResult(Reject(ErrorCode.StaleEntity));
        if (player.Sleep == SleepState.Awake || !check.Participants.Contains(player.PlayerId))
            return Task.FromResult(Reject(ErrorCode.InvalidPhase));
        if (check.ReadyPlayers.Contains(player.PlayerId) == command.Ready) return Task.FromResult(NoChange());

        var ready = command.Ready ? check.ReadyPlayers.Add(player.PlayerId) : check.ReadyPlayers.Remove(player.PlayerId);
        bool complete = ready.SetEquals(check.Participants);
        if (complete && _revision > long.MaxValue - 2) return Task.FromResult(Reject(ErrorCode.InvalidPhase));
        _readyCheck = check with { ReadyPlayers = ready };
        ChangeSleep(player.PlayerId, check.Id, command.Ready ? SleepState.Ready : SleepState.InBed);
        if (!complete) return Task.FromResult(Applied());

        Broadcast(Emit(new ReadyCheckCompleted(_readyCheck)));
        _readyCheck = null;
        foreach (var id in ready) ChangeSleep(id, check.Id, SleepState.Sleeping);
        return StartDayTransition(check.DayId);
    }

    private void WakeAfterSleep(PlayerRecord record)
    {
        if (!_online.TryGetValue(record.Id, out var player) || player.Sleep != SleepState.Sleeping) return;
        var awake = player with { Position = record.ResumePosition, MovementEpoch = player.MovementEpoch + 1, LastMovementSequence = -1 };
        _online[record.Id] = awake;
        Broadcast(Emit(new PlayerPositionChanged(record.Id, awake.LocationId, player.Position,
            awake.Position, awake.Facing, awake.MovementEpoch)));
        ChangeSleep(record.Id, player.SleepCheckId!.Value, SleepState.Awake);
    }
}
