using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Standalone;

static class SkillTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    public static async Task Levels()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        await Join(e);
        var observer = await Join(e, 2);
        await e.DrainOutboundAsync(observer);
        var grant = new GrantSkillExperience(1, SkillKind.Farming, 99, 0, "harvest");
        await e.GrantSkillExperienceAsync(grant);
        var before = (await e.InspectAsync()).World;
        var first = await e.DrainOutboundAsync(observer);
        Check(((EventUpdate)first.Single().Payload).Event.Payload is SkillExperienceGained
            { Before.Experience: 0, After.Experience: 99, After.Level: 0, Applied: 99 }, "below threshold");
        await e.GrantSkillExperienceAsync(grant with { Amount = 671, ExpectedVersion = 1 });
        var after = (await e.InspectAsync()).World;
        Check(after.Revision == before.Revision + 1 && before.Players[0].Skills[SkillKind.Farming] == new SkillProgress(99, 0, 1)
            && after.Players[0].Skills[SkillKind.Farming] == new SkillProgress(770, 3, 2), "one commit, exact threshold");
        var events = (await e.DrainOutboundAsync(observer)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        Check(events.All(x => x.WorldRevision == after.Revision) && events.Select(x => x.CausationId).Distinct().Count() == 1,
            "one cause");
        Check(events.Select(x => x.Payload).ToArray() is [
            SkillExperienceGained { PlayerId: 1, Skill: SkillKind.Farming, Applied: 671, Source: "harvest", After.Level: 3 },
            SkillLevelChanged { Before: 0, After: 1, Version: 2 },
            SkillLevelChanged { Before: 1, After: 2, Version: 2 },
            SkillLevelChanged { Before: 2, After: 3, Version: 2 }], "ordered levels");
        InitialWorld.Validate(after);
    }

    public static async Task Limits()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var grant = new GrantSkillExperience(1, SkillKind.Mining, 1, 0, "ore");
        var race = await Task.WhenAll(e.GrantSkillExperienceAsync(grant), e.GrantSkillExperienceAsync(grant));
        Check(race.Count(x => x.Kind == ResultKind.Applied) == 1 && race.Count(x => x.Error == ErrorCode.StaleEntity) == 1, "one award");
        await e.GrantSkillExperienceAsync(grant with { PlayerId = 2, Amount = 100 });
        await e.GrantSkillExperienceAsync(grant with { Skill = SkillKind.Combat, Amount = 380 });
        await e.GrantSkillExperienceAsync(grant with { ExpectedVersion = 1, Amount = int.MaxValue });
        var w = (await e.InspectAsync()).World;
        Check(w.Players[0].Skills[SkillKind.Mining] == new SkillProgress(15000, 10, 2)
            && w.Players[0].Skills[SkillKind.Combat] == new SkillProgress(380, 2, 1)
            && w.Players[1].Skills[SkillKind.Mining] == new SkillProgress(100, 1, 1)
            && w.Players[1].Skills[SkillKind.Combat] == SkillProgress.Initial, "isolated versions and cap");
        var log = await e.EventsAsync();
        Check(log.Select(x => x.Payload).OfType<SkillExperienceGained>().Last() is { Requested: int.MaxValue, Applied: 14999 },
            "overflow-safe applied amount");
        Check((await e.GrantSkillExperienceAsync(grant with { ExpectedVersion = 2 })).Kind == ResultKind.NoChange
            && (await e.InspectAsync()).World.Revision == w.Revision && (await e.EventsAsync()).Length == log.Length, "cap no-op");
    }

    public static async Task Rejections()
    {
        var initial = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: initial);
        var a = await Join(e);
        await e.DrainOutboundAsync(a);
        var before = (await e.InspectAsync()).World;
        var grant = new GrantSkillExperience(1, SkillKind.Fishing, 100, 0, "catch");
        foreach (var invalid in new[] { grant with { Skill = (SkillKind)99 }, grant with { Amount = 0 },
            grant with { Amount = -1 }, grant with { Source = " " }, grant with { Source = "bad\nsource" } })
            Check((await e.GrantSkillExperienceAsync(invalid)).Error == ErrorCode.InvalidPayload, "bad grant");
        Check((await e.GrantSkillExperienceAsync(grant with { PlayerId = 99 })).Error == ErrorCode.RoleUnavailable, "unknown player");
        Check((await e.GrantSkillExperienceAsync(grant with { ExpectedVersion = 1 })).Error == ErrorCode.StaleEntity, "future version");
        Check((await e.DrainOutboundAsync(a)).IsEmpty && (await e.InspectAsync()).World.Revision == before.Revision, "no mutation");
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        Check((await e.GrantSkillExperienceAsync(grant)).Error == ErrorCode.InvalidPhase, "day transition");
    }

    public static async Task Persistence()
    {
        string path = Path.Combine(Path.GetTempPath(), "skills-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            var grant = new GrantSkillExperience(1, SkillKind.Foraging, 400, 0, "quest");
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                Check((await e.GrantSkillExperienceAsync(grant)).Kind == ResultKind.Applied, "offline award");
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var a = await Join(restored);
            var baseline = (await restored.DrainOutboundAsync(a)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
            Check(baseline.World.Players[0].Skills[SkillKind.Foraging] == new SkillProgress(400, 2, 1), "skills restored");
            Check((await restored.GrantSkillExperienceAsync(grant)).Error == ErrorCode.StaleEntity, "durable replay guard");
            Check((await restored.GrantSkillExperienceAsync(grant with { ExpectedVersion = 1 })).Kind == ResultKind.Applied,
                "continue progression");
            Check((await restored.EventsAsync()).Select(x => x.Payload).OfType<SkillLevelChanged>().Single().After == 3, "only new level");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static Task Migration()
    {
        var seed = InitialWorld.Create();
        var legacy = JsonSerializer.SerializeToNode(seed)!;
        legacy["SchemaVersion"] = 15;
        foreach (var player in legacy["Players"]!.AsArray()) player!.AsObject().Remove("Skills");
        var old = legacy.Deserialize<WorldSnapshot>()!;
        var upgraded = InventoryModel.Upgrade(old);
        Check(upgraded.SchemaVersion == InitialWorld.CurrentSchema && upgraded.Revision == old.Revision + 1
            && upgraded.Players.All(p => p.Skills.Count == 5 && p.Skills.Values.All(s => s == SkillProgress.Initial))
            && InventoryModel.Upgrade(upgraded) == upgraded, "upgrade once from missing fields");
        var first = upgraded.Players[0];
        var skills = first.Skills;
        foreach (var invalid in new[] { skills.Clear(), skills.Remove(SkillKind.Farming), skills.SetItem(SkillKind.Mining, new(-1, 0, 1)),
            skills.SetItem(SkillKind.Mining, new(100, 0, 1)), skills.SetItem(SkillKind.Mining, new(15001, 10, 1)),
            skills.SetItem(SkillKind.Mining, new(1, 0, 2)), skills.Remove(SkillKind.Mining).Add((SkillKind)100, SkillProgress.Initial) })
        {
            try { InitialWorld.Validate(upgraded with { Players = upgraded.Players.SetItem(0, first with { Skills = invalid }) }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid skills accepted");
        }
        return Task.CompletedTask;
    }
}
