using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ValleyServer.Standalone;
using static FarmFixture;

static class ContractTests
{
    public static Task Catalog()
    {
        var assembly = typeof(ServerEvent).Assembly;
        var actual = assembly.GetTypes().Where(t => t.IsAssignableTo(typeof(ServerEvent)) && !t.IsAbstract)
            .Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var docs = Path.Combine(AppContext.BaseDirectory, "docs");
        var catalog = new Dictionary<string, int>();
        foreach (string line in File.ReadLines(Path.Combine(docs, "game-event-catalog.md")))
        {
            var row = Regex.Match(line, @"^\| `(\w+)` \| .*?\| 已实现 \| \[S(\d+)\]");
            if (row.Success) catalog.Add(row.Groups[1].Value, int.Parse(row.Groups[2].Value));
        }
        Require(actual.SetEquals(catalog.Keys), "mismatched event names: " +
            string.Join(", ", actual.Except(catalog.Keys).Concat(catalog.Keys.Except(actual))));
        var assigned = new HashSet<string>();
        var totals = new Dictionary<int, int>();
        int stage = -1;
        foreach (string line in File.ReadLines(Path.Combine(docs, "implementation-roadmap.md")))
        {
            var summary = Regex.Match(line, @"^\| \[S(\d+) .*?\| (\d+) \| (\d+) \|$");
            if (summary.Success)
            {
                int count = int.Parse(summary.Groups[3].Value);
                Require(count == int.Parse(summary.Groups[2].Value), "unimplemented roadmap entry");
                totals.Add(int.Parse(summary.Groups[1].Value), count);
            }
            var header = Regex.Match(line, @"^### S(\d+) ");
            if (header.Success) stage = int.Parse(header.Groups[1].Value);
            var row = Regex.Match(line, @"^\| `(\w+)` \| .*?\| 已实现 \|$");
            if (!row.Success || stage < 0) continue;
            string name = row.Groups[1].Value;
            Require(assigned.Add(name) && catalog[name] == stage, "invalid stage assignment: " + name);
        }
        Require(assigned.SetEquals(actual) && totals.Count == 12 && totals.Values.Sum() == actual.Count
            && totals.All(p => p.Value == catalog.Values.Count(v => v == p.Key)), "roadmap totals");
        Require(!assembly.GetReferencedAssemblies().Any(a => a.Name!.Contains("Stardew", StringComparison.OrdinalIgnoreCase)
            || a.Name.Contains("MonoGame", StringComparison.OrdinalIgnoreCase)), "unexpected game assembly");
        return Task.CompletedTask;
    }

    public static Task CrossYear() => WithDisk(async store =>
    {
        Guid worldId;
        string island;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            worldId = (await Snapshot(e)).WorldId;
            await Host(e.SpawnNpcAsync(new("Ivy", "Town", new(2, 2), 1)));
            island = await UnlockIsland(e, a);
            await Host(e.RecordWalnutAsync(new(1, WalnutSource.Beach, 0)));
            await Walk(e, a, new(2, 5));
            await Apply(e, new SolveIslandPuzzle(a, 1, 2, "312"));
            await Walk(e, a, new(2, 2));
            await Apply(e, new PurchaseIslandUpgrade(a, 2, 2, IslandUpgrade.Resort));
            await Apply(e, new SetResortState(a, 3, 2, true));
            await Host(e.ScheduleIslandVisitorsAsync(new(4, 1)));
        }

        // Restart at every season boundary. Both clients consume each committed day's updates.
        long previous = 0;
        for (int season = 0; season < 4; season++)
        {
            await using var e = await ServerEngine.CreateAsync(store);
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            for (int day = 1; day <= 28; day++)
            {
                await Morning(e);
                var w = await Snapshot(e);
                long current = season * 28 + day + 1;
                Require(w.WorldId == worldId && w.Calendar.DayId == current && w.Revision > previous
                    && w.LastSettlement?.DayId == current - 1 && w.Events.LastNight?.TransitionId == w.LastSettlement.TransitionId,
                    "continuous overnight settlement");
                Require(w.Island.LastVisitDay == current && w.Entities!.Npcs.Single().LocationId == island
                    && w.Players.All(p => p.Achievements.SetEquals([Milestone.Island])), "season visitor and shared milestone");
                foreach (var s in new[] { a, b })
                    Require((await e.DrainOutboundAsync(s)).Count(m => m.Payload is EventUpdate { Event.Payload: DayStarted }) == 1,
                        "one morning notification per client");
                previous = w.Revision;
            }
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var final = await Snapshot(restored);
        Require(final.WorldId == worldId && final.Calendar == new Calendar(2, 0, 1, 600)
            && final.Events.LastNight!.DayId == 113 && final.LastSettlement!.DayId == 112,
            "year rollover restored without duplicate settlement");
        InitialWorld.Validate(final);
    });

    public static async Task Migration()
    {
        var old = JsonSerializer.SerializeToNode(InitialWorld.Create())!.AsObject();
        old["SchemaVersion"] = 30;
        foreach (string field in new[] { "Events", "Festivals", "Island", "Community", "Bonds", "Orders", "Dungeon",
            "RetiredPlayers", "Shop", "Shipping", "Wallet", "ViewerId" })
            old.Remove(field);
        foreach (var record in old["Players"]!.AsArray())
            foreach (string field in new[] { "Access", "Story", "Arcade", "Discoveries", "Achievements", "MasteryExperience",
                "Lost", "Children", "Mail", "Quests", "Mine", "Pet", "Horse", "ProfileVersion", "ColorRgb", "Upgrade" })
                record!.AsObject().Remove(field);
        var entities = old["Entities"]!.AsObject();
        foreach (string field in new[] { "Npcs", "Animals", "Buildings" }) entities.Remove(field);
        var definitions = entities["ItemDefinitions"]!.AsArray();
        foreach (var d in definitions.Where(d => d!["Id"]!.GetValue<string>() is "sealed-note" or "field-guide"
            or "fishing-rod" or "bait" or "egg" or "milk" || d["Machine"] != null || d["Fixture"] != null).ToArray())
            definitions.Remove(d);
        var legacy = old.Deserialize<WorldSnapshot>()!;
        await using var e = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = legacy });
        var w = await Snapshot(e);
        Require(w.SchemaVersion == InitialWorld.CurrentSchema && w.WorldId == legacy.WorldId && w.Revision == legacy.Revision + 1
            && w.Players.All(p => p.Access == new PlayerAccess() && p.Mail.IsEmpty && p.Story == null)
            && w.Entities!.ItemDefinitions.Any(d => d.Id == "sealed-note") && w.Entities.Buildings.IsEmpty
            && w.Community.Version == 0 && w.Wallet.Balance(1) == 0 && w.Festivals.IsEmpty && w.Island.Version == 0,
            "restore without free rewards");
        InitialWorld.Validate(w);
        var current = JsonSerializer.SerializeToNode(w)!;
        var player = current["Players"]![0]!.AsObject();
        player["Access"]!.AsObject().Remove("Banned");
        try { current.Deserialize<WorldSnapshot>(); throw new Exception("missing ban accepted"); }
        catch (JsonException) { }
        player.Remove("Access");
        Invalid(current.Deserialize<WorldSnapshot>()!);
        await JoinFarm(e);
    }
}
