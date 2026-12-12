namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> ApplyDamageAsync(ApplyDamage command) => InvokeAsync(() =>
        ChangeHealth(command.PlayerId, command.Amount, command.ExpectedVersion, command.Source, healing: false));

    public Task<CommandResult> ApplyHealingAsync(ApplyHealing command) => InvokeAsync(() =>
        ChangeHealth(command.PlayerId, command.Amount, command.ExpectedVersion, command.Source, healing: true));

    private ErrorCode CheckVitals(long playerId, long expectedVersion, string source)
    {
        if (_phase == WorldPhase.Stopping) return ErrorCode.ServerStopping;
        if (_phase != WorldPhase.Running) return ErrorCode.InvalidPhase;
        if (!_online.ContainsKey(playerId)) return ErrorCode.RoleUnavailable;
        if (!ItemFlowModel.ValidReference(source)) return ErrorCode.InvalidPayload;
        if (_players[playerId].Vitals!.Version != expectedVersion) return ErrorCode.StaleEntity;
        if (_players[playerId].Passout is not null) return ErrorCode.InvalidPhase;
        return ErrorCode.None;
    }

    private CommandResult ChangeHealth(long playerId, int amount, long expectedVersion, string source, bool healing)
    {
        var error = CheckVitals(playerId, expectedVersion, source);
        if (error != ErrorCode.None) return Reject(error);
        if (amount <= 0) return Reject(ErrorCode.InvalidPayload);
        var player = _players[playerId];
        var before = player.Vitals!;
        int applied = Math.Min(amount, healing ? before.MaxHealth - before.Health : before.Health);
        if (applied == 0) return NoChange();
        if (before.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var after = before with { Health = before.Health + (healing ? applied : -applied), Version = before.Version + 1 };
        _players[playerId] = player with { Vitals = after };
        _revision++;
        PublishHealth(playerId, before, after, amount, source);
        if (after.Health == 0) PassOut(_online[playerId], PassoutReason.HealthDepleted);
        return Applied();
    }

    private void PublishHealth(long playerId, PlayerVitals before, PlayerVitals after, int amount, string source)
    {
        bool healing = after.Health > before.Health;
        int applied = Math.Abs(after.Health - before.Health);
        Broadcast(Emit(new PlayerHealthChanged(playerId, before, after, source)));
        Broadcast(Emit(healing ? new PlayerHealed(playerId, amount, applied, source)
            : new PlayerDamaged(playerId, amount, applied, source)));
    }

    public Task<CommandResult> ChangeStaminaAsync(ChangeStamina command) => InvokeAsync(() =>
    {
        var error = CheckVitals(command.PlayerId, command.ExpectedVersion, command.Source);
        if (error != ErrorCode.None) return Reject(error);
        decimal delta = command.Delta;
        if (delta == 0 || decimal.Round(delta, 2) != delta) return Reject(ErrorCode.InvalidPayload);
        var player = _players[command.PlayerId];
        var before = player.Vitals!;
        if (delta < -before.Stamina) return Reject(ErrorCode.InsufficientStamina);
        decimal applied = Math.Min(delta, before.MaxStamina - before.Stamina);
        if (applied == 0) return NoChange();
        if (before.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var after = before with { Stamina = before.Stamina + applied, Version = before.Version + 1 };
        _players[player.Id] = player with { Vitals = after };
        _revision++;
        PublishStamina(player.Id, before, after, delta, command.Source);
        return Applied();
    });

    private void PublishStamina(long playerId, PlayerVitals before, PlayerVitals after, decimal delta, string source)
    {
        Broadcast(Emit(new PlayerStaminaChanged(playerId, before, after, delta, source)));
        if (before.Exhausted != after.Exhausted)
            Broadcast(Emit(new PlayerExhaustionChanged(playerId, after.Exhausted, source)));
    }
}
