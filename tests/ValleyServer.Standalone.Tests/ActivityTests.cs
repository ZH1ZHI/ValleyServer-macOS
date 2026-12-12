using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Standalone;

static class ActivityTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    private static RecordCollectionEntry Berry(long quantity = 1) =>
        new(1, CollectionKind.Harvested, "berry", quantity, ItemQuality.Silver, 0, "field");

    public static async Task Stats()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var increment = new IncrementStat(1, PlayerStat.StepsTaken, 10, 0, "walk");
        var race = await Task.WhenAll(e.IncrementStatAsync(increment), e.IncrementStatAsync(increment));
        Check(race.Count(x => x.Kind == ResultKind.Applied) == 1 && race.Count(x => x.Error == ErrorCode.StaleEntity) == 1, "one winner");
        await e.IncrementStatAsync(increment with { PlayerId = 2, Amount = long.MaxValue });
        Check((await e.IncrementStatAsync(increment with { PlayerId = 2, ExpectedVersion = 1 })).Error == ErrorCode.CapacityExceeded,
            "no wrapping");
        foreach (var bad in new[] { increment with { Stat = PlayerStat.ItemsFound }, increment with { Stat = PlayerStat.ToolsUsed },
            increment with { Stat = (PlayerStat)99 }, increment with { Amount = -1 }, increment with { Amount = 0 }, increment with { Source = " " } })
            Check((await e.IncrementStatAsync(bad)).Error == ErrorCode.InvalidPayload, "invalid counter input");
        Check((await e.IncrementStatAsync(increment with { PlayerId = 99 })).Error == ErrorCode.RoleUnavailable, "unknown player");
        var w = (await e.InspectAsync()).World;
        Check(w.Revision == 2 && w.Players[0].Activity.Counter(PlayerStat.StepsTaken) == new StatCounter(10, 1)
            && w.Players[1].Activity.Counter(PlayerStat.StepsTaken) == new StatCounter(long.MaxValue, 1), "isolated stats");
        Check((await e.EventsAsync()).Select(x => x.Payload).OfType<StatChanged>().ToArray() is
            [{ PlayerId: 1, Before.Value: 0, After.Value: 10, Source: "walk" }, { PlayerId: 2 }], "stat facts");
        InitialWorld.Validate(w);
    }

    public static async Task Entries()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var observer = await Join(e, 2);
        await e.DrainOutboundAsync(observer);
        var race = await Task.WhenAll(e.RecordCollectionEntryAsync(Berry(3)), e.RecordCollectionEntryAsync(Berry(3)));
        Check(race.Count(x => x.Kind == ResultKind.Applied) == 1 && race.Count(x => x.Error == ErrorCode.StaleEntity) == 1, "one discovery");
        var first = (await e.InspectAsync()).World;
        var events = (await e.DrainOutboundAsync(observer)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        Check(events.All(x => x.WorldRevision == first.Revision && x.CausationId == events[0].CausationId)
            && events.Select(x => x.Payload).ToArray() is [StatChanged { Stat: PlayerStat.ItemsHarvested, After.Value: 3 },
                CollectionEntryRecorded { FirstDiscovery: true, Before: null, After.Count: 3, PlayerId: 1, Source: "field" }], "observer");
        await e.RecordCollectionEntryAsync(Berry() with { ExpectedVersion = 1, Quality = ItemQuality.Gold });
        await e.RecordCollectionEntryAsync(Berry(2) with { ExpectedVersion = 2, Quality = ItemQuality.Normal });
        var third = (await e.InspectAsync()).World;
        await e.RecordCollectionEntryAsync(Berry(4) with { ItemId = "wood" });
        await e.RecordCollectionEntryAsync(Berry(5) with { Category = CollectionKind.Found });
        var w = (await e.InspectAsync()).World;
        var activity = w.Players[0].Activity;
        Check(first.Players[0].Activity.Entry(CollectionKind.Harvested, "berry")!.Count == 3
            && activity.Entry(CollectionKind.Harvested, "berry") == new CollectionEntry(6, ItemQuality.Gold, first.Revision, third.Revision, 3)
            && activity.Counter(PlayerStat.ItemsHarvested) == new StatCounter(10, 4)
            && activity.Counter(PlayerStat.ItemsFound) == new StatCounter(5, 1) && w.Players[1].Activity.Collections.IsEmpty, "independent keys");
        var entries = (await e.EventsAsync()).Select(x => x.Payload).OfType<CollectionEntryRecorded>().ToArray();
        Check(entries.Count(x => x.FirstDiscovery) == 3 && entries[2] is { Before.Count: 4, After.Count: 6, Quality: ItemQuality.Normal },
            "discovery once per item and category");
        InitialWorld.Validate(w);
    }

    public static async Task Automatic()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.LearnRecipeAsync(new(1, "sign", "test"));
        var craft = new CraftItem(a, "sign", 2, 0);
        await e.ExecuteAsync(craft);
        Check((await e.ExecuteAsync(craft)).Error == ErrorCode.StaleInventory, "craft replay");
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 3, new("berry", 2, ItemQuality.Gold), 1, "gift"));
        Check((await e.ExecuteAsync(new ConsumeFood(a, 3, 2, 0, 0))).Kind == ResultKind.NoChange, "ineffective meal");
        await e.ApplyDamageAsync(new(1, 1, 0, "test"));
        await e.ExecuteAsync(new ConsumeFood(a, 3, 2, 1, 0));
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new("tool", 1), 3, "test"));
        await e.ExecuteAsync(new SelectActiveItem(a, 5, 4));
        await e.ExecuteAsync(new UseTool(a, new(1, 2), 5, 2, 0, 0));
        var w = (await e.InspectAsync()).World;
        var activity = w.Players[0].Activity;
        Check(activity.Entry(CollectionKind.Crafted, "sign") is { Count: 2, Version: 1 }
            && activity.Entry(CollectionKind.Eaten, "berry") is { Count: 1, BestQuality: ItemQuality.Gold }
            && activity.Counter(PlayerStat.ToolsUsed) == new StatCounter(1, 1)
            && activity.Counter(PlayerStat.ItemsFound).Value == 0, "only successful actions");
        var events = await e.EventsAsync();
        foreach (var cause in events.Where(x => x.Payload is ItemCrafted or FoodConsumed or ToolUseResolved))
            Check(events.Single(x => x.Payload is StatChanged && x.CausationId == cause.CausationId).WorldRevision == cause.WorldRevision,
                "one atomic revision");
        InitialWorld.Validate(w);
    }

    public static async Task Rejections()
    {
        var seed = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
        var a = await Join(e);
        await e.RecordCollectionEntryAsync(Berry(long.MaxValue));
        await e.DrainOutboundAsync(a);
        var before = (await e.InspectAsync()).World;
        foreach (var bad in new[] { Berry(0), Berry(-1), Berry() with { Source = "bad\nsource" }, Berry() with { ItemId = "unknown" },
            Berry() with { Quality = (ItemQuality)99 }, Berry() with { Category = (CollectionKind)99 },
            Berry() with { Category = CollectionKind.Eaten }, Berry() with { Category = CollectionKind.Crafted } })
            Check((await e.RecordCollectionEntryAsync(bad)).Error == ErrorCode.InvalidPayload, "invalid entry");
        Check((await e.RecordCollectionEntryAsync(Berry() with { ItemId = "wood" })).Error == ErrorCode.CapacityExceeded, "aggregate limit");
        Check((await e.InspectAsync()).World.Players[0].Activity == before.Players[0].Activity
            && (await e.DrainOutboundAsync(a)).IsEmpty, "rollback");
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        Check((await e.RecordCollectionEntryAsync(Berry())).Error == ErrorCode.InvalidPhase
            && (await e.IncrementStatAsync(new(1, PlayerStat.StepsTaken, 1, 0, "test"))).Error == ErrorCode.InvalidPhase, "phase guard");
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "activity-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                await e.IncrementStatAsync(new(1, PlayerStat.QuestsCompleted, 2, 0, "test"));
                await e.RecordCollectionEntryAsync(Berry(7));
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var a = await Join(restored);
            var baseline = (await restored.DrainOutboundAsync(a)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
            var activity = baseline.World.Players[0].Activity;
            Check(activity.Counter(PlayerStat.QuestsCompleted) == new StatCounter(2, 1)
                && activity.Entry(CollectionKind.Harvested, "berry") is { Count: 7, Version: 1 }, "offline records in baseline");
            Check((await restored.RecordCollectionEntryAsync(Berry(7))).Error == ErrorCode.StaleEntity, "durable version");
            await restored.RecordCollectionEntryAsync(Berry() with { ExpectedVersion = 1 });
            Check((await restored.EventsAsync()).Select(x => x.Payload).OfType<CollectionEntryRecorded>().Single()
                is { FirstDiscovery: false, After.Count: 8 }, "continue existing entry");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static async Task Migration()
    {
        var seed = InitialWorld.Create();
        var legacy = JsonSerializer.SerializeToNode(seed)!;
        legacy["SchemaVersion"] = 17;
        foreach (var p in legacy["Players"]!.AsArray()) p!.AsObject().Remove("Activity");
        var old = legacy.Deserialize<WorldSnapshot>()!;
        var migrated = InventoryModel.Upgrade(old);
        Check(migrated.SchemaVersion == InitialWorld.CurrentSchema && migrated.Revision == old.Revision + 1
            && migrated.Players.All(p => p.Activity.Stats.Values.All(s => s == new StatCounter(0, 0)) && p.Activity.Collections.IsEmpty)
            && InventoryModel.Upgrade(migrated) == migrated, "initialize once");
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: migrated);
        await e.RecordCollectionEntryAsync(Berry(2));
        var w = (await e.InspectAsync()).World;
        var player = w.Players[0];
        var activity = player.Activity;
        var entries = activity.Collections[CollectionKind.Harvested];
        var entry = entries["berry"];
        PlayerActivity WithEntry(CollectionEntry value) => activity with
            { Collections = activity.Collections.SetItem(CollectionKind.Harvested, entries.SetItem("berry", value)) };
        foreach (var invalid in new[] { PlayerActivity.Empty, WithEntry(entry with { Count = 1 }),
            WithEntry(entry with { LastRevision = long.MinValue }), WithEntry(entry with { BestQuality = (ItemQuality)99 }),
            activity with { Stats = activity.Stats.SetItem(PlayerStat.ItemsHarvested, new(2, 2)) },
            activity with { Collections = activity.Collections.SetItem(CollectionKind.Harvested, entries.Remove("berry").Add("bad-id", entry)) } })
        {
            try { InitialWorld.Validate(w with { Players = w.Players.SetItem(0, player with { Activity = invalid }) }); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid player activity accepted");
        }
    }
}
