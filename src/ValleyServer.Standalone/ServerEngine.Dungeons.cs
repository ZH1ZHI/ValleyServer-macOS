using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private DungeonRules _dungeon;
    private readonly Dictionary<Guid, DungeonLevel> _levels = [];
    private ImmutableArray<DungeonLevel> Levels() => _levels.Values.OrderBy(l => l.Number).ToImmutableArray();

    private bool IsLevel(string locationId) => _locations.TryGetValue(locationId, out var room)
        && room.InstanceId is Guid id && _levels.ContainsKey(id);

    private DungeonLevel GetFloor(int number)
    {
        var level = _levels.Values.FirstOrDefault(l => l.Number == number);
        if (level != null) return level;
        level = DungeonLevel.Generate(_worldId, _calendar.DayId, number, _dungeon.Difficulty);
        _levels.Add(level.Id, level);
        _locations.Add(level.Room.Id, level.Room);
        _members.Add(level.Room.Id, []);
        Broadcast(Emit(new DungeonLevelGenerated(level)));
        return level;
    }

    public Task<CommandResult> GenerateDungeonLevelAsync(GenerateDungeonLevel c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (c.Floor is < 1 or > DungeonLevel.LastFloor) return Reject(ErrorCode.InvalidPayload);
        if (c.ExpectedDayId != _calendar.DayId) return Reject(ErrorCode.StaleEntity);
        if (_levels.Values.Any(l => l.Number == c.Floor)) return NoChange();
        GetFloor(c.Floor);
        return Applied();
    });

    public Task<CommandResult> RetireDungeonLevelAsync(RetireDungeonLevel c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!_levels.TryGetValue(c.LevelId, out var level) || c.ExpectedVersion != level.Version) return Reject(ErrorCode.StaleEntity);
        if (LocationInUse(level.Room.Id)) return Reject(ErrorCode.LocationBusy);
        RetireFloor(level, "host");
        return Applied();
    });

    private void RetireFloor(DungeonLevel level, string reason)
    {
        _levels.Remove(level.Id);
        _locations.Remove(level.Room.Id);
        _members.Remove(level.Room.Id);
        Broadcast(Emit(new DungeonLevelRetired(level.Id, level.Number, reason)));
    }

    public Task<CommandResult> ChangeDungeonDifficultyAsync(ChangeDungeonDifficulty c) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return Reject(error);
        if (!Enum.IsDefined(c.Difficulty)) return Reject(ErrorCode.InvalidPayload);
        if (c.ExpectedVersion != _dungeon.Version) return Reject(ErrorCode.StaleEntity);
        if (c.Difficulty == _dungeon.Difficulty) return NoChange();
        if (_levels.Count != 0) return Reject(ErrorCode.ResourceBusy);
        var before = _dungeon;
        _dungeon = before with { Difficulty = c.Difficulty, Version = before.Version + 1 };
        _revision++;
        Broadcast(Emit(new DungeonDifficultyChanged(before, _dungeon)));
        return Applied();
    });

    private CommandResult EnterMine(EnterDungeonLevel c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (_calendar.DayId != c.ExpectedDayId) return Reject(ErrorCode.StaleEntity);
        if (actor.LocationId != "Town" || !_locations["Town"].Contains(DungeonLevel.Entrance)
            || !CanReachPosition(actor, DungeonLevel.Entrance)) return Reject(ErrorCode.OutOfReach);
        if (c.Floor < 1 || c.Floor > Math.Max(1, _players[actor.PlayerId].Mine.Deepest)) return Reject(ErrorCode.MissingPrerequisite);
        _revision++;
        VisitLevel(actor, GetFloor(c.Floor));
        return Applied();
    }

    private void VisitLevel(OnlinePlayer actor, DungeonLevel level)
    {
        ReleaseLocks(actor, "dungeon");
        RecordDepth(actor.PlayerId, level.Number);
        Relocate(actor, level.Room, DungeonLevel.Landing, actor.Facing);
        Broadcast(Emit(new DungeonLevelEntered(actor.PlayerId, level.Id, level.Number, _online[actor.PlayerId].MovementEpoch)));
    }

    // The caller owns the world revision and has verified the actual destination.
    private void RecordDepth(long playerId, int floor, bool connected = false)
    {
        var p = _players[playerId];
        var mine = p.Mine;
        if (floor > (connected ? mine.ConnectedDepth : mine.Deepest))
        {
            var next = connected && floor > 2
                ? mine with { ShaftDepth = floor, Version = mine.Version + 1 }
                : mine with { Deepest = floor, Version = mine.Version + 1 };
            _players[p.Id] = p with { Mine = next };
            Broadcast(Emit(new MineProgressChanged(p.Id, mine, next)));
            AwardSkill(p.Id, SkillKind.Mining, 5, "mine:depth");
        }
    }

    private void RevealLadder(DungeonLevel level)
    {
        if (!level.GateOpen || level.Ladder || level.Monsters.Count != 0) return;
        _levels[level.Id] = level with { Ladder = true };
        Broadcast(Emit(new LadderRevealed(level.Id, DungeonLevel.Exit, level.Version)));
    }

    private CommandResult Explore(DungeonCommand c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (!_levels.TryGetValue(c.LevelId, out var level) || level.Version != c.ExpectedLevelVersion
            || actor.LocationId != level.Room.Id) return Reject(ErrorCode.StaleEntity);
        long id = actor.PlayerId;
        var player = _players[id];
        if (c is PerformAttack attack) return CastSpell(actor, level, attack);
        if (c is ActivateDungeonSwitch toggle)
        {
            if (toggle.Index is < 0 or > 1) return Reject(ErrorCode.InvalidPayload);
            if (!CanReachPosition(actor, DungeonLevel.Switch(toggle.Index))) return Reject(ErrorCode.OutOfReach);
            int mask = level.SwitchMask | (1 << toggle.Index);
            if (mask == level.SwitchMask) return NoChange();
            var next = level with { SwitchMask = mask, Version = level.Version + 1 };
            _levels[level.Id] = next;
            Broadcast(Emit(new DungeonSwitchChanged(id, level.Id, toggle.Index, mask, next.Version)));
            if (next.GateOpen)
            {
                Broadcast(Emit(new DungeonGateOpened(level.Id, next.Version)));
                RevealLadder(next);
            }
            return Applied();
        }
        if (c is RestoreVolcanoBridge bridge)
        {
            if (bridge.ExpectedRulesVersion != _dungeon.Version) return Reject(ErrorCode.StaleEntity);
            if (_dungeon.Bridge) return NoChange();
            if (level.Number != 3 || !level.GateOpen) return Reject(ErrorCode.MissingPrerequisite);
            if (!CanReachPosition(actor, DungeonLevel.Exit)) return Reject(ErrorCode.OutOfReach);
            var result = ConsumeResource(id, bridge.SourceSlot, bridge.ExpectedBackpackVersion, "wood", 3, "mine:bridge", out var cost);
            if (result.Kind != ResultKind.Applied) return result;
            _dungeon = _dungeon with { Bridge = true, Version = _dungeon.Version + 1 };
            Broadcast(Emit(new VolcanoBridgeChanged(id, _dungeon, cost)));
            return Applied();
        }
        if (!level.Ladder) return Reject(ErrorCode.MissingPrerequisite);
        if (!CanReachPosition(actor, DungeonLevel.Exit)) return Reject(ErrorCode.OutOfReach);
        if (c is ClaimDungeonReward reward)
        {
            var mine = player.Mine;
            if (reward.ExpectedProgressVersion != mine.Version || mine.Rewards.ContainsKey(level.Number))
                return Reject(ErrorCode.StaleEntity);
            var grant = Guid.NewGuid();
            var result = ApplyItemFlow(ItemFlowKind.Grant, grant, InventoryModel.BackpackId(id), reward.TargetSlot,
                DungeonLevel.Reward(level.Number), reward.ExpectedBackpackVersion, DungeonLevel.Source(level.Number));
            if (result.Kind != ResultKind.Applied) return result;
            var next = mine with { Version = mine.Version + 1, Rewards = mine.Rewards.Add(level.Number, grant) };
            _players[id] = player with { Mine = next };
            Broadcast(Emit(new MineProgressChanged(id, mine, next)));
            Broadcast(Emit(new DungeonRewardClaimed(id, level.Id, level.Number, grant)));
            return result;
        }
        if (c is not (UseShaft or UseLadder)) return Reject(ErrorCode.InvalidPayload);
        int target = level.Number + (c is UseShaft ? 2 : 1);
        if (target > DungeonLevel.LastFloor || target > 3 && !_dungeon.Bridge) return Reject(ErrorCode.MissingPrerequisite);
        var v = player.Vitals!;
        int loss = c is UseShaft ? Math.Min(5, v.Health - 1) : 0;
        if (loss > 0 && v.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        _revision++;
        var destination = GetFloor(target);
        if (loss > 0)
        {
            var after = v with { Version = v.Version + 1, Health = v.Health - loss };
            _players[id] = player with { Vitals = after };
            PublishHealth(id, v, after, loss, "mine:shaft");
        }
        VisitLevel(actor, destination);
        if (c is UseShaft) Broadcast(Emit(new ShaftUsed(id, level.Id, destination.Id, loss)));
        return Applied();
    }
}
