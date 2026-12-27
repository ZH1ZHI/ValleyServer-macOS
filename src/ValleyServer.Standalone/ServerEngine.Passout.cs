namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> ResolvePassoutAsync(ResolvePassout command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (!_online.TryGetValue(command.PlayerId, out var actor)) return Reject(ErrorCode.RoleUnavailable);
        var player = _players[actor.PlayerId];
        var vitals = player.Vitals!;
        if (command.ExpectedDayId != _calendar.DayId || command.ExpectedVitalsVersion != vitals.Version)
            return Reject(ErrorCode.StaleEntity);
        if (player.Passout is not null) return NoChange();
        if (!vitals.Exhausted && vitals.Health > 0) return Reject(ErrorCode.InvalidPhase);
        _revision++;
        PassOut(actor, vitals.Health == 0 ? PassoutReason.HealthDepleted : PassoutReason.Exhaustion);
        return Applied();
    });

    // Shares the triggering damage, rule or clock revision.
    private void PassOut(OnlinePlayer actor, PassoutReason reason)
    {
        var player = Project(actor);
        if (player.Passout is not null) return;
        StopArcade(actor.PlayerId, "passout");
        UnreadyFestival(actor);
        CancelInvitations(actor.PlayerId);
        CancelOrb(actor, "passout");
        EndFishing(actor.PlayerId, "passout");
        ReleaseMount(actor, "passout");
        var incident = PassoutState.Create(player, _calendar, reason);
        _players[player.Id] = player with { Passout = incident };
        if (reason != PassoutReason.DayBoundary)
        {
            CancelSleep(SleepCancellation.PassedOut, player.Id);
            InterruptCharge(player.Id, ToolPowerReason.PassedOut);
            ReleaseLocks(actor, "passed out");
            _sessions[actor.SessionId].Presentations.Clear();
        }
        if (reason == PassoutReason.HealthDepleted && IsLevel(actor.LocationId)) RecordMineLoss(player.Id, incident.Id);
        Broadcast(Emit(new PlayerPassedOut(player.Id, incident, player.Vitals!)));
    }

    public Task<CommandResult> RescuePlayerAsync(RescuePlayer command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (!_players.TryGetValue(command.PlayerId, out var player)) return Reject(ErrorCode.RoleUnavailable);
        if (player.Passout is null || player.Passout.Id != command.PassoutId) return Reject(ErrorCode.StaleEntity);
        if (player.Vitals!.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        _revision++;
        RescueNow(player);
        return Applied();
    });

    private void RescueNow(PlayerRecord player)
    {
        var restored = Recover(player, overnight: false);
        if (_online.ContainsKey(player.Id)) CancelSleep(SleepCancellation.Rescued, player.Id);
        ChargeRescue(player);
        ApplyRecovery(player, restored, overnight: false);
    }

    private static PlayerRecord Recover(PlayerRecord player, bool overnight)
    {
        var v = player.Vitals!;
        int health = overnight ? v.MaxHealth : Math.Max(1, v.Health);
        decimal stamina = overnight ? v.MaxStamina : v.Exhausted ? Math.Min(1m, v.MaxStamina) : v.Stamina;
        if (health != v.Health || stamina != v.Stamina)
            player = player with { Vitals = v with { Health = health, Stamina = stamina, Version = checked(v.Version + 1) } };
        return player.Passout is null ? player : player with
        {
            Passout = null, ResumeLocationId = player.HomeLocationId, ResumePosition = player.BedPosition!.Value
        };
    }

    private void ApplyRecovery(PlayerRecord previous, PlayerRecord player, bool overnight)
    {
        var before = previous.Vitals!;
        var after = player.Vitals!;
        string source = overnight ? "overnight" : "rescue";
        _players[player.Id] = player;
        if (previous.Passout is null) WakeAfterSleep(player);
        else if (_online.TryGetValue(player.Id, out var actor))
            Relocate(actor, _locations[player.ResumeLocationId], player.ResumePosition, player.Facing, rescue: true);
        if (after.Health != before.Health) PublishHealth(player.Id, before, after, after.Health - before.Health, source);
        if (after.Stamina != before.Stamina) PublishStamina(player.Id, before, after, after.Stamina - before.Stamina, source);
        if (previous.Passout is { } incident)
            Broadcast(Emit(new PlayerRescued(player.Id, incident, player.ResumeLocationId, player.ResumePosition, before, after, overnight)));
    }
}
