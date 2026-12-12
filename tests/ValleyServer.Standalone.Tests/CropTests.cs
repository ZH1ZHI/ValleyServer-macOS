using System.Collections.Immutable;
using ValleyServer.Standalone;

static class CropTests
{
    internal static readonly Position Tile = new(1, 2);
    internal static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    internal static async Task<SoilTile> Soil(ServerEngine e) => (await e.InspectAsync()).World.Entities!.Soil.Single();
    internal static InventoryState Bag(WorldSnapshot w) => w.Entities!.Inventories.Single(i => i.Id == "player:1");

    internal static async Task<Guid> Setup(ServerEngine e, string seed = "turnip-seed", string? fertilizer = null,
        WeatherKind weather = WeatherKind.Rain)
    {
        var day = (await e.InspectAsync()).World.Calendar.DayId;
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, weather, day, 0));
        var a = await SoilTests.Ready(e);
        Check((await e.ExecuteAsync(new TillSoil(a, Tile, 3, 0, 0, 1))).Kind == ResultKind.Applied, "till");
        if (fertilizer != null)
        {
            await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new(fertilizer, 1), 4, "test"));
            Check((await e.ExecuteAsync(new ApplyFertilizer(a, Tile, 5, 5, 1, 0))).Kind == ResultKind.Applied, "fertilize");
        }
        Check((await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new(seed, 1), fertilizer == null ? 4 : 6, "test")))
            .Kind == ResultKind.Applied, "grant seed");
        return a;
    }

    internal static async Task Next(ServerEngine e, WeatherKind kind = WeatherKind.Rain)
    {
        var day = (await e.InspectAsync()).World.Calendar.DayId;
        await e.SetWeatherForecastAsync(new(WeatherRegion.Farm, kind, day, 0));
        Check((await e.BeginDayTransitionAsync(new(day))).Kind == ResultKind.Applied, "next day");
    }

    public static async Task Field()
    {
        await using var engine = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await SoilTests.Ready(engine);
        var b = await FarmFixture.JoinFarm(engine, 2);
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 1, 0));
        var tiles = await engine.ApplyFarmToolsAsync(a, 1,
            [new(new(1, 1), null), new(new(2, 1), null), new(new(3, 1), null)], 12);
        Check(tiles.Length == 3 && tiles.All(t => t.IsWet), "row");
        await FarmFixture.Grant(engine, 5, "turnip-seed");
        await FarmFixture.Grant(engine, 6, "turnip-seed");
        await FarmFixture.Grant(engine, 7, "fertilizer", 3);

        async Task<CultivateFarm> Batch(FarmOperation op, string? id = null)
        {
            var state = await engine.InspectAsync();
            return new(a, state.OnlinePlayers.Single(p => p.SessionId == a).MovementEpoch, op,
                state.World.Entities!.Soil.OrderBy(t => t.Position.X).Select(t => new FarmTarget(t.Position, t.Version))
                    .ToImmutableArray(), 12, id);
        }
        async Task Rollback(CultivateFarm input, ErrorCode error)
        {
            var before = await FarmFixture.Snapshot(engine);
            int messages = (await engine.EventsAsync()).Length;
            await FarmFixture.RejectWith(engine, input, error);
            var after = await FarmFixture.Snapshot(engine);
            Check(before.Entities!.Soil.SequenceEqual(after.Entities!.Soil) && before.ItemFlows == after.ItemFlows &&
                Bag(before) == Bag(after) && messages == (await engine.EventsAsync()).Length, "partial field operation");
        }
        var fertilize = await Batch(FarmOperation.ApplyItem, "fertilizer");
        await Rollback(fertilize with { Targets = [fertilize.Targets[0], fertilize.Targets[0]] }, ErrorCode.InvalidPayload);
        await Rollback(fertilize with { ExpectedMovementEpoch = 0 }, ErrorCode.StaleUpdate);
        await FarmFixture.Apply(engine, fertilize);
        await Rollback(fertilize, ErrorCode.InsufficientItems);
        var clear = await Batch(FarmOperation.RemoveFertilizer);
        await Rollback(clear with { Targets = [clear.Targets[0], clear.Targets[1] with { SoilVersion = 0 }] },
            ErrorCode.StaleEntity);
        await FarmFixture.Apply(engine, clear with { Targets = [clear.Targets[2]] });

        var seed = await Batch(FarmOperation.ApplyItem, "turnip-seed");
        await Rollback(seed, ErrorCode.InsufficientItems);
        await FarmFixture.Grant(engine, 6, "turnip-seed");
        await Rollback(seed with { VisibleSlots = 6 }, ErrorCode.InsufficientItems);
        await FarmFixture.Apply(engine, seed);
        var planted = await FarmFixture.Snapshot(engine);
        Check(Bag(planted).Slots[5] == null && Bag(planted).Slots[6] == null &&
            planted.Entities!.Soil.Select(t => t.Crop!.ConsumptionId).Distinct().Count() == 3, "split seed sources");
        await Rollback(await Batch(FarmOperation.Harvest), ErrorCode.CropNotMature);
        for (int i = 0; i < 3; i++) await Next(engine);
        await FarmFixture.Travel(engine, a, "Farm");
        await FarmFixture.Travel(engine, b, "Farm");
        await FarmFixture.Apply(engine, new AcceptQuest(a, ObjectiveKind.Harvest, 4));
        var harvest = await Batch(FarmOperation.Harvest);
        // Two silver crops fit in slot 5, but the unfertilized final crop needs another slot.
        await Rollback(harvest with { VisibleSlots = 6 }, ErrorCode.InventoryFull);
        var rival = harvest with { SessionId = b, ExpectedMovementEpoch = (await FarmFixture.Actor(engine, b)).MovementEpoch };
        var results = await Task.WhenAll(engine.ExecuteAsync(harvest), engine.ExecuteAsync(rival));
        Check(results is [{ Kind: ResultKind.Applied }, { Kind: ResultKind.Rejected }], "race committed twice");
        var final = await FarmFixture.Snapshot(engine);
        var player = final.Players.Single(p => p.Id == 1);
        Check(player.Activity.Counter(PlayerStat.QuestsCompleted).Value == 1 &&
            player.Activity.Counter(PlayerStat.ItemsHarvested).Value == 3 && player.Quests.Single().Stage == QuestStage.Completed &&
            player.Skills[SkillKind.Farming].Experience == 24 && player.Activity.Collections[CollectionKind.Harvested]["turnip"].Count == 3,
            "multiple harvests lost quest, collection or XP");
        Check(Bag(final).Slots[5] is { Quantity: 2, Quality: ItemQuality.Silver } &&
            Bag(final).Slots[6] is { Quantity: 1, Quality: ItemQuality.Normal } &&
            final.ItemFlows!.Count(f => f.RuleReference.StartsWith("harvest:", StringComparison.Ordinal)) == 3,
            "harvest amounts or ledger");
        InitialWorld.Validate(final);
    }

    public static async Task Plant()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Setup(e);
        await e.ExecuteAsync(new SelectActiveItem(a, 5, 5));
        var request = new PlantCrop(a, Tile, 5, 6, 1, 0);
        var before = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(request with { SourceSlot = 0 })).Error == ErrorCode.InvalidSeed
            && (await e.ExecuteAsync(request with { Target = new(3, 2) })).Error == ErrorCode.InvalidSoil
            && (await e.ExecuteAsync(request with { ExpectedBackpackVersion = 4 })).Error == ErrorCode.StaleInventory
            && (await e.ExecuteAsync(request with { ExpectedMovementEpoch = 0 })).Error == ErrorCode.StaleUpdate
            && (await e.ExecuteAsync(request with { Target = new(7, 2) })).Error == ErrorCode.OutOfReach, "guards");
        Check((await e.ExecuteAsync(request)).Kind == ResultKind.Applied, "plant");
        var w = (await e.InspectAsync()).World;
        var flow = w.ItemFlows!.Last();
        var tile = w.Entities!.Soil.Single();
        Check(w.Revision == before.Revision + 1 && Bag(w) is { Version: 7, ActiveSlot: null } && Bag(w).Slots[5] == null
            && tile is { Version: 1, Crop: { GrowthDays: 0, Stage: 0, IsMature: false, PlantedDayId: 1 } }
            && flow.OperationId == tile.Crop.ConsumptionId && flow.RuleReference == "plant:Farm:1:2"
            && flow.Kind == ItemFlowKind.Consume && flow.Item.Quantity == 1, "single seed transaction");
        Check((await e.ExecuteAsync(request)).Error == ErrorCode.StaleEntity
            && (await e.ExecuteAsync(request with { ExpectedSoilVersion = 1 })).Error == ErrorCode.CropPresent, "duplicate");
        await e.ExecuteAsync(new SelectActiveItem(a, 2, 7));
        Check((await e.ExecuteAsync(new RemoveSoil(a, Tile, 8, 1, 0, 1, 1))).Error == ErrorCode.CropPresent, "protect crop");
    }

    public static async Task Race()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Setup(e);
        var b = await SoilTests.Ready(e, 2);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:2", 5, new("bean-seed", 1), 3, "test"));
        var results = await Task.WhenAll(e.ExecuteAsync(new PlantCrop(a, Tile, 5, 5, 1, 0)),
            e.ExecuteAsync(new PlantCrop(b, Tile, 5, 4, 1, 0)));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.StaleEntity)
            && (await e.EventsAsync()).Count(x => x.Payload is ItemsConsumed or CropPlanted) == 2, "single winner");
        await using var summer = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: InitialWorld.Create(new(1, 1, 1, 600)));
        var s = await Setup(summer);
        Check((await summer.ExecuteAsync(new PlantCrop(s, Tile, 5, 5, 1, 0))).Error == ErrorCode.OutOfSeason
            && Bag((await summer.InspectAsync()).World).Slots[5]!.Quantity == 1, "season rejection");
    }

    public static async Task Growth()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Setup(e, fertilizer: "fertilizer", weather: WeatherKind.Sunny);
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 7, 1, 1));
        await Next(e);
        Check((await Soil(e)) is { IsWet: true, Version: 3, Crop.GrowthDays: 0 }, "no retroactive rain");
        await Next(e, WeatherKind.Sunny);
        Check((await Soil(e)) is { IsWet: false, Version: 4, Crop: { GrowthDays: 1, Stage: 1, FertilizedDays: 1 } }, "one tile revision");
        await Next(e);
        await Next(e);
        Check((await Soil(e)).Crop is { Stage: 1, GrowthDays: 2, IsMature: false }, "multi-day stage");
        await Next(e);
        await Next(e);
        Check((await Soil(e)).Crop is { GrowthDays: 3, Stage: 2, MaturedDayId: 6, FertilizedDays: 3 }, "mature once");
        var facts = await e.EventsAsync();
        Check(facts.Count(x => x.Payload is CropGrowthAdvanced) == 3
            && facts.Count(x => x.Payload is CropMatured) == 1, "stop growing");
    }

    public static async Task Retry()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Setup(e, fertilizer: "retaining-soil");
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 7, 1, 1));
        await Next(e, WeatherKind.Sunny);
        await Next(e, WeatherKind.Sunny);
        store.Fail = true;
        Check((await e.BeginDayTransitionAsync(new(3))).Error == ErrorCode.StorageFailed
            && (await Soil(e)).Crop is { GrowthDays: 2, IsMature: false }
            && !(await e.EventsAsync()).Any(x => x.Payload is CropMatured), "draft hidden");
        var id = (await e.InspectAsync()).Transition!.TransitionId;
        store.Fail = false;
        await e.RetryDayTransitionAsync(new(id));
        var log = (await e.EventsAsync()).Where(x => x.CorrelationId == id).Select(x => x.Payload)
            .Where(x => x is DayTransitionSaveCompleted or CropGrowthAdvanced or CropMatured or DayStarted).ToArray();
        Check(log is [DayTransitionSaveCompleted, CropGrowthAdvanced, CropMatured, DayStarted]
            && store.Snapshot!.Entities!.Soil.Single().Crop is { MaturedDayId: 4, FertilizedDays: 0 }, "durable retry");
    }

    public static async Task Damage()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Setup(e, fertilizer: "fertilizer");
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 7, 1, 1));
        var tile = await Soil(e);
        var request = new ResolveCropDamage("Farm", Tile, 1, tile.Version, tile.Crop!.ConsumptionId, "bird");
        var before = (await e.InspectAsync()).World;
        Check((await e.ResolveCropDamageAsync(request with { Source = "" })).Error == ErrorCode.InvalidPayload
            && (await e.ResolveCropDamageAsync(request with { ExpectedDayId = 2 })).Error == ErrorCode.StaleEntity
            && (await e.ResolveCropDamageAsync(request with { ExpectedPlantingId = Guid.NewGuid() })).Error == ErrorCode.StaleEntity,
            "reject invalid or outdated rule");
        var race = await Task.WhenAll(e.ResolveCropDamageAsync(request), e.ResolveCropDamageAsync(request));
        var after = (await e.InspectAsync()).World;
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && after.Revision == before.Revision + 1
            && after.Entities!.Soil.Single() == (tile with { Crop = null, Version = 3 })
            && after.ItemFlows == before.ItemFlows && after.Players[0].Activity == before.Players[0].Activity,
            "destroy once, no harvest, preserve soil");
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 5, new("turnip-seed", 1), 8, "test"));
        await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 9, 1, 3));
        Check((await e.ResolveCropDamageAsync(request with { ExpectedSoilVersion = 4 })).Error == ErrorCode.StaleEntity
            && (await e.EventsAsync()).Count(x => x.Payload is CropEaten) == 1, "new planting protected");
        await e.SaveAsync();
        Check(store.Snapshot!.Entities!.Soil.Single() is { Version: 4, Crop: not null }, "saved replant");
    }

    public static Task Legacy()
    {
        var original = InitialWorld.Create();
        var entities = original.Entities!;
        var custom = new ItemDefinition("turnip", "Legacy tool", 1);
        var items = entities.ItemDefinitions.Where(d => d.Crop == null && d.Id != custom.Id).Append(custom).ToImmutableArray();
        var upgraded = InventoryModel.Upgrade(original with { SchemaVersion = 25, Entities = entities with { ItemDefinitions = items } });
        Check(upgraded.Entities!.ItemDefinitions.Contains(custom) && !upgraded.Entities.ItemDefinitions.Any(d => d.Id == "turnip-seed")
            && upgraded.Entities.ItemDefinitions.Any(d => d.Id == "bean-seed"), "skip incompatible seed");
        items = entities.ItemDefinitions.Select(d => d.Crop is { } rule ? d with { Crop = rule with { GiantYield = 0 } } : d).ToImmutableArray();
        upgraded = InventoryModel.Upgrade(original with { SchemaVersion = 26, Entities = entities with { ItemDefinitions = items } });
        Check(upgraded.Entities!.ItemDefinitions.Single(d => d.Id == "turnip-seed").Crop!.GiantYield == 12, "stock giant rule");
        return Task.CompletedTask;
    }

    public static async Task Persistence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "crop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var old = InitialWorld.Create();
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 25, Entities = old.Entities! with
                { ItemDefinitions = old.Entities.ItemDefinitions.Where(d => d.Crop == null).ToImmutableArray() } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await Setup(e, "bean-seed");
                await e.ExecuteAsync(new PlantCrop(a, Tile, 5, 5, 1, 0));
                await Next(e);
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var w = (await restored.InspectAsync()).World;
            var tile = w.Entities!.Soil.Single();
            var c = tile.Crop!;
            Check(c is { CropId: "bean", GrowthDays: 1, Stage: 1 }, "resume");
            foreach (var bad in new[] { c with { GrowthDays = 5 }, c with { Stage = 0 }, c with { ConsumptionId = Guid.NewGuid() },
                c with { MaturedDayId = 2 }, c with { FertilizedDays = 2 }, c with { PlayerId = 2 } })
            {
                try
                {
                    InitialWorld.Validate(w with { Entities = w.Entities with { Soil = [tile with { Crop = bad }] } });
                    throw new Exception("invalid crop accepted");
                }
                catch (InvalidDataException) { }
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
