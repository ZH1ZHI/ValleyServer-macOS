namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private CommandResult UpdateProfession(Guid sessionId, SkillKind skill, long expectedVersion, ChooseProfession? choice)
    {
        if (!TryPlayer(sessionId, out var online)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (!Enum.IsDefined(skill)) return Reject(ErrorCode.InvalidPayload);
        var player = _players[online.PlayerId];
        var before = player.Professions[skill];
        if (before.Version != expectedVersion) return Reject(ErrorCode.StaleEntity);

        ProfessionState next;
        if (choice is null)
        {
            if (before.Basic is null) return NoChange();
            next = ProfessionState.Initial;
        }
        else
        {
            var definition = Professions.Find(skill, choice.ProfessionId);
            if (definition is null) return Reject(ErrorCode.InvalidProfession);
            if (player.Skills[skill].Level < definition.RequiredLevel) return Reject(ErrorCode.SkillLevelTooLow);
            bool basic = definition.ParentId is null;
            if (!basic && definition.ParentId != before.Basic) return Reject(ErrorCode.MissingPrerequisite);
            var selected = basic ? before.Basic : before.Advanced;
            if (selected == definition.Id) return NoChange();
            if (selected is not null) return Reject(ErrorCode.ProfessionAlreadyChosen);
            next = basic ? before with { Basic = definition.Id } : before with { Advanced = definition.Id };
        }

        if (_revision == long.MaxValue || before.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var after = next with { Version = before.Version + 1 };
        _players[player.Id] = player with { Professions = player.Professions.SetItem(skill, after) };
        _revision++;
        Broadcast(Emit(choice is null
            ? new ProfessionChanged(player.Id, skill, before, after)
            : new ProfessionChosen(player.Id, skill, choice.ProfessionId, before, after)));
        return Applied();
    }
}
