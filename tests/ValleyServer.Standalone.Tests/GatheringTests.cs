using System.Collections.Immutable;
using ValleyServer.Standalone;

static class GatheringTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static readonly Position Target = new(1, 2);
    private static readonly Position Source = new(2, 3);
    private static async Task<long> Revision(ServerEngine e) => (await e.InspectAsync()).World.Revision;

    public static async Task Sites()
    {
        var wood = new ForageSite(new(1, 2), new("wood", 5));
        var stone = new ForageSite(new(1, 1), new("stone", 3));
        var seed = new ForageSite(new(2, 1), new("turnip-seed", 3)) { ForagingExperience = 100 };
        var untouched = new ForageSite(new(3, 1), new("bean-seed", 1));
        var initial = InitialWorld.Create();
        WorldSnapshot WithSites(params ForageSite[] sites) => initial with
        {
            Locations = initial.Locations.Select(l => l.Id == "Farm"
                ? l with { ForageSites = sites.ToImmutableArray() } : l).ToImmutableArray()
        };
        foreach (var bad in new[] { wood, wood with { Tile = Source }, wood with { Tile = new(1, 1.5) },
            stone with { Reward = new("tool", 1) }, stone with { Reward = new("wood", 100) },
            stone with { Reward = new("wood", 1, ItemQuality.Gold) }, stone with { Reward = new("unknown", 1) },
            stone with { Reward = new("wood", 0) }, stone with { ForagingExperience = -1 },
            stone with { ForagingExperience = SkillProgress.Thresholds[^1] + 1 } })
            FarmFixture.Invalid(WithSites(wood, bad));
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: WithSites(wood, stone, seed, untouched));
        var a = await SoilTests.Ready(e);
        var b = await SoilTests.Ready(e, 2);
        foreach (var site in new[] { wood, stone, seed, untouched })
            await FarmFixture.Host(e.GenerateForageAsync(new("Farm", site.Tile, ResourceNodeKind.Forage, await Revision(e))));
        var view = (await e.GetActiveMapsAsync(a, 1))!;
        long Version(ForageSite site) => view.Forage.Single(p => p.Node.Position == site.Tile).Node.Version;
        Check(view.Forage.Length == 4 && view.Forage.Any(p => p.Reward == seed.Reward), "forage projection");
        var collected = await Task.WhenAll(e.CollectForageAtAsync(a, 1, "Farm", wood.Tile, Version(wood), 12),
            e.CollectForageAtAsync(b, 1, "Farm", wood.Tile, Version(wood), 12));
        Check(collected.Count(success => success) == 1, "two collectors won");
        var revision = await Revision(e);
        Check(!await e.CollectForageAtAsync(a, 1, "Farm", seed.Tile, Version(seed), 5) &&
            !await e.CollectForageAtAsync(a, 0, "Farm", seed.Tile, Version(seed), 12) &&
            !await e.CollectForageAtAsync(a, 1, "Farm", seed.Tile, Version(seed) + 1, 12) &&
            await Revision(e) == revision, "hidden slot, wrong epoch or stale node");
        Check(await e.CollectForageAtAsync(a, 1, "Farm", seed.Tile, Version(seed), 12) &&
            await e.CollectForageAtAsync(b, 1, "Farm", stone.Tile, Version(stone), 12), "valid collections");
        Check(await e.ApplyFarmToolAsync(a, 1, seed.Tile, null) != null, "vacated tile is not buildable");
        var w = await FarmFixture.Snapshot(e);
        Check(w.Players.Sum(p => p.Activity.Counter(PlayerStat.ItemsFound).Value) == 11 &&
            w.ItemFlows!.Count(flow => flow.RuleReference.StartsWith("forage:Farm:")) == 3 &&
            FarmFixture.Backpack(w, 1).Slots[0]!.Quantity + FarmFixture.Backpack(w, 2).Slots[0]!.Quantity == 25,
            "grant or collection accounting");
        var awards = (await e.EventsAsync()).Where(x => x.Payload is SkillExperienceGained { Skill: SkillKind.Foraging }).ToArray();
        Check(awards is [{ Payload: SkillExperienceGained { PlayerId: 1, Applied: 100, Source: "forage:Farm:2:1" } }] &&
            awards[0].WorldRevision == w.ItemFlows!.Single(f => f.RuleReference == "forage:Farm:2:1").WorldRevision &&
            w.Players.Single(p => p.Id == 1).Skills[SkillKind.Foraging] is { Experience: 100, Level: 1 } &&
            w.Players.Single(p => p.Id == 2).Skills[SkillKind.Foraging] == SkillProgress.Initial,
            "site experience must accompany only the winning committed collection");

        store.Fail = true;
        await e.BeginDayTransitionAsync(new(1));
        var pending = await e.InspectAsync();
        Check(pending.World.Entities!.Resources is [{ CreatedDayId: 1 }] &&
            !(await e.EventsAsync()).Any(x => x.Payload is ForageSpawned { Node.CreatedDayId: 2 }),
            "replenished before save");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new(pending.Transition!.TransitionId));
        var morning = store.Snapshot!;
        var nodes = morning.Entities!.Resources;
        Check(nodes.Length == 3 && nodes.All(n => n.Position != seed.Tile) &&
            nodes.Single(n => n.Position == untouched.Tile).Version == Version(untouched) &&
            nodes.Count(n => n.CreatedDayId == 2) == 2 &&
            (await e.EventsAsync()).Count(x => x.Payload is ForageSpawned { Node.CreatedDayId: 2 }) == 2,
            "morning replaced an untouched pile, duplicated a retry or covered soil");
        InitialWorld.Validate(morning);
        await using var restored = await ServerEngine.CreateAsync(store);
        var player = await FarmFixture.JoinFarm(restored);
        await FarmFixture.Travel(restored, player, "Farm");
        var epoch = (await FarmFixture.Actor(restored, player)).MovementEpoch;
        long fresh = nodes.Single(n => n.Position == wood.Tile).Version;
        Check(fresh != Version(wood) && !await restored.CollectForageAtAsync(player, epoch, "Farm", wood.Tile, Version(wood), 12)
            && await restored.CollectForageAtAsync(player, epoch, "Farm", wood.Tile, fresh, 12), "generation replay");
    }

    public static async Task Forage()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await SoilTests.Ready(e, location: "Town");
        var b = await SoilTests.Ready(e, 2, "Town");
        var spawn = new GenerateForage("Town", Target, ResourceNodeKind.Forage, await Revision(e));
        Check((await e.GenerateForageAsync(spawn with { Kind = ResourceNodeKind.Rock })).Error == ErrorCode.InvalidPayload
            && (await e.GenerateForageAsync(spawn with { Target = Source })).Error == ErrorCode.PositionBlocked
            && (await e.GenerateForageAsync(spawn)).Kind == ResultKind.Applied
            && (await e.GenerateForageAsync(spawn)).Error == ErrorCode.StaleEntity, "host validation");
        var collect = new CollectForage(a, Target, 5, 3, 1, await Revision(e));
        Check((await e.ExecuteAsync(collect with { TargetSlot = 0 })).Error == ErrorCode.IncompatibleStack
            && (await e.ExecuteAsync(collect with { ExpectedNodeVersion = 0 })).Error == ErrorCode.StaleEntity
            && (await e.ExecuteAsync(collect with { ExpectedMovementEpoch = 0 })).Error == ErrorCode.StaleUpdate, "no partial collection");
        var race = await Task.WhenAll(e.ExecuteAsync(collect), e.ExecuteAsync(collect with { SessionId = b }));
        var w = (await e.InspectAsync()).World;
        var fact = (await e.EventsAsync()).Select(x => x.Payload).OfType<ForageCollected>().Single();
        Check(race.Count(x => x.Kind == ResultKind.Applied) == 1 && w.Entities!.Resources.IsEmpty
            && w.ItemFlows!.Last().OperationId == fact.GrantId && fact.Item == new ItemStack("wild-herb", 1)
            && w.Players.Sum(p => p.Activity.Counter(PlayerStat.ItemsFound).Value) == 1, "one collection");
        InitialWorld.Validate(w);
    }

    public static async Task Artifact()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await SoilTests.Ready(e);
        await e.GenerateForageAsync(new("Farm", Target, ResourceNodeKind.ArtifactSpot, await Revision(e)));
        long node = await Revision(e);
        Check((await e.ExecuteAsync(new CollectForage(a, Target, 5, 3, 1, node))).Error == ErrorCode.InvalidResource
            && (await e.ExecuteAsync(new BreakResourceNode(a, Target, 3, 0, 0, 1, node))).Error == ErrorCode.InvalidResource,
            "must dig");
        var dig = new DigArtifactSpot(a, Target, 3, 0, 0, 1, node);
        Check((await e.ExecuteAsync(dig)).Kind == ResultKind.Applied && (await e.ExecuteAsync(dig)).Error == ErrorCode.StaleInventory,
            "once");
        var w = (await e.InspectAsync()).World;
        var drop = w.Entities!.Drops.Single();
        Check(w.Revision == node + 1 && drop.Item == new ItemStack("relic", 1) && w.Entities.Resources.IsEmpty
            && w.Players[0].Vitals!.Stamina == 268 && CropTests.Bag(w).Slots[2]!.Instance!.Durability == 99
            && (await e.EventsAsync()).Any(x => x.Payload is ArtifactSpotDug d && d.DropId == drop.Id), "dig costs");
        InitialWorld.Validate(w);
    }

    public static async Task Daily()
    {
        var store = new MemoryStore { Fail = true };
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await SoilTests.Ready(e);
        var b = await SoilTests.Ready(e, 2);
        var pan = new PanForResources(a, Source, 5, 3, 1, 1);
        Check((await e.ExecuteAsync(pan with { Target = Target })).Error == ErrorCode.InvalidWaterSource
            && (await e.ExecuteAsync(pan with { TargetSlot = 0 })).Error == ErrorCode.IncompatibleStack
            && (await e.InspectAsync()).World.Players.All(p => p.Searches == null), "reject without daily mark");
        Check((await e.ExecuteAsync(pan)).Kind == ResultKind.Applied
            && (await e.ExecuteAsync(pan with { ExpectedBackpackVersion = 4 })).Kind == ResultKind.NoChange
            && (await e.ExecuteAsync(pan with { SessionId = b })).Kind == ResultKind.Applied, "per player");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Town", new(2, 2), 2, 1));
        var search = new SearchGarbageCan(a, Source, 0, 4, 2, 1);
        Check((await e.ExecuteAsync(search with { Target = Target })).Error == ErrorCode.InvalidResource
            && (await e.ExecuteAsync(search)).Kind == ResultKind.Applied
            && (await e.ExecuteAsync(search with { ExpectedBackpackVersion = 5 })).Kind == ResultKind.NoChange, "separate quota");
        var before = (await e.InspectAsync()).World;
        Check(before.Players[0].Searches is { PanningGrantId: not null, GarbageGrantId: not null }
            && CropTests.Bag(before).Slots[0]!.Quantity == 11 && CropTests.Bag(before).Slots[5]!.DefinitionId == "ore", "two rewards");
        InitialWorld.Validate(before);
        Check((await e.BeginDayTransitionAsync(new(1))).Error == ErrorCode.StorageFailed, "failed commit");
        var pending = await e.InspectAsync();
        Check(pending.World.Players.All(p => p.Searches != null), "quotas still visible");
        store.Fail = false;
        await e.RetryDayTransitionAsync(new(pending.Transition!.TransitionId));
        Check(store.Snapshot!.Players.All(p => p.Searches == null), "durable reset");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 3));
        pan = pan with { ExpectedBackpackVersion = 5, ExpectedMovementEpoch = 4 };
        Check((await e.ExecuteAsync(pan)).Error == ErrorCode.StaleEntity
            && (await e.ExecuteAsync(pan with { ExpectedDayId = 2 })).Kind == ResultKind.Applied, "tomorrow");
        var facts = (await e.EventsAsync()).Select(x => x.Payload);
        Check(facts.OfType<PanningCompleted>().Count() == 3 && facts.OfType<GarbageCanSearched>().Count() == 1, "event counts");
    }

    public static async Task Migration()
    {
        var path = Path.Combine(Path.GetTempPath(), "gather-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            var old = InitialWorld.Create();
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 29, Entities = old.Entities! with
                { ItemDefinitions = old.Entities.ItemDefinitions.Where(d => d.Id is not ("wild-herb" or "ore" or "relic")).ToImmutableArray() } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await SoilTests.Ready(e);
                await e.GenerateForageAsync(new("Farm", Target, ResourceNodeKind.Forage, await Revision(e)));
                await e.ExecuteAsync(new PanForResources(a, Source, 5, 3, 1, 1));
                await e.SaveAsync();
            }
            await using var loaded = await ServerEngine.CreateAsync(store);
            var w = (await loaded.InspectAsync()).World;
            var record = w.Players[0];
            Check(record.Searches!.PanningGrantId == w.ItemFlows!.Last().OperationId
                && w.Entities!.Resources.Single().Kind == ResourceNodeKind.Forage, "saved forage and searches");
            foreach (var invalid in new[] { record.Searches with { DayId = 2 }, record.Searches with { PanningGrantId = Guid.NewGuid() },
                new DailySearches(1, record.Searches.PanningGrantId) })
            {
                try
                {
                    InitialWorld.Validate(w with { Players = w.Players.SetItem(0, record with { Searches = invalid }) });
                    throw new Exception("invalid search accepted");
                }
                catch (InvalidDataException) { }
            }
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
