using ValleyServer.Standalone;
using static FarmFixture;

static class MineSiteTests
{
    private static WorldSnapshot Farm(int players = 2)
    {
        var start = InitialWorld.Create(playerCount: players);
        return start with
        {
            Locations = start.Locations.Add(new(MineSite.First.LocationId, 20, 20, false))
                .Add(new(MineSite.Second.LocationId, 35, 35, false))
        };
    }

    private static async Task<long> Enter(ServerEngine e, Guid session, MineSite site, int offset = 0)
    {
        await Travel(e, session, site.LocationId, (int)site.Target.X + offset, (int)site.Target.Y);
        return (await Actor(e, session)).MovementEpoch;
    }

    private static WorldSnapshot DeepFarm(int players = 2, int day = 1)
    {
        var farm = StandardBundles.WithDefinitions(InitialWorld.Create(new(1, 0, day, 600), players));
        return farm with { Locations = farm.Locations.AddRange(MineSite.Floors.Select(s =>
            new LocationDefinition(s.LocationId, s.Width, s.Height, false, Region: WeatherRegion.Town))) };
    }

    // A longer optional run uses real cooldowns and the file-backed store.
    // The UDP traversal checks routing separately, without pre-killing here.
    public static Task Expedition() => WithDisk(async store =>
    {
        const int count = 4;
        var initial = DeepFarm(count, day: 22);
        var actors = new Guid[count];
        var epochs = new long[count];
        var nextHit = new long[count];
        int swings = 0, defeated = 0, experience = 0;
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: initial))
        {
            for (int i = 0; i < count; i++) actors[i] = await JoinFarm(e, i + 1);
            foreach (var site in MineSite.Floors)
            {
                for (int i = 0; i < count; i++)
                {
                    await e.DrainOutboundAsync(actors[i]);
                    epochs[i] = await Enter(e, actors[i], site);
                    await Host(e.VisitMineFloorAsync(actors[i], epochs[i], site));
                }
                if (site.Enemy == null) continue;
                for (int hp = site.StartingHealth; hp > 0; hp--)
                {
                    int i = swings++ % count;
                    long wait = nextHit[i] - Environment.TickCount64;
                    if (wait > 0) await Task.Delay((int)wait + 10);
                    await Host(e.StrikeMineTargetAsync(actors[i], epochs[i], site));
                    nextHit[i] = Environment.TickCount64 + 455;
                }
                var world = await Snapshot(e);
                experience += site.Enemy.Experience;
                Require(site.Health(world) == 0 && world.Entities!.Drops.Length == ++defeated &&
                    world.Entities.Drops.Single(d => d.LocationId == site.LocationId).Item == site.Reward(22),
                    $"floor {site.Floor} reward");
            }
            await e.ShutdownAsync();
        }
        await using var reload = await ServerEngine.CreateAsync(store);
        var done = await Snapshot(reload);
        Require(defeated == 108 && done.Entities!.Drops.Length == 108 && done.Players.All(p => p.Mine.ShaftDepth == 120) &&
            done.Players.Sum(p => p.Skills[SkillKind.Combat].Experience) == experience &&
            done.Entities.Drops.Any(d => d.Item.DefinitionId == "seed-433") &&
            MineSite.Floors.All(s => s.Health(done) == 0), "expedition restore");
        InitialWorld.Validate(done);
        Console.WriteLine($"PASS four engine players, 120 floors, {swings} hits, {defeated} encounters and drops, {experience} combat XP and disk restore");
    });

    private static async Task<int> Equip(ServerEngine e, Guid p, long id)
    {
        long epoch = (await Actor(e, p)).MovementEpoch;
        await Host(e.IssuePickaxeAsync(p, epoch, 12));
        Require((await e.IssuePickaxeAsync(p, epoch, 12)).Kind == ResultKind.NoChange, "second starter pickaxe");
        var bag = Backpack(await Snapshot(e), id);
        int slot = bag.Slots.IndexOf(bag.Slots.Single(x => x?.DefinitionId == "pickaxe"));
        await Apply(e, new SelectActiveItem(p, slot, bag.Version));
        return slot;
    }

    public static async Task Mining()
    {
        var initial = DeepFarm();
        foreach (var (level, ore) in new[] { (4, "ore"), (44, "cc-380"), (92, "cc-384"), (119, "cc-386") })
        {
            var floor = MineSite.Floors[level - 1];
            var first = floor.Veins.Single(v => v.Reward.DefinitionId == ore);
            var coal = floor.Veins.Single(v => v.Reward.DefinitionId == "cc-382");
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: initial);
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Host(e.IssuePickaxeAsync(a, (await Actor(e, a)).MovementEpoch, 12), ErrorCode.InvalidLocation);
            long left = await Enter(e, a, floor);
            long right = await Enter(e, b, floor);
            await Host(e.BreakVeinAsync(a, left, floor, first.Tile, 1), ErrorCode.InvalidTool);
            await Equip(e, a, 1);
            await Equip(e, b, 2);
            await Host(e.BreakVeinAsync(a, left - 1, floor, first.Tile, 1), ErrorCode.StaleUpdate);
            await Host(e.BreakVeinAsync(a, left, floor, first.Tile, 2), ErrorCode.StaleEntity);
            await Host(e.BreakVeinAsync(a, left, floor, floor.Target, 1), ErrorCode.InvalidResource);
            await Walk(e, a, new(1, 1));
            await Host(e.BreakVeinAsync(a, left, floor, first.Tile, 1), ErrorCode.OutOfReach);
            await Walk(e, a, floor.Target);
            var race = await Task.WhenAll(e.BreakVeinAsync(a, left, floor, first.Tile, 1),
                e.BreakVeinAsync(b, right, floor, first.Tile, 1));
            var after = await Snapshot(e);
            Require(race.Count(h => h.Kind == ResultKind.Applied) == 1 &&
                after.Players.Sum(p => p.Skills[SkillKind.Mining].Experience) == first.Experience &&
                after.Players.Sum(p => p.Vitals!.Stamina) == initial.Players.Sum(p => p.Vitals!.Stamina) - 2,
                "duplicate claim or incorrect mining cost");
            var gem = after.Entities!.Drops.Single();
            Require(gem.Item == first.Reward && gem.Position == first.Tile &&
                (await e.GetActiveMapsAsync(b, 2))!.Forage.Count(x => x.Vein != null) == 1,
                "wrong shared ore drop");
            InitialWorld.Validate(after);
            await using var reopened = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = after });
            var q = await JoinFarm(reopened, 2);
            var epoch = (await Actor(reopened, q)).MovementEpoch;
            await Host(reopened.BreakVeinAsync(q, epoch, floor, first.Tile, 1), ErrorCode.StaleEntity);
            Require(await reopened.PickUpStackAsync(q, gem.Id, gem.Version, 12), "collect ore after restart");
            await Host(reopened.BreakVeinAsync(q, epoch, floor, coal.Tile, 1));
            var done = await Snapshot(reopened);
            Require(done.Entities!.Drops.Single().Item == coal.Reward &&
                !(await reopened.GetActiveMapsAsync(q, 2))!.Forage.Any(x => x.Vein != null), "coal or ore duplicated");
            await Morning(reopened);
            await Enter(reopened, q, floor);
            Require((await reopened.GetActiveMapsAsync(q, 2))!.Forage.Count(x => x.Vein != null) == 2,
                "veins failed to respawn");
        }
    }

    public static async Task Sword()
    {
        var initial = DeepFarm();
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new() { MaxWorldDrops = 1 }, initial);
        var p = await JoinFarm(e);
        await Host(e.IssueSwordAsync(p, (await Actor(e, p)).MovementEpoch, 12), ErrorCode.InvalidLocation);
        await Apply(e, new DropItems(p, 0, 1, 0));
        var blocked = (await Snapshot(e)).Entities!.Drops.Single();
        var site = MineSite.First;
        var epoch = await Enter(e, p, site);
        await Host(e.IssueSwordAsync(p, epoch, 1), ErrorCode.InventoryFull);
        await Host(e.IssueSwordAsync(p, epoch, 12));
        await Host(e.IssuePickaxeAsync(p, epoch, 12));
        var bag = Backpack(await Snapshot(e));
        var sword = bag.Slots.Single(x => x?.DefinitionId == "rusty-sword");
        Require(sword?.Instance != null && bag.Slots.Count(x => x?.DefinitionId == "pickaxe") == 1,
            "starter tool conflict");
        await Host(e.StrikeMineTargetAsync(p, epoch, site, "rusty-sword"), ErrorCode.InvalidTool);
        await Apply(e, new SelectActiveItem(p, bag.Slots.IndexOf(sword), bag.Version));
        await Host(e.StrikeMineTargetAsync(p, epoch, site, "tool"), ErrorCode.InvalidTool);
        await Host(e.StrikeMineTargetAsync(p, epoch, site, "rusty-sword"), ErrorCode.CapacityExceeded);
        Require(site.Health(await Snapshot(e)) == site.StartingHealth, "blocked sword kill consumed target");
        await Host(e.CleanupDropAsync(new(blocked.Id, blocked.Version)));
        await Host(e.StrikeMineTargetAsync(p, epoch, site, "rusty-sword"));
        var next = MineSite.Floors[2];
        long nextEpoch = await Enter(e, p, next);
        await Host(e.StrikeMineTargetAsync(p, nextEpoch, next, "rusty-sword"), ErrorCode.InvalidPhase);
        await Enter(e, p, site);
        var won = await Snapshot(e);
        Require(site.Health(won) == 0 && won.Entities!.Drops.Single().Item == site.Reward(1), "starter sword reward");
        InitialWorld.Validate(won);
        await using var reopened = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = won });
        var q = await JoinFarm(reopened);
        epoch = (await Actor(reopened, q)).MovementEpoch;
        Require((await reopened.IssueSwordAsync(q, epoch, 12)).Kind == ResultKind.NoChange, "duplicate after load");
        await Host(reopened.StrikeMineTargetAsync(q, epoch, site, "rusty-sword"), ErrorCode.StaleEntity);
        var current = Backpack(await Snapshot(reopened));
        await Apply(reopened, new DropItems(q, current.Slots.IndexOf(sword), 1, current.Version));
        Require((await reopened.IssueSwordAsync(q, epoch, 12)).Kind == ResultKind.NoChange, "lost sword duplicable");
    }

    public static async Task OreToBar()
    {
        var initial = DeepFarm();
        var first = MineSite.Floors[3];
        string key = "mine.rock." + first.LocationId;
        foreach (var bad in new[] { "1/0", "1/4", "2/2", "0/1", "1//1" })
            Invalid(initial with { Revision = 1, TeamFlags = initial.TeamFlags.Add(key, new(bad, 1, "mine:vein")) });
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new() { MaxWorldDrops = 1 }, initial);
        var p = await JoinFarm(e);
        await Grant(e, 11, "stone", 20); // plus five starter stones
        await Enter(e, p, first);
        await Equip(e, p, 1);
        int mined = 0;
        foreach (var floor in MineSite.Floors.Where(s => s.Floor < 40 && !s.Veins.IsEmpty))
        {
            var epoch = await Enter(e, p, floor);
            var ore = floor.Veins.Single(v => v.Reward.DefinitionId == "ore");
            var fuel = floor.Veins.Single(v => v.Reward.DefinitionId == "cc-382");
            await Host(e.BreakVeinAsync(p, epoch, floor, ore.Tile, 1));
            mined += ore.Reward.Quantity;
            var before = await Snapshot(e);
            var drop = before.Entities!.Drops.Single();
            if (floor == first)
            {
                await Host(e.BreakVeinAsync(p, epoch, floor, fuel.Tile, 1), ErrorCode.CapacityExceeded);
                var after = await Snapshot(e);
                Require(after.Revision == before.Revision && after.TeamFlags[key].Value == "1/1" &&
                    after.Players[0].Vitals == before.Players[0].Vitals &&
                    after.Players[0].Skills[SkillKind.Mining] == before.Players[0].Skills[SkillKind.Mining],
                    "full drop pool consumed coal, stamina or XP");
            }
            Require(await e.PickUpStackAsync(p, drop.Id, drop.Version, 12), "copper pickup");
            if (floor == first)
            {
                await Host(e.BreakVeinAsync(p, epoch, floor, fuel.Tile, 1));
                drop = (await Snapshot(e)).Entities!.Drops.Single();
                Require(await e.PickUpStackAsync(p, drop.Id, drop.Version, 12), "fuel pickup");
            }
            if (mined >= 25) break;
        }

        await Travel(e, p, "Farm", 1, 1);
        var bag = Backpack(await Snapshot(e));
        Require(mined >= 25 && bag.Slots.Single(x => x?.DefinitionId == "ore")!.Quantity == mined, "missing copper");
        await Apply(e, new CraftItem(p, "furnace", 1, bag.Version));
        bag = Backpack(await Snapshot(e));
        int slot = bag.Slots.IndexOf(new ItemStack("furnace", 1));
        await Apply(e, new PlaceObject(p, slot, new(2, 1), bag.Version));
        var placed = await Snapshot(e);
        var machine = placed.Entities!.Objects.Single();
        bag = Backpack(placed);
        slot = bag.Slots.IndexOf(new ItemStack("ore", mined - 20));
        await Apply(e, new InsertMachineInput(p, machine.Id, slot, bag.Version, machine.Version));
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        var hot = await Snapshot(e);
        machine = hot.Entities!.Objects.Single();
        await Apply(e, new CollectMachineOutput(p, machine.Id, 11, Backpack(hot).Version,
            machine.Version, machine.Machine!.Batch!.Id));
        var done = await Snapshot(e);
        bag = Backpack(done);
        Require(bag.Slots[11] == new ItemStack("cc-334", 1) &&
            !bag.Slots.Any(x => x?.DefinitionId is "stone" or "cc-382") &&
            bag.Slots.Sum(x => x?.DefinitionId == "ore" ? x.Quantity : 0) == mined - 25 && done.Entities!.Drops.IsEmpty,
            "smelting ledger did not settle");
        InitialWorld.Validate(done);
    }

    public static async Task Enemies()
    {
        var initial = DeepFarm();
        var combat = MineSite.Floors.Where(f => !f.RestFloor).ToArray();
        Require(combat.Length == 108 && combat.Select(s => s.Enemy!.Name).Distinct().Count() >= 10 &&
            combat.All(s => s.StartingHealth > 0) && MineSite.Floors.Where(s => s.RestFloor).All(s => s.Enemy == null),
            "enemy distribution");
        Require(combat.Where(s => s.Floor is >= 41 and < 80).Any(s =>
            Enumerable.Range(1, 40).Any(day => s.Reward(day).DefinitionId == "seed-433")), "no coffee drop");
        var drops = new HashSet<string>();
        foreach (var group in combat.GroupBy(s => s.Enemy!.Name))
        {
            var site = group.Last();
            var enemy = site.Enemy!;
            string key = "mine.target." + site.LocationId;
            var template = initial with { Revision = 1, TeamFlags = initial.TeamFlags.Add(key,
                new("1/1", 1, "mine:encounter")) };
            if (site.StartingHealth == 1) template = initial;
            Invalid(template with { Revision = 1, TeamFlags = initial.TeamFlags.SetItem(key,
                new($"1/{site.StartingHealth}", 1, "mine:encounter")) });
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: template);
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            long epoch = await Enter(e, a, site);
            long other = await Enter(e, b, site);
            await Host(e.TouchMineTargetAsync(a, epoch, site));
            Require((await Snapshot(e)).Players[0].Vitals!.Health == initial.Players[0].Vitals!.Health - enemy.Damage,
                $"contact {enemy.Name}");
            var hit = await Task.WhenAll(e.StrikeMineTargetAsync(a, epoch, site), e.StrikeMineTargetAsync(b, other, site));
            var done = await Snapshot(e);
            var item = done.Entities!.Drops.Single();
            Require(hit.Count(h => h.Kind == ResultKind.Applied) == 1 && done.Players.Sum(p =>
                p.Skills[SkillKind.Combat].Experience) == enemy.Experience && site.Health(done) == 0 &&
                item.Item == site.Reward(1), "extra loot or experience " + enemy.Name);
            drops.Add(item.Item.DefinitionId);
            InitialWorld.Validate(done);
            await using var restored = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = done });
            var q = await JoinFarm(restored, 2);
            var restoredActor = await Actor(restored, q);
            await Host(restored.StrikeMineTargetAsync(q, restoredActor.MovementEpoch, site), ErrorCode.StaleEntity);
            Require(await restored.PickUpStackAsync(q, item.Id, item.Version, 12) &&
                !await restored.PickUpStackAsync(q, item.Id, item.Version, 12), "duplicated mine loot after reload");
            await Morning(restored);
            Require(site.Health(await Snapshot(restored)) == site.StartingHealth, $"respawn {enemy.Name}");
        }
        Require(new[] { "cc-766", "cc-767", "cc-768", "cc-769", "cc-881", "cc-382" }.All(drops.Contains),
            "missing monster materials");
    }

    public static async Task DeepMines()
    {
        var store = new MemoryStore();
        Require(MineSite.Floors.Length == 120 && MineSite.At("UndergroundMine0") == null &&
            MineSite.At("UndergroundMine121") == null && MineSite.At("UndergroundMine05") == null, "bad shaft ID");
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: DeepFarm()))
        {
            var p = await JoinFarm(e);
            foreach (var site in MineSite.Floors)
            {
                await e.DrainOutboundAsync(p);
                long epoch = await Enter(e, p, site);
                await Host(e.VisitMineFloorAsync(p, epoch, site));
                var active = await e.GetActiveMapsAsync(p, 1);
                Require(active!.State.DeepestMineFloor == site.Floor &&
                    active.State.MineTargetHealth == site.StartingHealth &&
                    (await e.VisitMineFloorAsync(p, epoch, site)).Kind == ResultKind.NoChange, "depth " + site.Floor);
                if (site.RestFloor)
                    await Host(e.StrikeMineTargetAsync(p, epoch, site), ErrorCode.StaleEntity);
            }
            var saved = await Snapshot(e);
            Require(saved.Players[0].Mine.ShaftDepth == 120 && saved.Players[0].Mine.Deepest <= 2 &&
                saved.Players[1].Mine.ShaftDepth == 0 && !saved.Dungeon.Bridge, "mixed generated and LAN mine progress");
            InitialWorld.Validate(saved);
            var owner = saved.Players[0];
            Invalid(saved with { Players = saved.Players.SetItem(0, owner with { Mine = owner.Mine with { ShaftDepth = 121 } }) });
            await Host(e.SetWorldFlagAsync(new(FlagTarget.Team, "mine.target.UndergroundMine101", "1/0", 0, "fixture")),
                ErrorCode.AccessDenied);
            await e.ShutdownAsync();
        }
        await using var loaded = await ServerEngine.CreateAsync(store);
        var session = await JoinFarm(loaded);
        Require((await loaded.GetActiveMapsAsync(session, 1))!.State.DeepestMineFloor == 120, "depth on resume");
        await Travel(loaded, session, "Town", 4, 4);
        await RejectWith(loaded, new EnterDungeonLevel(session, 4, 1, (await Actor(loaded, session)).MovementEpoch),
            ErrorCode.MissingPrerequisite);
    }

    public static async Task Contact()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Farm());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var site = MineSite.First;
        await Host(e.TouchMineTargetAsync(Guid.Empty, 0, site), ErrorCode.InvalidSession);
        await Host(e.StrikeMineTargetAsync(a, 0, site), ErrorCode.InvalidLocation);
        long far = await Enter(e, a, site, 3);
        await Host(e.StrikeMineTargetAsync(a, far, site), ErrorCode.OutOfReach);
        long epoch = await Enter(e, a, site, 2);
        await Host(e.TouchMineTargetAsync(a, epoch, site), ErrorCode.OutOfReach);
        await Host(e.StrikeMineTargetAsync(a, far, site), ErrorCode.StaleUpdate);
        await Host(e.StrikeMineTargetAsync(a, epoch, site with { Target = new(1, 1) }), ErrorCode.InvalidLocation);
        epoch = await Enter(e, a, site, 1);
        long other = await Enter(e, b, site);
        await Host(e.TouchMineTargetAsync(a, epoch, site));
        await Host(e.TouchMineTargetAsync(a, epoch, site), ErrorCode.InvalidPhase);
        await Host(e.TouchMineTargetAsync(b, other, site));
        var w = await Snapshot(e);
        Require(w.Players.All(p => p.Vitals!.Health == 99), "contact cooldown must be per player");
        Require((await e.GetActiveMapsAsync(a, 1))!.State.Health == 99, "scene health not refreshed");
        await Host(e.StrikeMineTargetAsync(a, epoch, site));
        await Host(e.StrikeMineTargetAsync(a, epoch, site), ErrorCode.InvalidPhase);
        Require((await e.GetActiveMapsAsync(b, 2))!.State.MineTargetHealth == 1, "second viewer missed a strike");
        await Host(e.StrikeMineTargetAsync(b, other, site));
        await Host(e.TouchMineTargetAsync(b, other, site), ErrorCode.StaleEntity);
        await Host(e.StrikeMineTargetAsync(a, epoch, site), ErrorCode.StaleEntity);
        var done = await Snapshot(e);
        Require(site.Health(done) == 0 && MineSite.Second.Health(done) == 2, "cross-floor damage");
        await Travel(e, a, "Town");
        Require((await e.GetActiveMapsAsync(a, 1))!.State.MineTargetHealth == null, "mine state outside a floor");
        InitialWorld.Validate(await Snapshot(e));
        var entry = done.TeamFlags.Single();
        Invalid(done with { TeamFlags = done.TeamFlags.SetItem(entry.Key, entry.Value with { Value = "1/-1" }) });
        Invalid(done with { TeamFlags = done.TeamFlags.SetItem(entry.Key, entry.Value with { Value = "2/1" }) });
        await Host(e.ClearWorldFlagAsync(new(FlagTarget.Team, entry.Key, entry.Value.Version, "fixture")),
            ErrorCode.AccessDenied);
        await Host(e.SetWorldFlagAsync(new(FlagTarget.Team, entry.Key, "1/1", entry.Value.Version, "fixture")),
            ErrorCode.AccessDenied);
    }

    public static async Task Resume()
    {
        var store = new MemoryStore();
        var site = MineSite.First;
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Farm()))
        {
            var a = await JoinFarm(e);
            long epoch = await Enter(e, a, site, 1);
            await Host(e.ApplyDamageAsync(new(1, 98, 0, "fixture")));
            await Host(e.TouchMineTargetAsync(a, epoch, site));
            await Host(e.StrikeMineTargetAsync(a, epoch, site));
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var session = await JoinFarm(restored);
        var actor = await Actor(restored, session);
        var maps = await restored.GetActiveMapsAsync(session, 1);
        Require(maps!.State is { Health: 1, MineTargetHealth: 1 } && actor.LocationId == site.LocationId,
            "same-day restart lost the active floor or health");
        await Host(restored.TouchMineTargetAsync(session, actor.MovementEpoch, site));
        Require((await Actor(restored, session)).LocationId == "Cabin", "last HP must trigger rescue");
        await Travel(restored, session, "Town");
        await Morning(restored);
        Require(site.Health(await Snapshot(restored)) == 2, "new day must restore the target");
    }

    public static async Task Pursuit()
    {
        var site = MineSite.First;
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: DeepFarm(3));
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var c = await JoinFarm(e, 3);
        var epoch = await Enter(e, a, site);
        await Travel(e, b, site.LocationId, 10, 4);
        long other = (await Actor(e, b)).MovementEpoch;
        async Task Step(int ms) => await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(ms)));
        for (int i = 1; i <= 3; i++)
            await Apply(e, new ApplyPlayerMovement(a, new(10 - i, 6), 3, i, epoch));
        await Step(100);
        await Host(e.TouchMineTargetAsync(a, epoch, site), ErrorCode.OutOfReach);
        await Step(2400); // no unbounded catch-up when a tick stalls
        await Host(e.TouchMineTargetAsync(a, epoch, site), ErrorCode.OutOfReach);
        await Step(900);
        await Step(900);
        await Host(e.TouchMineTargetAsync(a, epoch, site));
        await Host(e.TouchMineTargetAsync(b, other, site), ErrorCode.OutOfReach);
        await Host(e.StrikeMineTargetAsync(a, epoch, site));
        long last = await Enter(e, c, site);
        Require((await e.GetActiveMapsAsync(c, 3))!.State is { MineTargetHealth: 1, MineTargetPosition: { X: 7, Y: 6 } },
            "late join lost the moving enemy or its health");
        await Host(e.StrikeMineTargetAsync(c, last, site), ErrorCode.OutOfReach);
        await Apply(e, new ApplyPlayerMovement(c, new(7, 6), 1, 1, last));
        await Host(e.StrikeMineTargetAsync(c, last, site));
        await Step(900);
        var world = await Snapshot(e);
        Require(site.Health(world) == 0 && world.Entities!.Drops.Single().Position == new Position(7, 6) &&
            world.Players[1].Vitals!.Health == 100, "moving enemy lost or duplicated its drop, or hit a protected arrival");
        Require((await e.GetActiveMapsAsync(a, 1))!.State.MineTargetPosition == null, "dead enemy still has a target tile");
        InitialWorld.Validate(world);
    }

    public static async Task Trail()
    {
        var site = MineSite.First;
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: DeepFarm());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        var ea = await Enter(e, a, site);
        var eb = await Enter(e, b, site);
        async Task At(Position target)
        {
            await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromMilliseconds(800)));
            Require((await e.GetActiveMapsAsync(a, 1))!.State.MineTargetPosition == target, "pursuit expected " + target);
        }
        await Apply(e, new ApplyPlayerMovement(a, new(7, 6), 3, 1, ea));
        await Apply(e, new ApplyPlayerMovement(b, site.Ladder, 3, 1, eb));
        await At(site.Target); // don't cross an unknown gap or block the ladder
        await Apply(e, new ApplyPlayerMovement(a, new(9, 6), 3, 2, ea));
        await Apply(e, new ApplyPlayerMovement(b, new(10, 5), 3, 2, eb));
        await At(new(9, 6)); // both one step away, pick P1
        await Host(e.StrikeMineTargetAsync(a, ea, site));
        await Travel(e, b, "Town");
        await Travel(e, a, "Town");
        await Enter(e, a, site, -1);
        await At(site.Target);
        Require(site.Health(await Snapshot(e)) == 1, "reset pursuit must preserve damage");
        await Travel(e, a, "Town");
        await Morning(e);
        Require(site.Health(await Snapshot(e)) == site.StartingHealth, "damaged enemy failed to reset at dawn");
    }

    public static async Task Rescue()
    {
        foreach (var (mode, balance, left) in new[] { (WalletMode.Shared, 1050, 950),
            (WalletMode.Separate, 127, 115), (WalletMode.Shared, 0, 0) })
        {
            var store = new MemoryStore();
            var site = MineSite.Floors.Single(s => s.Floor == 82);
            var farm = DeepFarm();
            await using (var e = await ServerEngine.CreateAsync(store, initialWorld: farm))
            {
                if (mode == WalletMode.Separate) await Host(e.SetWalletModeAsync(new(mode, farm.Wallet.Version)));
                var a = await JoinFarm(e);
                var b = await JoinFarm(e, 2);
                if (balance > 0) await Credit(e, balance);
                if (mode == WalletMode.Separate) await Credit(e, 77, 2);
                var epoch = await Enter(e, a, site);
                var other = await Enter(e, b, site, 1);
                await Host(e.ApplyDamageAsync(new(1, 96, 0, "fixture")));
                await e.DrainOutboundAsync(a);
                var before = await Snapshot(e);
                var hits = await Task.WhenAll(e.TouchMineTargetAsync(a, epoch, site), e.TouchMineTargetAsync(a, epoch, site));
                var snap = await Snapshot(e);
                var home = snap.Players[0];
                var who = await Actor(e, a);
                Require(hits.Count(h => h.Kind == ResultKind.Applied) == 1 &&
                    who.LocationId == home.HomeLocationId && who.Position == home.BedPosition && who.MovementEpoch > epoch &&
                    home is { Vitals.Health: 1, Passout: null }, "one lethal collision must recover only the victim at home");
                Require(snap.Revision == before.Revision + 1 && snap.Wallet.Balance(1) == left &&
                    snap.Wallet.Balance(2) == (mode == WalletMode.Shared ? left : 77) &&
                    snap.Calendar == before.Calendar && (await Actor(e,b)).MovementEpoch == other &&
                    site.Health(snap) == site.StartingHealth, "rescue must not advance time, debit twice or disturb a teammate");
                var events = (await e.DrainOutboundAsync(a)).Select(x => x.Payload).OfType<EventUpdate>()
                    .Select(x => x.Event.Payload).ToList();
                var incident = events.OfType<PlayerPassedOut>().Single().Incident;
                Require(incident.Reason == PassoutReason.HealthDepleted && incident.LocationId == site.LocationId &&
                    events.OfType<PlayerRescued>().Single().Incident == incident &&
                    events.OfType<PlayerLossesApplied>().Count() == (balance == 0 ? 0 : 1), "one matching rescue receipt");
                await Host(e.RescuePlayerAsync(new(1, incident.Id)), ErrorCode.StaleEntity);
                Require((await e.StrikeMineTargetAsync(a, epoch, site)).Kind == ResultKind.Rejected, "old swing after rescue");
                InitialWorld.Validate(snap);
                await e.ShutdownAsync();
            }
            await using var reopened = await ServerEngine.CreateAsync(store);
            var returning = await JoinFarm(reopened);
            var saved = await Snapshot(reopened);
            Require((await Actor(reopened, returning)).LocationId == saved.Players[0].HomeLocationId &&
                saved.Wallet.Balance(1) == left && saved.Players[0].Vitals!.Health == 1, "restart replayed a rescue");
        }
    }

    public static Task Rewards() => WithDisk(async store =>
    {
        var site = MineSite.First;
        WorldDropState drop;
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Farm(3)))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            var c = await JoinFarm(e, 3);
            long first = await Enter(e, a, site);
            long second = await Enter(e, b, site, 1);
            long third = await Enter(e, c, site, -1);
            await Host(e.StrikeMineTargetAsync(a, first, site));
            var results = await Task.WhenAll(e.StrikeMineTargetAsync(b, second, site), e.StrikeMineTargetAsync(c, third, site));
            Require(results.Count(r => r.Kind == ResultKind.Applied) == 1 &&
                results.Count(r => r.Error == ErrorCode.StaleEntity) == 1, "two final hits must have a single winner");
            var world = await Snapshot(e);
            drop = world.Entities!.Drops.Single();
            long winner = results[0].Kind == ResultKind.Applied ? 2 : 3;
            Require(site.Health(world) == 0 && drop.DroppedByPlayerId == winner && drop.LocationId == site.LocationId &&
                drop.Item == new ItemStack("ore", 1) && drop.Position == site.Target, "defeat did not spawn one shared drop");
            Require(world.Players.Single(p => p.Id == winner).Skills[SkillKind.Combat].Experience == 5 &&
                world.Players.Sum(p => p.Skills[SkillKind.Combat].Experience) == 5 &&
                world.Players.Sum(p => p.Activity.Counter(PlayerStat.MonstersDefeated).Value) == 1, "wrong experience owner");
            Require((await e.GetActiveMapsAsync(a, 1))!.Drops.Single() == drop &&
                (await e.GetActiveMapsAsync(b, 2))!.Drops.Single() == drop, "viewers saw different drops");
            await e.ShutdownAsync();
        }
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            var world = await Snapshot(e);
            Require(world.Entities!.Drops.Single() == drop && site.Health(world) == 0, "restart respawned target or lost drop");
            await Host(e.StrikeMineTargetAsync(b, (await Actor(e, b)).MovementEpoch, site), ErrorCode.StaleEntity);
            var picks = await Task.WhenAll(e.PickUpStackAsync(a, drop.Id, drop.Version, 12),
                e.PickUpStackAsync(b, drop.Id, drop.Version, 12));
            Require(picks.Count(ok => ok) == 1, "a shared drop can have only one recipient");
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var player = await JoinFarm(restored);
        Require(!await restored.PickUpStackAsync(player, drop.Id, drop.Version, 12), "duplicate pickup after restart");
        var after = await Snapshot(restored);
        Require(after.Entities!.Drops.IsEmpty && after.Entities.Inventories.Sum(bag => bag.Slots
            .Where(x => x?.DefinitionId == "ore").Sum(x => x!.Quantity)) == 1 &&
            after.Players.Sum(p => p.Skills[SkillKind.Combat].Experience) == 5, "duplicate kill or ore");
        InitialWorld.Validate(after);
    });

    public static async Task Progress()
    {
        var store = new MemoryStore();
        var floor = MineSite.Second;
        await using (var e = await ServerEngine.CreateAsync(store, new() { MaxWorldDrops = 1 }, Farm()))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Apply(e, new DropItems(a, 0, 1, 0));
            var blocked = (await Snapshot(e)).Entities!.Drops.Single();
            long old = await Enter(e, a, MineSite.First);
            await Host(e.VisitMineFloorAsync(a, old, MineSite.First));
            await Host(e.VisitMineFloorAsync(a, old, floor), ErrorCode.InvalidLocation);
            long epoch = await Enter(e, a, floor);
            long second = await Enter(e, b, floor);
            await Host(e.VisitMineFloorAsync(a, old, floor), ErrorCode.StaleUpdate);
            await Host(e.VisitMineFloorAsync(a, epoch, floor));
            Require((await e.VisitMineFloorAsync(a, epoch, floor)).Kind == ResultKind.NoChange, "repeat floor progress");
            await Host(e.StrikeMineTargetAsync(a, epoch, floor));
            var before = await Snapshot(e);
            await Host(e.StrikeMineTargetAsync(b, second, floor), ErrorCode.CapacityExceeded);
            var after = await Snapshot(e);
            Require(before.Revision == after.Revision && floor.Health(after) == 1 &&
                after.Players.Sum(p => p.Skills[SkillKind.Combat].Experience) == 0, "failed drop changed state");
            await Host(e.CleanupDropAsync(new(blocked.Id, blocked.Version)));
            await Host(e.StrikeMineTargetAsync(b, second, floor));
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var session = await JoinFarm(restored);
        var firstEpoch = await Enter(restored, session, MineSite.First);
        Require((await restored.VisitMineFloorAsync(session, firstEpoch, MineSite.First)).Kind == ResultKind.NoChange &&
            (await restored.GetActiveMapsAsync(session, 1))!.State.DeepestMineFloor == 2 &&
            (await restored.GetPrivatePlayerStateAsync(session, 1))!.DeepestMineFloor == 2, "revisiting floor downgraded progress");
        var w = await Snapshot(restored);
        Require(w.Players[0].Mine.Deepest == 2 && w.Players[0].Skills[SkillKind.Mining].Experience == 10 &&
            w.Players[1].Mine.Deepest == 0 && w.Players[1].Skills[SkillKind.Combat].Experience == 5 &&
            w.Entities!.Drops.Single().LocationId == floor.LocationId, "incorrect per-player progress");
        InitialWorld.Validate(w);
    }
}
