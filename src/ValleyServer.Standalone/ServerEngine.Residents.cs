using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private readonly Dictionary<Guid, NpcState> _npcs;
    private bool ValidNpcPoint(string id, Position p) => !string.IsNullOrWhiteSpace(id)
        && _locations.TryGetValue(id, out var location) && !IsLevel(id) && location.Contains(p);

    private ErrorCode CheckNpc(Guid id, long version, out NpcState npc)
    {
        npc = null!;
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return error;
        return _npcs.TryGetValue(id, out npc!) && npc.Version == version ? ErrorCode.None : ErrorCode.StaleEntity;
    }

    private ErrorCode ReachNpc(OnlinePlayer actor, Guid id, long version, out NpcState npc)
    {
        var error = CheckNpc(id, version, out npc);
        if (error != ErrorCode.None) return error;
        return actor.LocationId == npc.LocationId && CanReachPosition(actor, npc.Position) ? ErrorCode.None : ErrorCode.OutOfReach;
    }

    public Task<CommandResult> SpawnNpcAsync(SpawnNpc c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(c.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        if (!PlayerRoster.ValidName(c.Name) || !ValidNpcPoint(c.Home, c.Position)) return Reject(ErrorCode.InvalidPayload);
        var npc = new NpcState(Guid.NewGuid(), c.Name, c.Home, c.Position, c.Home, c.Position, NpcActivity.Home, []);
        _npcs.Add(npc.Id, npc);
        _revision++;
        Broadcast(Emit(new NpcSpawned(npc)));
        return Applied();
    });

    public Task<CommandResult> AssignNpcScheduleAsync(AssignNpcSchedule c) => InvokeAsync(() =>
    {
        var error = CheckNpc(c.NpcId, c.ExpectedVersion, out var n);
        if (error != ErrorCode.None) return Reject(error);
        if (_island.Visitors.Contains(n.Id)) return Reject(ErrorCode.ResourceBusy);
        if (!NpcState.ValidSchedule(c.Schedule, ValidNpcPoint)) return Reject(ErrorCode.InvalidPayload);
        if (n.Schedule.SequenceEqual(c.Schedule)) return NoChange();
        var next = (n with { Schedule = c.Schedule, Version = n.Version + 1 }).At(_calendar.TimeOfDay);
        _revision++;
        Broadcast(Emit(new NpcScheduleAssigned(n.Id, next.Schedule, next.Version)));
        CommitNpc(n, next);
        return Applied();
    });

    public Task<CommandResult> MoveNpcAsync(MoveNpc c) => InvokeAsync(() =>
    {
        var error = CheckNpc(c.NpcId, c.ExpectedVersion, out var n);
        if (error != ErrorCode.None) return Reject(error);
        if (_island.Visitors.Contains(n.Id)) return Reject(ErrorCode.ResourceBusy);
        if (!ValidNpcPoint(c.LocationId, c.Position) || !Enum.IsDefined(c.Activity)) return Reject(ErrorCode.InvalidPayload);
        var next = n with { LocationId = c.LocationId, Position = c.Position, Activity = c.Activity };
        if (next == n) return NoChange();
        _revision++;
        CommitNpc(n, next with { Version = n.Version + 1 });
        return Applied();
    });

    public Task<CommandResult> ChangeNpcHomeAsync(ChangeNpcHome c) => InvokeAsync(() =>
    {
        var error = CheckNpc(c.NpcId, c.ExpectedVersion, out var n);
        if (error != ErrorCode.None) return Reject(error);
        if (!ValidNpcPoint(c.Home, c.Position)) return Reject(ErrorCode.InvalidLocation);
        if (n.Home == c.Home && n.HomePosition == c.Position) return NoChange();
        _revision++;
        var next = n with { Home = c.Home, HomePosition = c.Position, Version = n.Version + 1 };
        Broadcast(Emit(new NpcHomeChanged(n.Id, n.Home, next.Home, next.HomePosition, next.Version)));
        CommitNpc(n, n.Activity == NpcActivity.Home ? next with { Position = c.Position, LocationId = c.Home } : next);
        return Applied();
    });

    public Task<CommandResult> RemoveNpcAsync(RemoveNpc c) => InvokeAsync(() =>
    {
        var error = CheckNpc(c.NpcId, c.ExpectedVersion, out var n);
        if (error != ErrorCode.None) return Reject(error);
        if (_island.Visitors.Contains(n.Id)) return Reject(ErrorCode.ResourceBusy);
        if (_bonds.Any(b => b.Other.NpcId == n.Id && b.Status != RelationshipStatus.Friends)) return Reject(ErrorCode.ResourceBusy);
        _bonds = _bonds.RemoveAll(b => b.Other.NpcId == n.Id);
        _npcs.Remove(n.Id);
        _revision++;
        InvalidateDialogue(n.Id);
        Broadcast(Emit(new NpcRemoved(n)));
        return Applied();
    });

    private void InvalidateDialogue(Guid id)
    {
        foreach (var p in _online.Values.Where(p => p.Dialogue?.NpcId == id).ToArray())
            _online[p.PlayerId] = p with { Dialogue = null };
    }

    private void CommitNpc(NpcState before, NpcState next)
    {
        if (next == before) return;
        _npcs[next.Id] = next;
        InvalidateDialogue(next.Id);
        if (before.LocationId != next.LocationId)
            Broadcast(Emit(new NpcLocationChanged(next.Id, before.LocationId, next.LocationId, next.Position, next.Version)));
        else if (before.Position != next.Position)
            Broadcast(Emit(new NpcPositionChanged(next.Id, next.LocationId, before.Position, next.Position, next.Version)));
        if (before.Activity != next.Activity) Broadcast(Emit(new NpcActivityChanged(next.Id, before.Activity, next.Activity, next.Version)));
    }

    private void AdvanceNpcs()
    {
        foreach (var p in _online.Values.Where(p => p.Dialogue is { } d && (d.EndStep <= _calendar.Step || _calendar.TimeOfDay == 2600)).ToArray())
            _online[p.PlayerId] = p with { Dialogue = null };
        if (_calendar.TimeOfDay >= 1800 && !_island.Visitors.IsEmpty)
            ReturnVisitors(_island with { Visitors = [], Version = _island.Version + 1 });
        foreach (var n in _npcs.Values.OrderBy(n => n.Id).ToArray())
        {
            if (_island.Visitors.Contains(n.Id) || !n.Schedule.Any(s => s.Time == _calendar.TimeOfDay)) continue;
            var next = n.At(_calendar.TimeOfDay);
            if (next != n) CommitNpc(n, next with { Version = n.Version + 1 });
        }
    }

    private CommandResult Talk(TalkToNpc c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        error = ReachNpc(actor, c.NpcId, c.ExpectedVersion, out var npc);
        if (error != ErrorCode.None) return Reject(error);
        var d = new DialogueContext(Guid.NewGuid(), npc.Id, npc.Version, actor.MovementEpoch, _calendar.Step + 3);
        _online[actor.PlayerId] = actor with { Dialogue = d };
        return Applied();
    }

    private CommandResult Answer(ChooseDialogueOutcome c)
    {
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (!Enum.IsDefined(c.Choice)) return Reject(ErrorCode.InvalidPayload);
        if (actor.Dialogue is not { } d || c.DialogueId != d.Id || d.Epoch != actor.MovementEpoch || _calendar.Step >= d.EndStep)
            return Reject(ErrorCode.StaleEntity);
        var error = ReachNpc(actor, d.NpcId, d.NpcVersion, out var npc);
        if (error != ErrorCode.None) return Reject(error);
        string key = $"dialogue.{npc.Id:N}";
        var previous = _players[actor.PlayerId].PersonalFlags.GetValueOrDefault(key);
        string day = _calendar.DayId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (previous?.Value?.StartsWith(day + "/", StringComparison.Ordinal) == true) return Reject(ErrorCode.InvalidPhase);
        var result = UpdateFlag(FlagTarget.Personal(actor.PlayerId), key, $"{day}/{c.Choice}", previous?.Version ?? 0, "dialogue", false);
        if (result.Kind != ResultKind.Applied) return result;
        _online[actor.PlayerId] = actor with { Dialogue = null };
        Personal(actor.PlayerId, new NpcDialogueOutcomeApplied(npc.Id, actor.PlayerId, d.Id, c.Choice, _calendar.DayId));
        return Applied();
    }

    private void Personal(long playerId, ServerEvent fact)
    {
        var envelope = Emit(fact);
        if (_online.TryGetValue(playerId, out var owner)) Send(_sessions[owner.SessionId], new EventUpdate(envelope));
    }
}
