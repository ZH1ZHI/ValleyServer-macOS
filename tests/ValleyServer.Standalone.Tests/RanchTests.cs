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
