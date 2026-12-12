namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> GrantSkillExperienceAsync(GrantSkillExperience command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (!_players.TryGetValue(command.PlayerId, out var player)) return Reject(ErrorCode.RoleUnavailable);
        if (!Enum.IsDefined(command.Skill) || command.Amount <= 0 || !ItemFlowModel.ValidReference(command.Source))
            return Reject(ErrorCode.InvalidPayload);
        var before = player.Skills[command.Skill];
        if (before.Version != command.ExpectedVersion) return Reject(ErrorCode.StaleEntity);

        if (before.Experience >= SkillProgress.Thresholds[^1]) return NoChange();
        if (_revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        _revision++;
        AwardSkill(player.Id, command.Skill, command.Amount, command.Source);
        return Applied();
    });

    // The calling transaction owns the world revision.
    private void AwardSkill(long playerId, SkillKind skill, int amount, string source)
    {
        var player = _players[playerId];
        var before = player.Skills[skill];
        long adjusted = (long)amount + (player.Discoveries.GuidePower ? 1 : 0);
        int applied = (int)Math.Min(adjusted, SkillProgress.Thresholds[^1] - before.Experience);
        if (applied == 0) return;
        int total = before.Experience + applied;
        var after = new SkillProgress(total, SkillProgress.LevelFor(total), before.Version + 1);
        _players[player.Id] = player with { Skills = player.Skills.SetItem(skill, after) };
        Broadcast(Emit(new SkillExperienceGained(player.Id, skill, amount, applied, before, after, source)));
        for (int level = before.Level + 1; level <= after.Level; level++)
            Broadcast(Emit(new SkillLevelChanged(player.Id, skill, level - 1, level, after.Version, source)));
        int mastery = DiscoveryState.MasteryPoints(total) - DiscoveryState.MasteryPoints(before.Experience);
        if (mastery > 0) Personal(player.Id, new MasteryExperienceGained(player.Id, skill, mastery, _players[player.Id].MasteryExperience));
    }
}
