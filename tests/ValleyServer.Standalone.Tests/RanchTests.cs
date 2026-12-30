using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

internal static class RanchTests
{
    private static WorldSnapshot Seed()
    {
        var farm = StandardBundles.WithDefinitions(InitialWorld.Create(new(1, 0, 3, 1200)));
        return farm with { Locations = farm.Locations.AddRange(new LocationDefinition[]
        {
            new("ScienceHouse", 32, 25, false, Region: WeatherRegion.Town),
            new("AnimalShop", 35, 20, false, Region: WeatherRegion.Farm)
        }) };
    }

    private static async Task Stock(ServerEngine e, string id, int required)
    {
        var bag = Backpack(await Snapshot(e));
        int need = required - bag.Slots.Sum(i => i?.DefinitionId == id ? i.Quantity : 0);
        foreach (bool empty in new[] { false, true })
            for (int i = 0; i < bag.Slots.Length && need > 0; i++)
            {
                var item = bag.Slots[i];
                if ((item == null) != empty || item != null && item.DefinitionId != id) continue;
                int amount = Math.Min(99 - (item?.Quantity ?? 0), need);
                if (amount > 0) await Grant(e, i, id, amount);
                need -= amount;
            }
        Require(need == 0, $"space for {id}");
    }

    private static async Task Dawn(ServerEngine e, Guid p, int nights)
    {
        for (int i = 0; i < nights; i++)
        {
            await e.DrainOutboundAsync(p);
            await Morning(e);
        }
        for (int tick = 0; tick < 18; tick++) await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
        Require((await Snapshot(e)).Calendar.TimeOfDay == 900, "shop hours");
        await e.DrainOutboundAsync(p);
    }

    public static async Task Well()
    {
        var seed = Seed();
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: seed);
        var p = await JoinFarm(e);
        await Credit(e, 1000);
        await Travel(e, p, "ScienceHouse", 8, 20);
        await Stock(e, "stone", 74);
        async Task<StartBuildingConstruction> Build()
        {
            var w = await Snapshot(e);
            return new(p, BuildingKind.Well, new(10, 10), (await Actor(e, p)).MovementEpoch, w.Wallet.Version)
                { ExpectedBackpackVersion = Backpack(w).Version, VisibleSlots = 12 };
        }
        var before = await Snapshot(e);
        await RejectWith(e, await Build(), ErrorCode.InsufficientItems);
        Require((await Snapshot(e)).Wallet == before.Wallet && Backpack(await Snapshot(e)) == Backpack(before),
            "partial materials consumed");
        await Stock(e, "stone", 75);
        var order = await Build();
        await Apply(e, order);
        await RejectWith(e, order, ErrorCode.StaleEntity);
        var purchased = await Snapshot(e);
        var project = purchased.Entities!.Buildings.Single();
        Require(project is { Level: 0, RoomId: null, Project.DaysLeft: 2 } && project.Site().Count() == 9 &&
            purchased.Wallet.Balance(1) == 0 && !Backpack(purchased).Slots.Any(s => s?.DefinitionId == "stone") &&
            Backpack(purchased).Slots[0]!.Quantity == 10, "well footprint, cost or duration");
        await Grant(e, 2, "watering-can");
        await Apply(e, new SelectActiveItem(p, 2, Backpack(await Snapshot(e)).Version));
        await Travel(e, p, "Farm", 11, 13);
        async Task<RefillTool> Fill(int x, int y)
        {
            var actor = await Actor(e, p);
            return new(p, new(x, y), Backpack(await Snapshot(e)).Version, actor.PowerVersion, actor.MovementEpoch);
        }
        await RejectWith(e, await Fill(11, 12), ErrorCode.InvalidWaterSource);
        await Dawn(e, p, 2);
        await Travel(e, p, "Farm", 11, 13);
        var state = await Snapshot(e);
        var house = state.Entities!.Buildings.Single();
        Require(house is { Level: 1, RoomId: null, Project: null, Capacity: 0 } &&
            state.Locations.All(location => location.BuildingId != house.Id), "well created an interior");
        var epoch = (await Actor(e, p)).MovementEpoch;
        await RejectWith(e, new UpgradeBuilding(p, house.Id, house.Version, epoch, state.Wallet.Version), ErrorCode.CapacityExceeded);
        await RejectWith(e, new SetAnimalDoor(p, house.Id, house.Version, epoch, true), ErrorCode.InvalidObject);
        await RejectWith(e, await Fill(11, 10), ErrorCode.OutOfReach);
        await RejectWith(e, await Fill(11, 14), ErrorCode.InvalidWaterSource);
        var action = await Fill(11, 12);
        Require((await e.ExecuteAsync(action)).Kind == ResultKind.NoChange, "completed well rejected a full can");
        await Apply(e, new UseTool(p, new(11, 14), Backpack(state).Version, state.Players.Single(v => v.Id == 1).Vitals!.Version,
            (await Actor(e, p)).PowerVersion, epoch));
        action = await Fill(10, 12);
        await Apply(e, action);
        await RejectWith(e, action, ErrorCode.StaleInventory);
        Require(Backpack(await Snapshot(e)).Slots[2]!.Instance!.Charge == 6, "well did not refill the existing can");
        action = await Fill(11, 12);
        await Apply(e, new MoveBuilding(p, house.Id, house.Version, epoch, new(18, 10)));
        await RejectWith(e, action, ErrorCode.InvalidWaterSource);
        await Travel(e, p, "Farm", 19, 13);
        Require((await e.ExecuteAsync(await Fill(19, 12))).Kind == ResultKind.NoChange, "new well position not usable");
        await Apply(e, new DemolishBuilding(p, house.Id, house.Version + 1, (await Actor(e, p)).MovementEpoch));
        await RejectWith(e, await Fill(19, 12), ErrorCode.InvalidWaterSource);
        InitialWorld.Validate(await Snapshot(e));
        Invalid(state with { Entities = state.Entities with { Buildings = [house with { Level = 2 }] } });
    }

    public static async Task Construction()
    {
        foreach (var (kind, costs) in new[]
        {
            (BuildingKind.Coop, new[] { (4000, 300, 100), (10000, 400, 150), (20000, 500, 200) }),
            (BuildingKind.LivestockBarn, new[] { (6000, 350, 150), (12000, 450, 200), (25000, 550, 300) })
        })
        {
            var initial = Seed();
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: initial);
            var p = await JoinFarm(e);
            await Credit(e, 50000);
            var at = new Position(10, 10);
            for (int step = 0; step < 3; step++)
            {
                var (cost, wood, stone) = costs[step];
                await Travel(e, p, "ScienceHouse", 8, 20);
                await Stock(e, "wood", wood);
                var epoch = (await Actor(e, p)).MovementEpoch;
                ServerCommand Order(WorldSnapshot state, int slots = 12)
                {
                    if (step == 0) return new StartBuildingConstruction(p, kind, at, epoch, state.Wallet.Version)
                        { ExpectedBackpackVersion = Backpack(state).Version, VisibleSlots = slots };
                    var existing = state.Entities!.Buildings.Single();
                    return new UpgradeBuilding(p, existing.Id, existing.Version, epoch, state.Wallet.Version)
                        { ExpectedBackpackVersion = Backpack(state).Version, VisibleSlots = slots };
                }

                var before = await Snapshot(e);
                await RejectWith(e, Order(before), ErrorCode.InsufficientItems);
                var same = await Snapshot(e);
                Require(same.ItemFlows == before.ItemFlows && same.Wallet == before.Wallet &&
                    Backpack(same) == Backpack(before), "charged after missing stone");
                await Stock(e, "stone", stone);
                var ready = await Snapshot(e);
                await RejectWith(e, Order(before), ErrorCode.StaleInventory);
                await RejectWith(e, Order(ready, 1), ErrorCode.InsufficientItems);
                await Apply(e, Order(ready));
                await RejectWith(e, Order(ready), ErrorCode.StaleEntity);
                var work = await Snapshot(e);
                int duration = step == 0 ? 3 : 2;
                long money = ready.Wallet.Balance(1) - cost;
                Require(work.Wallet.Balance(1) == money && !Backpack(work).Slots.Any(i => i?.DefinitionId is "wood" or "stone")
                    && work.Entities!.Buildings.Single().Project is { } order && order.Paid == cost &&
                    order.DaysLeft == duration, $"payment {kind} phase {step} expected {money} after construction");
                InitialWorld.Validate(work);
                await Dawn(e, p, duration);
                var done = await Snapshot(e);
                var building = done.Entities!.Buildings.Single();
                Require(building.Level == step + 1 && building.Project == null && building.RoomId != null &&
                    building.Entrance == new Position(11, kind == BuildingKind.Coop ? 13 : 14) &&
                    building.Capacity == 4 * (step + 1), "ranch footprint, room or capacity");
                InitialWorld.Validate(done);
                await using var loaded = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = done });
                Require((await Snapshot(loaded)).Entities!.Buildings.Single() == building, "lost building after restart");
            }
        }
    }
}
