using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Standalone;

static class ProfessionTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    private const SkillKind Farming = SkillKind.Farming;

    public static async Task Gates()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var basic = new ChooseProfession(a, Farming, "grower", 0);
        var advanced = new ChooseProfession(a, Farming, "horticulturist", 1);
        await e.GrantSkillExperienceAsync(new(1, Farming, 2149, 0, "test"));
        Check((await e.ExecuteAsync(basic)).Error == ErrorCode.SkillLevelTooLow, "below five");
        await e.GrantSkillExperienceAsync(new(1, Farming, 1, 1, "test"));
        Check((await e.ExecuteAsync(basic)).Kind == ResultKind.Applied, "exactly five");
        Check((await e.ExecuteAsync(advanced)).Error == ErrorCode.SkillLevelTooLow, "below ten");
        await e.GrantSkillExperienceAsync(new(1, Farming, 12850, 2, "test"));
        var before = (await e.InspectAsync()).World;
        await e.DrainOutboundAsync(a);
        Check((await e.ExecuteAsync(advanced with { ProfessionId = "shepherd" })).Error == ErrorCode.MissingPrerequisite, "wrong branch");
        Check((await e.ExecuteAsync(advanced with { ProfessionId = "miner" })).Error == ErrorCode.InvalidProfession, "wrong skill");
        Check((await e.ExecuteAsync(advanced with { ProfessionId = "herder" })).Error == ErrorCode.ProfessionAlreadyChosen, "exclusive root");
        Check((await e.ExecuteAsync(basic with { ExpectedVersion = 1 })).Kind == ResultKind.NoChange, "same choice");
        Check((await e.DrainOutboundAsync(a)).IsEmpty && (await e.InspectAsync()).World.Revision == before.Revision, "no mutation");
        Check((await e.ExecuteAsync(advanced)).Kind == ResultKind.Applied, "exactly ten");
        Check((await e.ExecuteAsync(advanced with { ProfessionId = "seed-keeper", ExpectedVersion = 2 })).Error
            == ErrorCode.ProfessionAlreadyChosen, "exclusive leaf");
        Check((await e.InspectAsync()).World.Players[0].Skills[Farming] == new SkillProgress(15000, 10, 3), "independent XP version");
    }

    public static async Task Catalog()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        Check(Professions.All.Select(d => d.Id).Distinct().Count() == 30, "unique definitions");
        foreach (var skill in Enum.GetValues<SkillKind>())
        {
            await e.GrantSkillExperienceAsync(new(1, skill, 15000, 0, "test"));
            var roots = Professions.All.Where(d => d.Skill == skill && d.ParentId is null).ToArray();
            Check(roots.Length == 2 && roots.All(d => d.RequiredLevel == 5), "two roots");
            long version = 0;
            foreach (var root in roots)
            {
                var leaves = Professions.All.Where(d => d.Skill == skill && d.ParentId == root.Id).ToArray();
                Check(leaves.Length == 2 && leaves.All(d => d.RequiredLevel == 10), "two leaves");
                foreach (var leaf in leaves)
                {
                    Check((await e.ExecuteAsync(new ChooseProfession(a, skill, leaf.Id, version))).Error == ErrorCode.MissingPrerequisite,
                        "max level does not skip root");
                    Check((await e.ExecuteAsync(new ChooseProfession(a, skill, root.Id, version++))).Kind == ResultKind.Applied, "root");
                    Check((await e.ExecuteAsync(new ChooseProfession(a, skill, leaf.Id, version++))).Kind == ResultKind.Applied, "leaf");
                    InitialWorld.Validate((await e.InspectAsync()).World);
                    Check((await e.ExecuteAsync(new ResetProfession(a, skill, version++))).Kind == ResultKind.Applied, "reset");
                }
            }
        }
    }

    public static async Task Reset()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var observer = await Join(e, 2);
        await e.GrantSkillExperienceAsync(new(1, Farming, 15000, 0, "test"));
        await e.GrantSkillExperienceAsync(new(1, SkillKind.Mining, 2150, 0, "test"));
        await e.ExecuteAsync(new ChooseProfession(a, SkillKind.Mining, "miner", 0));
        await e.DrainOutboundAsync(observer);
        var root = new ChooseProfession(a, Farming, "grower", 0);
        var race = await Task.WhenAll(e.ExecuteAsync(root), e.ExecuteAsync(root));
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Count(r => r.Error == ErrorCode.StaleEntity) == 1, "one winner");
        var leaf = new ChooseProfession(a, Farming, "seed-keeper", 1);
        await e.ExecuteAsync(leaf);
        var before = (await e.InspectAsync()).World;
        var reset = new ResetProfession(a, Farming, 2);
        Check((await e.ExecuteAsync(reset)).Kind == ResultKind.Applied, "clear branch");
        var after = (await e.InspectAsync()).World;
        Check(before.Players[0].Professions[Farming] == new ProfessionState("grower", "seed-keeper", 2)
            && after.Players[0].Professions[Farming] == new ProfessionState(null, null, 3)
            && after.Revision == before.Revision + 1 && after.Players[0].Skills == before.Players[0].Skills
            && after.Players[0].Professions[SkillKind.Mining].Basic == "miner"
            && after.Players[1].Professions[Farming] == ProfessionState.Initial, "scope and revision");
        Check((await e.ExecuteAsync(reset)).Error == ErrorCode.StaleEntity && (await e.ExecuteAsync(root)).Error == ErrorCode.StaleEntity,
            "no replay after reset");
        Check((await e.ExecuteAsync(reset with { ExpectedVersion = 3 })).Kind == ResultKind.NoChange, "already empty");
        var events = (await e.DrainOutboundAsync(observer)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        Check(events.Select(x => x.Payload).ToArray() is [
            ProfessionChosen { PlayerId: 1, ProfessionId: "grower", After.Version: 1 },
            ProfessionChosen { ProfessionId: "seed-keeper", After.Version: 2 },
            ProfessionChanged { Skill: Farming, Before.Advanced: "seed-keeper", After.Basic: null, After.Advanced: null, After.Version: 3 }]
            && events[^1].WorldRevision == after.Revision, "one complete reset event");
        Check((await e.ExecuteAsync(root with { ProfessionId = "herder", ExpectedVersion = 3 })).Kind == ResultKind.Applied, "switch after reset");
        Check((await e.ExecuteAsync(leaf)).Error == ErrorCode.StaleEntity, "stale leaf");
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "profession-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await Join(e);
                await e.GrantSkillExperienceAsync(new(1, Farming, 15000, 0, "test"));
                await e.ExecuteAsync(new ChooseProfession(a, Farming, "grower", 0));
                await e.ExecuteAsync(new ChooseProfession(a, Farming, "seed-keeper", 1));
                await e.SaveAsync();
            }
            await using (var restored = await ServerEngine.CreateAsync(store))
            {
                var session = await Join(restored);
                var baseline = (await restored.DrainOutboundAsync(session)).Select(m => m.Payload).OfType<JoinBaseline>().Single();
                Check(baseline.World.Players[0].Professions[Farming] == new ProfessionState("grower", "seed-keeper", 2), "baseline");
                await restored.ExecuteAsync(new ResetProfession(session, Farming, 2));
                await restored.SaveAsync();
            }
            await using var restarted = await ServerEngine.CreateAsync(store);
            var id = await Join(restarted);
            Check((await restarted.ExecuteAsync(new ChooseProfession(id, Farming, "grower", 0))).Error == ErrorCode.StaleEntity,
                "reset version survives restart");
            Check((await restarted.ExecuteAsync(new ChooseProfession(id, Farming, "herder", 3))).Kind == ResultKind.Applied, "choose again");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static Task Migration()
    {
        var seed = InitialWorld.Create();
        var first = seed.Players[0];
        var xp = new SkillProgress(2150, 5, 1);
        var legacy = JsonSerializer.SerializeToNode(seed with { Players = seed.Players.SetItem(0,
            first with { Skills = first.Skills.SetItem(Farming, xp) }) })!;
        legacy["SchemaVersion"] = 16;
        foreach (var player in legacy["Players"]!.AsArray()) player!.AsObject().Remove("Professions");
        var old = legacy.Deserialize<WorldSnapshot>()!;
        var w = InventoryModel.Upgrade(old);
        var p = w.Players[0];
        Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == old.Revision + 1 && p.Skills[Farming] == xp
            && p.Professions.Count == 5 && p.Professions.Values.All(s => s == ProfessionState.Initial)
            && InventoryModel.Upgrade(w) == w, "upgrade keeps XP without auto selection");
        foreach (var state in new ProfessionState[] { new(null, "seed-keeper", 2), new("grower", "seed-keeper", 2),
            new("miner", null, 1), new("unknown", null, 1), new("grower", null, 0), new(null, null, -1) })
        {
            try { InitialWorld.Validate(w with { Players = w.Players.SetItem(0,
                p with { Professions = p.Professions.SetItem(Farming, state) }) }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid profession accepted");
        }
        return Task.CompletedTask;
    }

    public static async Task Guards()
    {
        var seed = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
        var a = await Join(e);
        var root = new ChooseProfession(a, Farming, "grower", 0);
        Check((await e.ExecuteAsync(root with { SessionId = Guid.Empty })).Error == ErrorCode.InvalidSession, "invalid session");
        Check((await e.ExecuteAsync(root with { Skill = (SkillKind)99 })).Error == ErrorCode.InvalidPayload, "invalid skill");
        Check((await e.ExecuteAsync(root with { ProfessionId = null! })).Error == ErrorCode.InvalidProfession, "invalid id");
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        Check((await e.ExecuteAsync(root)).Error == ErrorCode.InvalidPhase
            && (await e.ExecuteAsync(new ResetProfession(a, Farming, 0))).Error == ErrorCode.InvalidPhase, "transition");
    }
}
