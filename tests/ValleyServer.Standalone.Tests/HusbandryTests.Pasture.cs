using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

internal static partial class HusbandryTests
{
    private static readonly Position Exit = new(7, 9);
    private static WorldSnapshot Meadow(int count = 1, int time = 750, int season = 0, bool open = true,
        WeatherKind kind = WeatherKind.Sunny, bool egg = false)
    {
        var seed = Ready(count > 4 ? 3 : 1, new(1, season, 6, time));
        var weather = seed.Conditions.Regions[WeatherRegion.Farm];
        long day = seed.Calendar.DayId;
        var hens = Enumerable.Range(0, count).Select(n =>
            new AnimalState(new Guid(n + 42, 0, 0, new byte[8]), AnimalKind.WhiteChicken, Coop, day - 4, day, 4)
            {
                OwnerId = 1, Stall = n, LastProducedDayId = egg ? day : null,
                Produce = egg ? new(day, new("cc-176", 1)) : null
            }).ToImmutableArray();
        return seed with
        {
            Entities = seed.Entities! with
            {
                Buildings = seed.Entities.Buildings.Select(b => b with { AnimalDoorOpen = open }).ToImmutableArray(),
                Animals = hens
            },
            Conditions = seed.Conditions with { Regions = seed.Conditions.Regions.SetItem(WeatherRegion.Farm,
                weather with { Today = weather.Today with { Kind = kind } }) }
        };
    }

    private static Task TickPasture(ServerEngine e) => Apply(e, new AdvanceSimulation(TimeSpan.FromSeconds(7)));
    private static async Task Plant(ServerEngine e, Position point) =>
        await Host(e.SpreadGrassAsync(new("Farm", point, (await Snapshot(e)).Revision)));
    private static async Task Block(ServerEngine e, Position point) =>
        await Host(e.GenerateDebrisAsync(new("Farm", point, ResourceNodeKind.Rock, (await Snapshot(e)).Revision)));

    public static Task Pasture() => WithDisk(async store =>
    {
        var start = Meadow(2);
        var id = start.Entities!.Animals[0].Id;
        var food = new Position(9, 9);
        var rock = new Position(8, 9);
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: start))
        {
            await JoinFarm(e);
            await Block(e, rock);
            await Plant(e, food);
            var old = (await e.InspectAsync()).AnimalPositions.Single(a => a.AnimalId == id);
            await TickPasture(e);
            var inside = (await e.InspectAsync()).AnimalPositions;
            Require(inside.Count(a => a.LocationId == "Farm") == 1 &&
                inside.Single(a => a.AnimalId == id).Position == Exit, "one hen must emerge at the animal door at 08:00");
            await Host(e.MoveAnimalAsync(new(id, old.Token, "Farm", food)), ErrorCode.StaleEntity);
            for (int i = 0; i < 6; i++)
            {
                var before = (await e.InspectAsync()).AnimalPositions;
                await TickPasture(e);
                var after = (await e.InspectAsync()).AnimalPositions;
                Require(after.All(a => a.LocationId == "Farm" && a.Position != rock) &&
                    after.Select(a => a.Position).Distinct().Count() == 2, "walked through rock, stacked or failed to emerge");
                foreach (var n in after)
                {
                    var prev = before.Single(x => x.AnimalId == n.AnimalId);
                    if (prev.LocationId == "Farm") Require(Math.Abs(n.Position.X - prev.Position.X) +
                        Math.Abs(n.Position.Y - prev.Position.Y) <= 1, "skipped tile");
                }
            }
            var fed = await Snapshot(e);
            Require(fed.Entities!.Animals.Count(a => a.Fed && a.TroughSlot == null) == 1 &&
                fed.Entities.Resources.Single().Position == rock, "one grass tile cannot feed two hens");
            await e.CheckpointAsync("pasture");
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var view = await restored.InspectAsync();
        Require(view.AnimalPositions.All(a => a.LocationId == start.Entities.Buildings[0].RoomId)
            && view.World.Entities!.Animals.Count(a => a.Fed) == 1 &&
            view.World.Entities.Resources.Single().Position == rock, "restart must restore food and reset transient positions");
        await JoinFarm(restored);
        await Morning(restored);
        var morning = await restored.InspectAsync();
        Require(morning.World.Entities!.Animals.Single(a => a.Produce != null).Mood == 56 &&
            morning.World.Entities.Animals.All(a => !a.Fed), "grass meal did not settle once");
    });

    public static async Task Return()
    {
        foreach (var seed in new[] { Meadow(open: false), Meadow(season: 3), Meadow(kind: WeatherKind.Rain),
                     Meadow(kind: WeatherKind.Storm), Meadow(time: 1650), Meadow(time: 730) })
            await WithDisk(async store =>
            {
                await using var e = await ServerEngine.CreateAsync(store, initialWorld: seed);
                await JoinFarm(e);
                await TickPasture(e);
                Require((await e.InspectAsync()).AnimalPositions.All(a => a.LocationId != "Farm"), "outside during curfew");
            });
        await WithDisk(async store =>
        {
            var seed = Meadow(2, 1600, kind: WeatherKind.Wind);
            await using var e = await ServerEngine.CreateAsync(store, initialWorld: seed);
            var p = await JoinFarm(e);
            await Travel(e, p, "Farm", 7, 9);
            await TickPasture(e);
            Require((await e.InspectAsync()).AnimalPositions.All(a => a.LocationId != "Farm"), "walked through player");
            await Travel(e, p, "Farm", 6, 9);
            await TickPasture(e);
            await TickPasture(e);
            var door = new SetAnimalDoor(p, Coop, 1, (await Actor(e, p)).MovementEpoch, false);
            await RejectWith(e, door, ErrorCode.ResourceBusy);
            Require((await e.InspectAsync()).AnimalPositions.All(a => a.LocationId == "Farm"), "both animals outside");
            for (int i = 0; i < 10; i++) await TickPasture(e);
            Require((await e.InspectAsync()).AnimalPositions.All(a => a.LocationId != "Farm"), "return before 18:00");
            await Apply(e, door);
        });
        await WithDisk(async store =>
        {
            await using var e = await ServerEngine.CreateAsync(store, initialWorld: Meadow(time: 1630));
            await JoinFarm(e);
            await TickPasture(e);
            await TickPasture(e);
            await Block(e, Exit);
            for (int i = 0; i < 13; i++) await TickPasture(e);
            Require((await e.InspectAsync()).AnimalPositions.Single().LocationId != "Farm", "blocked exit stranded a hen");
        });
    }

    public static Task Starter() => WithDisk(async store =>
    {
        var seed = Meadow(time: 1000);
        var blocked = new Position(7, 10);
        var patch = new Position(7, 11);
        var options = new ServerOptions { FarmExclusions = [blocked], PastureSize = (8, 15), MaxFarmGrass = 2 };
        Require(ShopOffer.Find("grass-starter") is { UnitCost: 100 } offer &&
            offer.Available(seed.Entities!.ItemDefinitions.ToDictionary(x => x.Id)) &&
            RetailCatalog.UnitPrice("SeedShop", "grass-starter", false, ItemQuality.Normal, 6) == 100 &&
            RetailCatalog.UnitPrice("AnimalShop", "grass-starter", false, ItemQuality.Normal, 6) == 0 &&
            RetailCatalog.UnitPrice("SeedShop", "grass-starter", false, ItemQuality.Gold, 6) == 0, "grass counter");
        await using (var e = await ServerEngine.CreateAsync(store, options, seed))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Grant(e, 5, "grass-starter", 2);
            await Grant(e, 5, "grass-starter", id: 2);
            await Travel(e, a, "Farm", 6, 11);
            await Travel(e, b, "Farm", 8, 11);
            async Task<PlantGrassStarter> Place(Guid session)
            {
                var p = await Actor(e, session);
                return new(session, patch, 5, Backpack(await Snapshot(e), p.PlayerId).Version, p.MovementEpoch);
            }
            await Host(e.SpreadGrassAsync(new("Farm", blocked, (await Snapshot(e)).Revision)), ErrorCode.PositionBlocked);
            await Host(e.SpreadGrassAsync(new("Farm", new(8, 12), (await Snapshot(e)).Revision)), ErrorCode.PositionBlocked);
            await Host(e.SpreadGrassAsync(new("Farm", new(5, 15), (await Snapshot(e)).Revision)), ErrorCode.PositionBlocked);
            var order = await Place(a);
            await RejectWith(e, order with { Target = blocked }, ErrorCode.PositionBlocked);
            await RejectWith(e, order with { Target = new(36, 32) }, ErrorCode.OutOfReach);
            await RejectWith(e, order with { Target = new(6, 11) }, ErrorCode.PositionBlocked);
            await RejectWith(e, order with { SourceSlot = 4 }, ErrorCode.InsufficientItems);
            await RejectWith(e, order with { ExpectedMovementEpoch = 0 }, ErrorCode.StaleUpdate);
            await Apply(e, order);
            await RejectWith(e, order with { Target = new(7, 12) }, ErrorCode.StaleInventory);
            await RejectWith(e, await Place(b), ErrorCode.PositionBlocked);
            var planted = await Snapshot(e);
            Require(Backpack(planted).Slots[5]?.Quantity == 1 && Backpack(planted, 2).Slots[5]?.Quantity == 1 &&
                planted.Entities!.Resources.Single().Position == patch, "starter spent more than once");
            await Morning(e);
            var next = await Snapshot(e);
            Require(next.Entities!.Resources.Length == 2 && next.Entities.Resources.All(n => n.Position != blocked && n.Position.X < 8),
                "spread onto a fixed fixture");
            await Host(e.SpreadGrassAsync(new("Farm", new(5, 14), next.Revision)), ErrorCode.CapacityExceeded);
            await Travel(e, a, "Farm", 6, 14);
            await RejectWith(e, (await Place(a)) with { Target = new(5, 14) }, ErrorCode.CapacityExceeded);
            await Morning(e);
        }
        await using var restored = await ServerEngine.CreateAsync(store, options);
        var saved = await Snapshot(restored);
        Require(saved.Entities!.Resources.Length == 2 && Backpack(saved).Slots[5]?.Quantity == 1 &&
            saved.ItemFlows!.Count(row => row.RuleReference == "grass:plant") == 1, "growth beyond cap or another debit");
    });

    public static Task Scythe() => WithDisk(async store =>
    {
        var left = new Position(9, 12);
        var right = new Position(10, 12);
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Meadow()))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Plant(e, left);
            await Plant(e, right);
            await Travel(e, a, "Farm", 9, 11);
            await Travel(e, b, "Farm", 10, 11);
            var actor = await Actor(e, a);
            var other = await Actor(e, b);
            var seed = await Snapshot(e);
            var pair = seed.Entities!.Resources.OrderBy(g => g.Position.X)
                .Select(g => new GrassStroke(g.Position, g.Version, 3)).ToImmutableArray();
            Require(pair.Length == 2, "two grass patches");
            var stroke = new TrimPasture(a, actor.MovementEpoch, Backpack(seed).Version, pair);
            await RejectWith(e, stroke, ErrorCode.InvalidTool);
            await Host(e.IssueScytheAsync(a, actor.MovementEpoch, 12));
            Require((await e.IssueScytheAsync(a, actor.MovementEpoch, 12)).Kind == ResultKind.NoChange,
                "second scythe issued");
            await Host(e.IssueScytheAsync(b, other.MovementEpoch, 12));
            foreach (var player in new[] { actor, other })
            {
                var bag = Backpack(await Snapshot(e), player.PlayerId);
                int slot = Array.FindIndex(bag.Slots.ToArray(), s => s?.DefinitionId == "scythe");
                await Apply(e, new SelectActiveItem(player.SessionId, slot, bag.Version));
            }
            await RejectWith(e, stroke, ErrorCode.StaleInventory);
            stroke = stroke with { ExpectedBackpackVersion = Backpack(await Snapshot(e)).Version };
            await RejectWith(e, stroke with { ExpectedMovementEpoch = actor.MovementEpoch + 1 }, ErrorCode.StaleUpdate);
            await RejectWith(e, stroke with { Patches = [pair[0] with { Tile = new(69, 60) }] }, ErrorCode.OutOfReach);
            await RejectWith(e, stroke with { Patches = [pair[0], pair[0]] }, ErrorCode.InvalidPayload);
            await RejectWith(e, stroke with { Patches = [pair[0], pair[1] with { Remaining = 0 }] }, ErrorCode.InvalidPayload);
            await RejectWith(e, stroke with { Patches = [pair[0], pair[1] with { Version = 0 }] }, ErrorCode.StaleEntity);
            await RejectWith(e, stroke with { Harvests = default }, ErrorCode.InvalidPayload);
            await RejectWith(e, stroke with
            {
                VisibleSlots = 12,
                Harvests = Enumerable.Range(0, FarmToolEdit.MaxTargets - 1)
                    .Select(i => new FarmTarget(new(i, 3), 0)).ToImmutableArray()
            }, ErrorCode.InvalidPayload);
            await RejectWith(e, stroke with { VisibleSlots = 12, Harvests = [new(left, 0)] }, ErrorCode.InvalidSoil);
            Require((await Snapshot(e)).Entities!.Resources.All(node => node.GrassCuts == 0),
                "invalid crop partially trimmed grass");
            await Apply(e, stroke);
            await RejectWith(e, stroke with { SessionId = b, ExpectedMovementEpoch = other.MovementEpoch,
                ExpectedBackpackVersion = Backpack(await Snapshot(e), 2).Version }, ErrorCode.StaleEntity);
            await e.CheckpointAsync("trimmed pasture");
        }

        await using var restored = await ServerEngine.CreateAsync(store);
        var mid = await Snapshot(restored);
        Require(mid.Entities!.Resources.Length == 2 && mid.Entities.Resources.All(g => g.GrassCuts == 1),
            "mid-cut density lost");
        var bad = mid.Entities.Resources[0];
        Invalid(mid with { Entities = mid.Entities with { Resources = [bad with { GrassCuts = 4 }] } });
        Invalid(mid with { Entities = mid.Entities with { Resources = [bad with { Kind = ResourceNodeKind.Rock }] } });
        var session = await JoinFarm(restored);
        await Travel(restored, session, "Farm", 9, 11);
        var epoch = (await Actor(restored, session)).MovementEpoch;
        Require((await restored.IssueScytheAsync(session, epoch, 12)).Kind == ResultKind.NoChange, "issued twice after restart");
        var held = Backpack(await Snapshot(restored));
        int index = Array.FindIndex(held.Slots.ToArray(), s => s?.DefinitionId == "scythe");
        if (held.ActiveSlot != index) await Apply(restored, new SelectActiveItem(session, index, held.Version));
        for (byte next = 2; ; next--)
        {
            var before = await Snapshot(restored);
            var cuts = before.Entities!.Resources.Select(g => new GrassStroke(g.Position, g.Version, next)).ToImmutableArray();
            await Apply(restored, new TrimPasture(session, epoch, Backpack(before).Version, cuts));
            if (next == 0) break;
        }
        var cleared = await Snapshot(restored);
        Require(cleared.Entities!.Resources.IsEmpty && cleared.ItemFlows!.Count(f => f.RuleReference == "farm:scythe") == 2,
            "lost stroke or duplicate tools");
        await Plant(restored, left);
        InitialWorld.Validate(await Snapshot(restored));
    });

    public static Task Traffic() => WithDisk(async store =>
    {
        var seed = Meadow(12);
        var reserved = new Position(7, 10);
        await using var e = await ServerEngine.CreateAsync(store, new() { FarmExclusions = [reserved] }, seed);
        var p = await JoinFarm(e);
        HashSet<Guid> visited = [];
        for (var i = 0; i < 66; i++)
        {
            await TickPasture(e);
            await e.DrainOutboundAsync(p);
            var view = await e.InspectAsync();
            var outside = view.AnimalPositions.Where(x => x.LocationId == "Farm").ToArray();
            Require(outside.Select(x => x.Position).Distinct().Count() == outside.Length &&
                outside.All(a => Math.Abs(a.Position.X - Exit.X) <= 6 && Math.Abs(a.Position.Y - Exit.Y) <= 6 &&
                    a.Position != reserved && !seed.Entities!.Buildings.SelectMany(b => b.Site()).Contains(a.Position)),
                "shared, reserved or out-of-bounds pasture tile");
            visited.UnionWith(outside.Select(a => a.AnimalId));
        }
        Require(visited.Count == 12, $"only {visited.Count} residents had a turn");
        await TickPasture(e);
        Require((await e.InspectAsync()).AnimalPositions.All(x => x.LocationId != "Farm"), "late flock");
    });

    public static Task OutdoorCare() => WithDisk(async store =>
    {
        var seed = Meadow(egg: true);
        var hen = seed.Entities!.Animals.Single();
        var home = seed.Entities.Buildings[0];
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: seed);
        var player = await JoinFarm(e);
        await TickPasture(e);
        await Visit(e, player, hen);
        var epoch = (await Actor(e, player)).MovementEpoch;
        await RejectWith(e, new PetAnimal(player, hen.Id, hen.Version, epoch), ErrorCode.OutOfReach);
        await Apply(e, new CollectAnimalProduce(player, hen.Id, hen.Version, epoch, 5, Backpack(await Snapshot(e)).Version)
            { Method = AnimalCollection.Ground });
        await Grant(e, 6, "cc-178");
        await Travel(e, player, home.RoomId!, 9, 4);
        await Apply(e, new FeedAnimal(player, hen.Id, hen.Version + 1, (await Actor(e, player)).MovementEpoch,
            6, Backpack(await Snapshot(e)).Version) { TroughSlot = 3 });
        await Travel(e, player, "Farm", 6, 9);
        await Apply(e, new PetAnimal(player, hen.Id, hen.Version + 2, (await Actor(e, player)).MovementEpoch));
        await Plant(e, new(7, 10));
        for (int i = 0; i < 8; i++) await TickPasture(e);
        var w = await Snapshot(e);
        Require(Backpack(w).Slots[5]?.DefinitionId == "cc-176" && Backpack(w).Slots[6] == null &&
            w.Entities!.Resources.Length == 1 && w.Entities.Animals.Single() is { TroughSlot: 3, Petted: true, Fed: true },
            "prepaid trough was charged twice or egg disappeared");
    });
}
