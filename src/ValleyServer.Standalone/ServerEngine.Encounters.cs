using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private ErrorCode CheckLevel(Guid id, long version, out DungeonLevel level)
    {
        level = null!;
        var error = CheckWorldWrite();
        if (error != ErrorCode.None) return error;
        return _levels.TryGetValue(id, out level!) && level.Version == version ? ErrorCode.None : ErrorCode.StaleEntity;
    }

    private static bool MonsterTile(DungeonLevel level, Position p) => level.Room.Contains(p) && (p.X < 6 || level.GateOpen);

    public Task<CommandResult> SpawnMonsterAsync(SpawnMonster c) => InvokeAsync(() =>
    {
        var error = CheckLevel(c.LevelId, c.ExpectedVersion, out var level);
        if (error != ErrorCode.None) return Reject(error);
        if (!Enum.IsDefined(c.Kind) || !MonsterTile(level, c.Position)) return Reject(ErrorCode.InvalidPayload);
        if (level.Ladder) return Reject(ErrorCode.InvalidPhase);
        if (level.Monsters.Count >= 12) return Reject(ErrorCode.CapacityExceeded);
        int health = (c.Kind == MonsterKind.Puff ? 4 : 6) + (level.Difficulty == DungeonDifficulty.Challenge ? 4 : 0);
        var creature = new MonsterState(Guid.NewGuid(), c.Kind, c.Position, health);
        var next = level with { Version = level.Version + 1, Monsters = level.Monsters.Add(creature.Id, creature) };
        _levels[level.Id] = next;
        Broadcast(Emit(new MonsterSpawned(level.Id, creature, next.Version)));
        return Applied();
    });

    public Task<CommandResult> UpdateMonsterAsync(UpdateMonster c) => InvokeAsync(() =>
    {
        var error = CheckLevel(c.LevelId, c.ExpectedVersion, out var level);
        if (error != ErrorCode.None) return Reject(error);
        if (!level.Monsters.TryGetValue(c.MonsterId, out var before)) return Reject(ErrorCode.StaleEntity);
        if (!MonsterTile(level, c.Position)) return Reject(ErrorCode.InvalidPayload);
        if (before.Position == c.Position) return NoChange();
        UpdateCreature(level, before, before with { Position = c.Position });
        return Applied();
    });

    private void UpdateCreature(DungeonLevel level, MonsterState before, MonsterState after)
    {
        var next = level with { Version = level.Version + 1, Monsters = level.Monsters.SetItem(before.Id, after) };
        _levels[level.Id] = next;
        Broadcast(Emit(new MonsterStateChanged(level.Id, before, after, next.Version)));
    }

    public Task<CommandResult> ResolveMonsterContactAsync(ResolveMonsterContact c) => InvokeAsync(() =>
    {
        var error = CheckLevel(c.LevelId, c.ExpectedVersion, out var level);
        if (error != ErrorCode.None) return Reject(error);
        if (!level.Monsters.TryGetValue(c.MonsterId, out var monster)) return Reject(ErrorCode.StaleEntity);
        if (!TryPlayer(c.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        if (actor.MovementEpoch != c.ExpectedMovementEpoch || actor.LocationId != level.Room.Id) return Reject(ErrorCode.StaleUpdate);
        if (!CanReachPosition(actor, monster.Position)) return Reject(ErrorCode.OutOfReach);
        if (monster.LastContactStep >= _calendar.Step) return Reject(ErrorCode.InvalidPhase);
        int amount = level.Difficulty == DungeonDifficulty.Challenge ? 20 : 10;
        var result = ChangeHealth(actor.PlayerId, amount, c.ExpectedVitalsVersion, "cave:contact", false);
        if (result.Kind != ResultKind.Applied) return result;
        // Health depletion can have removed this player's pending orb.
        UpdateCreature(_levels[level.Id], monster, monster with { LastContactStep = _calendar.Step });
        return result;
    });

    private CommandResult CastSpell(OnlinePlayer actor, DungeonLevel level, PerformAttack c)
    {
        if (!level.Monsters.TryGetValue(c.MonsterId, out var target)) return Reject(ErrorCode.StaleEntity);
        if (!Enum.IsDefined(c.Spell)) return Reject(ErrorCode.InvalidPayload);
        var p = _players[actor.PlayerId];
        var v = p.Vitals!;
        if (v.Version != c.ExpectedVitalsVersion) return Reject(ErrorCode.StaleEntity);
        if (v.Stamina < 2) return Reject(ErrorCode.InsufficientStamina);
        if (v.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (level.Orbs.Values.Any(o => o.SessionId == actor.SessionId)) return Reject(ErrorCode.ResourceBusy);
        if (c.Spell == Spell.Pulse && !CanReachPosition(actor, target.Position)) return Reject(ErrorCode.OutOfReach);
        int power = (c.Spell == Spell.Pulse ? 4 : 6) + 2 * p.TrinketPower;
        var next = level with { Version = level.Version + 1 };
        var after = v with { Stamina = v.Stamina - 2, Version = v.Version + 1 };
        _players[p.Id] = p with { Vitals = after };
        _revision++;
        PublishStamina(p.Id, v, after, -2, "cave:spell");
        Broadcast(Emit(new AttackResolved(p.Id, level.Id, target.Id, c.Spell, power, next.Version)));
        if (c.Spell == Spell.Star)
        {
            var orb = new StarOrb(Guid.NewGuid(), actor.SessionId, p.Id, actor.MovementEpoch, target.Id, power, _calendar.Step + 1);
            _levels[level.Id] = next with { Orbs = next.Orbs.Add(orb.Id, orb) };
            Broadcast(Emit(new ProjectileSpawned(level.Id, orb, next.Version)));
        }
        else ResolveHit(next, p.Id, target, power);
        return Applied();
    }

    private void ResolveHit(DungeonLevel level, long playerId, MonsterState target, int power)
    {
        var monsters = level.Monsters;
        var defeated = ImmutableArray.CreateBuilder<Guid>();
        void Damage(MonsterState monster, int amount)
        {
            int hp = Math.Max(0, monster.Health - amount);
            Broadcast(Emit(new MonsterDamaged(level.Id, playerId, monster, hp, level.Version)));
            if (hp > 0)
            {
                monsters = monsters.SetItem(monster.Id, monster with { Health = hp });
                return;
            }
            monsters = monsters.Remove(monster.Id);
            defeated.Add(monster.Id);
            Broadcast(Emit(new MonsterDefeated(level.Id, playerId, monster.Id, level.Version)));
        }

        Damage(target, power);
        // A defeated puff emits one magical pulse. A secondary defeat cannot start another chain.
        if (target.Kind == MonsterKind.Puff && !monsters.ContainsKey(target.Id))
        {
            var affected = monsters.Values.Where(m => Math.Abs(m.Position.X - target.Position.X) <= 1
                && Math.Abs(m.Position.Y - target.Position.Y) <= 1).ToImmutableArray();
            Broadcast(Emit(new ExplosionResolved(level.Id, target.Id, affected.Select(m => m.Id).ToImmutableArray(), level.Version)));
            foreach (var m in affected) Damage(m, 4);
        }
        var next = level with { Monsters = monsters };
        _levels[level.Id] = next;
        if (defeated.Count == 0) return;
        var player = _players[playerId];
        long count = Math.Min(defeated.Count, long.MaxValue - player.Activity.Counter(PlayerStat.MonstersDefeated).Value);
        if (count > 0)
        {
            var change = PlanStat(player, PlayerStat.MonstersDefeated, count, "cave")!;
            _players[playerId] = player with { Activity = change.State };
            PublishActivity(change);
        }
        AwardSkill(playerId, SkillKind.Combat, 8 * defeated.Count, "cave");
        long bonus = Math.Min(defeated.Count, WalletState.Limit - _wallet.Balance(playerId, CurrencyKind.Voucher));
        if (bonus > 0 && _wallet.Plan(playerId, CurrencyKind.Voucher, bonus, out var wallet) == ErrorCode.None)
            CommitWallet(wallet, "cave");
        Broadcast(Emit(new PlayerCombatRewardGranted(level.Id, playerId, defeated.ToImmutable(), bonus, _wallet.Version)));
        RevealLadder(next);
    }

    private void RemoveOrb(DungeonLevel level, StarOrb orb, string reason, bool hit)
    {
        var next = level with { Version = level.Version + 1, Orbs = level.Orbs.Remove(orb.Id) };
        _levels[level.Id] = next;
        if (hit) Broadcast(Emit(new ProjectileHit(level.Id, orb.Id, orb.TargetId, next.Version)));
        Broadcast(Emit(new ProjectileRemoved(level.Id, orb.Id, reason, next.Version)));
        if (hit) ResolveHit(next, orb.PlayerId, next.Monsters[orb.TargetId], orb.Power);
    }

    private void CancelOrb(OnlinePlayer actor, string reason)
    {
        if (!IsLevel(actor.LocationId)) return;
        var level = _levels[_locations[actor.LocationId].InstanceId!.Value];
        var orb = level.Orbs.Values.FirstOrDefault(o => o.SessionId == actor.SessionId);
        if (orb != null) RemoveOrb(level, orb, reason, false);
    }

    private void AdvanceOrbs()
    {
        foreach (var floor in Levels())
        foreach (var orb in floor.Orbs.Values.Where(o => o.DueStep <= _calendar.Step))
        {
            var level = _levels[floor.Id];
            bool hit = TryPlayer(orb.SessionId, out var actor) && actor.PlayerId == orb.PlayerId
                && actor.LocationId == level.Room.Id && actor.MovementEpoch == orb.Epoch
                && level.Monsters.ContainsKey(orb.TargetId);
            RemoveOrb(level, orb, hit ? "hit" : "expired", hit);
        }
    }
}
