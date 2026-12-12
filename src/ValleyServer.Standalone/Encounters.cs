using System.Collections.Immutable;

namespace ValleyServer.Standalone;

// Synthetic creatures and magic. No client-supplied health, damage or loot values.
public enum MonsterKind { Wisp, Puff }
public enum Spell { Pulse, Star }
public sealed record MonsterState(Guid Id, MonsterKind Kind, Position Position, int Health, long LastContactStep = -1);
public sealed record StarOrb(Guid Id, Guid SessionId, long PlayerId, long Epoch, Guid TargetId, int Power, long DueStep);

public sealed record SpawnMonster(Guid LevelId, long ExpectedVersion, MonsterKind Kind, Position Position);
public sealed record UpdateMonster(Guid LevelId, long ExpectedVersion, Guid MonsterId, Position Position);
public sealed record ResolveMonsterContact(Guid LevelId, long ExpectedVersion, Guid MonsterId,
    Guid SessionId, long ExpectedMovementEpoch, long ExpectedVitalsVersion);
public sealed record PerformAttack(Guid SessionId, Guid LevelId, long ExpectedLevelVersion, long ExpectedMovementEpoch,
    Guid MonsterId, Spell Spell, long ExpectedVitalsVersion)
    : DungeonCommand(SessionId, LevelId, ExpectedLevelVersion, ExpectedMovementEpoch);

public sealed record AttackResolved(long PlayerId, Guid LevelId, Guid MonsterId, Spell Spell, int Power, long Version) : ServerEvent;
public sealed record ProjectileSpawned(Guid LevelId, StarOrb Orb, long Version) : ServerEvent;
public sealed record ProjectileHit(Guid LevelId, Guid OrbId, Guid MonsterId, long Version) : ServerEvent;
public sealed record ProjectileRemoved(Guid LevelId, Guid OrbId, string Reason, long Version) : ServerEvent;
public sealed record MonsterSpawned(Guid LevelId, MonsterState Monster, long Version) : ServerEvent;
public sealed record MonsterStateChanged(Guid LevelId, MonsterState Before, MonsterState After, long Version) : ServerEvent;
public sealed record MonsterDamaged(Guid LevelId, long PlayerId, MonsterState Before, int HealthAfter, long Version) : ServerEvent;
public sealed record MonsterDefeated(Guid LevelId, long PlayerId, Guid MonsterId, long Version) : ServerEvent;
public sealed record ExplosionResolved(Guid LevelId, Guid SourceId, ImmutableArray<Guid> Affected, long Version) : ServerEvent;
public sealed record PlayerCombatRewardGranted(Guid LevelId, long PlayerId, ImmutableArray<Guid> Defeated, long Vouchers,
    long WalletVersion) : ServerEvent;
