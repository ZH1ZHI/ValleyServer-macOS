using ValleyServer.Standalone;
using static FarmFixture;

static class EncounterTests
{
    public static async Task Competition()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var level = await EnterMine(e, a);
        await EnterMine(e, b);
        await Host(e.SpawnMonsterAsync(new(level.Id, 0, MonsterKind.Wisp, new(4, 3))));
        var monster = (await e.InspectAsync()).DungeonLevels.Single().Monsters.Values.Single();
        await Apply(e, new ActivateDungeonSwitch(a, level.Id, 1, 2, 0));
        await Apply(e, new ActivateDungeonSwitch(b, level.Id, 2, 2, 1));
        Require(!(await e.InspectAsync()).DungeonLevels.Single().Ladder, "monsters block exit");
        var spell = new PerformAttack(a, level.Id, 3, 2, monster.Id, Spell.Star, 0);
        await Apply(e, spell);
        await RejectWith(e, spell, ErrorCode.StaleEntity);
        await Apply(e, spell with { SessionId = b, ExpectedLevelVersion = 4 });
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        var view = await e.InspectAsync();
        var w = view.World;
        Require(view.DungeonLevels.Single() is { Ladder: true, Monsters.Count: 0, Orbs.Count: 0 }
            && w.Players.All(p => p.Vitals!.Stamina == 268) && w.Wallet.Vouchers.Values.Sum() == 1
            && w.Players.Sum(p => p.Skills[SkillKind.Combat].Experience) == 8
            && w.Players.Sum(p => p.Activity.Counter(PlayerStat.MonstersDefeated).Value) == 1, "one reward");
        var log = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Require(log.OfType<ProjectileSpawned>().Count() == 2 && log.OfType<ProjectileHit>().Count() == 1
            && log.OfType<ProjectileRemoved>().Count() == 2 && log.OfType<LadderRevealed>().Count() == 1, "second orb expires");
        InitialWorld.Validate(w);
    }

    public static async Task Contact()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var level = await EnterMine(e, a);
        await Host(e.SpawnMonsterAsync(new(level.Id, 0, MonsterKind.Wisp, new(1, 5))));
        var monster = (await e.InspectAsync()).DungeonLevels.Single().Monsters.Values.Single();
        await Host(e.UpdateMonsterAsync(new(level.Id, 1, monster.Id, new(4, 2))));
        var touch = new ResolveMonsterContact(level.Id, 2, monster.Id, a, 2, 0);
        await Host(e.ResolveMonsterContactAsync(touch));
        await Host(e.ResolveMonsterContactAsync(touch with { ExpectedVersion = 3, ExpectedVitalsVersion = 1 }), ErrorCode.InvalidPhase);
        var action = new PerformAttack(a, level.Id, 3, 2, monster.Id, Spell.Star, 1);
        await Apply(e, action);
        await Travel(e, a, "Town");
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        await Host(e.ResolveMonsterContactAsync(touch with { ExpectedVersion = 5, ExpectedVitalsVersion = 2 }), ErrorCode.StaleUpdate);
        var view = await e.InspectAsync();
        Require(view.World.Players[0].Vitals!.Health == 90 && view.DungeonLevels.Single().Monsters[monster.Id].Health == 6
            && view.DungeonLevels.Single().Orbs.IsEmpty, "old instance cannot affect new location");
    }

    public static async Task Pulse()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var level = await EnterMine(e, a);
        await Host(e.SpawnMonsterAsync(new(level.Id, 0, MonsterKind.Puff, new(4, 2))));
        await Host(e.SpawnMonsterAsync(new(level.Id, 1, MonsterKind.Puff, new(4, 3))));
        var target = (await e.InspectAsync()).DungeonLevels.Single().Monsters.First().Value;
        await Apply(e, new PerformAttack(a, level.Id, 2, 2, target.Id, Spell.Pulse, 0));
        var w = await Snapshot(e);
        Require(w.Wallet.Balance(1, CurrencyKind.Voucher) == 2 && w.Players[0].Activity.Counter(PlayerStat.MonstersDefeated).Value == 2
            && (await e.EventsAsync()).Count(x => x.Payload is ExplosionResolved) == 1, "bounded secondary effect");
        await Host(e.SpawnMonsterAsync(new(level.Id, 3, MonsterKind.Wisp, new(4, 3))));
        var other = (await e.InspectAsync()).DungeonLevels.Single().Monsters.Values.Single();
        await Host(e.ApplyDamageAsync(new(1, 95, 1, "fixture")));
        await Apply(e, new PerformAttack(a, level.Id, 4, 2, other.Id, Spell.Star, 2));
        await Host(e.ResolveMonsterContactAsync(new(level.Id, 5, other.Id, a, 2, 3)));
        var down = await e.InspectAsync();
        Require(down.DungeonLevels.Single().Orbs.IsEmpty && down.World.Players[0].Lost != null
            && down.World.Players[0].Passout?.Reason == PassoutReason.HealthDepleted, "pending cast cancelled on passout");
        InitialWorld.Validate(down.World);
        await Morning(e);
        Require((await e.InspectAsync()).DungeonLevels.IsEmpty, "daily cleanup after monster contact");
    }
}
