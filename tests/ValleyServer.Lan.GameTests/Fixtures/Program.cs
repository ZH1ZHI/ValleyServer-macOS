using ValleyServer.Lan;
using ValleyServer.Standalone;
using System.Collections.Immutable;

// Test worlds are created only in new directories, using the same validation,
// checksums and generation manifest as the live server.
if (args is ["validate-contracts", var input])
{
    ContractFixtures.Validate(input);
    return;
}
if (args.Length != 2 || Directory.Exists(args[1])) throw new ArgumentException("Expected CASE and a new data directory");
var world = LobbySnapshot.NewFarm(args[0] is "separate" or "smith-separate" or "retail-separate" or "carpenter-separate" or "animal-separate" or "passenger-bus-separate" ? WalletMode.Separate : WalletMode.Shared, playerCount: 2);
// Farm starts dry, has rain on day 3, then wind. Town starts with rain.
var id = Guid.Parse("00000000-0000-0000-0000-000000000140");
world = world with
{
    WorldId = id,
    Conditions = DailyConditions.Create(id, 1),
    Calendar = world.Calendar with { TimeOfDay = args[0] is "forced" or "mixed" ? 2530 : 600 }
};
if (args[0] is "power-copper" or "power-steel" or "power-gold" or "power-iridium")
{
    var tier = SmithUpgrade.Tiers.Single(t => args[0] == "power-" + t.Metal).Tier;
    var inventories = world.Entities!.Inventories.Select(b =>
    {
        if (!b.Id.StartsWith("player:", StringComparison.Ordinal)) return b;
        bool water = b.Id == "player:2";
        int slot = water ? 3 : 2;
        var tool = b.Slots[slot]!;
        return b with { ActiveSlot = slot, Slots = b.Slots.SetItem(slot, tool with
        {
            Instance = tool.Instance! with
            {
                UpgradeLevel = tier, Charge = water ? SmithUpgrade.CanCapacity(tier) : null
            }
        }) };
    });
    world = world with
    {
        Revision = 25,
        Players = world.Players.Select(p => p with { ResumePosition = new(60, 17.25), Facing = 2 }).ToImmutableArray(),
        Entities = world.Entities with { Inventories = inventories.ToImmutableArray() }
    };
}
if (args[0] is "smith" or "smith-menu" or "smith-separate" or "smith-axes")
{
    var supplies = world.Entities!.Inventories.Select(b =>
    {
        if (!b.Id.StartsWith("player:", StringComparison.Ordinal)) return b;
        var slots = b.Slots.SetItem(8, new("cc-334", 3)).SetItem(9, new("cc-334", 2));
        if (args[0] == "smith-axes")
            slots = slots.SetItem(6, new("axe", 1, Instance: new(Guid.NewGuid())))
                .SetItem(7, new("pickaxe", 1, Instance: new(Guid.NewGuid())));
        return b with { Slots = slots };
    });
    world = world with
    {
        Calendar = world.Calendar with { TimeOfDay = 930 }, Revision = 25,
        Wallet = world.Wallet with { Version = 1, Gold = args[0] == "smith-separate"
            ? world.Wallet.Gold.Add(1, 2000).Add(2, 2000) : world.Wallet.Gold.Add(0, 4000) },
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "Blacksmith", ResumePosition = new(2 + p.Id, 15.25) }).ToImmutableArray(),
        Entities = world.Entities with { Inventories = supplies.ToImmutableArray() }
    };
}
if (args[0] is "fish-counter" or "smith-counter")
{
    bool fish = args[0] == "fish-counter";
    var buyer = world.Players[0];
    world = world with
    {
        Calendar = world.Calendar with { Day = 2, TimeOfDay = 1230 },
        Conditions = DailyConditions.Create(id, 2), Shop = ShopState.Fresh(2),
        Revision = world.Revision + 1,
        Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = world.Wallet.Gold.Add(0, 500) },
        Players = world.Players.SetItem(0, buyer with
        {
            ResumeLocationId = fish ? "FishShop" : "Blacksmith",
            ResumePosition = fish ? new(5, 6.25) : new(3, 15.25),
            Skills = fish ? buyer.Skills.SetItem(SkillKind.Fishing, new(380, 2, 1)) : buyer.Skills
        })
    };
}
if (args[0] == "scythe")
{
    world = world with
    {
        Entities = world.Entities! with
        {
            Resources = world.Entities.Resources
                .Add(new("Farm", new(60, 18), ResourceNodeKind.Grass, 1, world.Revision))
                .Add(new("Farm", new(61, 18), ResourceNodeKind.Grass, 1, world.Revision) { GrassCuts = 2 })
        }
    };
}
if (args[0] is "grass-starter" or "grass-bag")
{
    world = world with
    {
        Calendar = world.Calendar with { TimeOfDay = 930 }, Revision = 25,
        Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.Add(0, 500) },
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "SeedShop", ResumePosition = new(3 + p.Id, 19.25) }).ToImmutableArray()
    };
}
if (args[0] is "retail" or "retail-separate")
{
    var inventories = world.Entities!.Inventories;
    var bag = inventories.Single(b => b.Id == InventoryModel.BackpackId(1));
    world = world with
    {
        Calendar = world.Calendar with { TimeOfDay = 1230 },
        Revision = world.Revision + 1,
        Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = world.Wallet.Gold.Add(world.Wallet.GoldOwner(1), 500) },
        Entities = world.Entities with { Inventories = inventories.Replace(bag,
            bag with { Slots = bag.Slots.SetItem(9, new("turnip", 2)) }) },
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "SeedShop", ResumePosition = new(4, 19.25) })
    };
}
if (args[0] is "passenger-bus" or "passenger-bus-separate")
{
    // A morning after the vault is restored. Donation and overnight logic are tested separately.
    var slots = StandardBundles.All.Where(x => x.Room == 1).Take(4)
        .Concat(StandardBundles.All.Where(x => x.Room == 4))
        .ToImmutableDictionary(x => x.Id, x => Enumerable.Range(0, x.Needed).ToImmutableArray());
    long version = 2 + slots.Values.Sum(x => x.Length);
    world = world with
    {
        Revision = version + 2, Calendar = new(1, 0, 2, 950), Shop = ShopState.Fresh(2),
        Conditions = DailyConditions.Create(id, 2),
        Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = world.Wallet.Gold.Add(world.Wallet.GoldOwner(1), 1000) },
        TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture"))
            .Add(TravelProgress.Bus, new(TravelProgress.Enabled, 1, "vault")),
        Restoration = world.Restoration with { Version = version, ScrollDays = world.Restoration.ScrollDays.Add(1, 1),
            Readers = [1], Slots = slots, RestoredRooms = [4] },
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "BusStop", ResumePosition = new(17, 12.25) })
    };
}
if (args[0] is "mine-floor" or "mine-duo" or "mine-race")
{
    world = world with
    {
        Revision = world.Revision + 1,
        Calendar = world.Calendar with { TimeOfDay = 1100 },
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "Mine", ResumePosition = new(23, 10.25) }).ToImmutableArray()
    };
}
if (args[0] == "npc-day")
{
    // Keep both mornings dry so the change of day is the sole source of the new tile.
    var town = world.Conditions.Regions[WeatherRegion.Town];
    world = world with
    {
        Calendar = world.Calendar with { TimeOfDay = 850 },
        Conditions = world.Conditions with { Regions = world.Conditions.Regions.SetItem(WeatherRegion.Town,
            town with { Today = town.Today with { Kind = WeatherKind.Sunny },
                Forecast = town.Forecast with { Kind = WeatherKind.Sunny } }) }
    };
}
if (args[0] == "wizard-visit")
{
    world = world with
    {
        Revision = 2, Calendar = new(1, 0, 6, 1100), Shop = ShopState.Fresh(6),
        Conditions = DailyConditions.Create(id, 6),
        TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "town-introduction")),
        Restoration = new() { Version = 1, ScrollDays = ImmutableDictionary<long, long>.Empty.Add(1, 5) },
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "Forest", ResumePosition = new(5, 27.25), Facing = 0 })
    };
}
if (args[0] is "center-offer" or "center-build" or "vault-menu")
{
    // Isolate the menu from the earlier story and material gathering tests.
    var bag = world.Entities!.Inventories.Single(x => x.Id == "player:1");
    world = world with
    {
        Revision = 3,
        Calendar = new(1, 0, 2, 1000),
        Conditions = DailyConditions.Create(id, 2),
        Shop = ShopState.Fresh(2),
        TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture")),
        Restoration = world.Restoration with { Version = 2, ScrollDays = world.Restoration.ScrollDays.Add(1, 1), Readers = [1] },
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "Town", ResumePosition = new(53, 22.25) }),
        Entities = world.Entities with { Inventories = world.Entities.Inventories.Replace(bag,
            bag with { Slots = args[0] == "center-build"
                ? bag.Slots.SetItem(8, new("wood", 99)).SetItem(9, new("wood", 99))
                    .SetItem(10, new("stone", 99)).SetItem(11, new("cc-709", 10))
                : bag.Slots.SetItem(9, new("wood", 99)) }) }
    };
}
if (args[0] == "vault-menu")
{
    var slots = StandardBundles.All.Where(b => b.Id is 13 or 14 or 15 or 16)
        .ToImmutableDictionary(b => b.Id, b => Enumerable.Range(0, b.Needed).ToImmutableArray());
    world = world with
    {
        Revision = 19,
        Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.Add(0, 50000) },
        Restoration = world.Restoration with { Version = 2 + slots.Values.Sum(v => v.Length), Slots = slots }
    };
}
if (args[0] is "boat-repair" or "boat-ferry" or "dock-pair" or "sail-pair" or "greenhouse" or "cut-indoor")
{
    // The repair test starts before donating. The ferry test starts after the overnight repair.
    var date = new Calendar(2, 0, 15, 1200);
    var completed = StandardBundles.All.ToImmutableDictionary(b => b.Id,
        b => Enumerable.Range(0, b.Needed).ToImmutableArray());
    var bag = world.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(1));
    world = world with
    {
        Calendar = date, Conditions = DailyConditions.Create(id, date.DayId), Shop = ShopState.Fresh(date.DayId),
        Revision = 200,
        Restoration = new()
        {
            Readers = [1], ScrollDays = ImmutableDictionary<long, long>.Empty.Add(1, 5),
            Slots = completed, RestoredRooms = [0, 1, 2, 3, 4, 5], Version = 2 + completed.Sum(p => p.Value.Length)
        },
        TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "fixture"))
            .Add(TravelProgress.Bus, new(TravelProgress.Enabled, 1, "fixture")),
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "FishShop", ResumePosition = new(4, 4.25), Facing = 0 }),
        Entities = world.Entities with
        {
            Resources = LobbySnapshot.InitialForage(world.Locations, date, 200),
            Inventories = world.Entities.Inventories.Replace(bag, bag with
            {
                Slots = bag.Slots.SetItem(9, new(StandardBundles.ItemId(709), 200))
                    .SetItem(10, new(StandardBundles.ItemId(337), 5)).SetItem(11, new(StandardBundles.ItemId(787), 5))
            })
        }
    };
    if (args[0] is "dock-pair" or "sail-pair")
        world = world with
        {
            Restoration = world.Restoration with
            {
                Readers = [1, 2], ScrollDays = world.Restoration.ScrollDays.Add(2, 5),
                Version = world.Restoration.Version + 2
            },
            Players = world.Players.SetItem(1, world.Players[1] with
                { ResumeLocationId = "FishShop", ResumePosition = new(4, 4.25), Facing = 0 })
        };
    if (args[0] is "boat-ferry" or "sail-pair")
        world = world with
        {
            Restoration = world.Restoration with
                { Repairs = [337, 709, 787], FerryReady = true, Version = world.Restoration.Version + 3 },
            Entities = args[0] == "boat-ferry" ? world.Entities : world.Entities with
                { Inventories = world.Entities.Inventories.Select(i => i.Id == bag.Id ? bag : i).ToImmutableArray() },
            Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.Add(0, 2500) },
            TeamFlags = world.TeamFlags.Add(TravelProgress.Ferry, new(TravelProgress.Enabled, 1, "fixture"))
        };
}
if (args[0] == "center-scroll")
{
    world = world with
    {
        Revision = 1, Calendar = new(1, 0, 5, 1100), Shop = ShopState.Fresh(5),
        Conditions = DailyConditions.Create(id, 5),
        TeamFlags = world.TeamFlags.Add(TravelProgress.Center, new(TravelProgress.Enabled, 1, "town-introduction")),
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "Town", ResumePosition = new(53, 22.25), Facing = 0 })
    };
}
if (args[0] is "intro-probe" or "intro-complete")
{
    // This stable ID generates sunshine for both the farm region and town on day 5.
    var sunnyId = Guid.Parse("00000000-0000-0000-0000-000000000093");
    world = world with
    {
        WorldId = sunnyId,
        Calendar = new(1, 0, 5, 1000),
        Conditions = DailyConditions.Create(sunnyId, 5),
        Shop = ShopState.Fresh(5),
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "BusStop", ResumePosition = new(42, 24.25), Facing = 1 })
    };
    if (!world.TeamFlags.IsEmpty || world.Conditions.Regions.Values.Any(r => r.Today.Kind != WeatherKind.Sunny))
        throw new InvalidOperationException("Invalid intro preconditions.");
}
if (args[0] is "store" or "resident-gift" or "unavailable" or "town-tour" or "coast" or "inland")
{
    world = world with
    {
        Calendar = world.Calendar with { TimeOfDay = 1230 },
        Revision = world.Revision + 1,
        Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = world.Wallet.Gold.Add(0, 100) },
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = "Town", ResumePosition = new(44, 57.25) })
    };
    // The original client shows a note on the fish shop door on Spring 1.
    if (args[0] == "coast")
        world = world with { Calendar = world.Calendar with { Day = 2 },
            Conditions = DailyConditions.Create(id, 2), Shop = ShopState.Fresh(2) };
    if (args[0] == "unavailable")
        world = world with { Locations = world.Locations.RemoveAll(l => l.Id == "SeedShop") };
}
if (args[0] is "locked-center" or "locked-desert" or "locked-island" or "unticketed-desert" or "unticketed-island")
{
    var (map, x, y) = args[0] switch
    {
        "locked-center" => ("Town", 53, 22),
        "locked-desert" or "unticketed-desert" => ("BusStop", 29, 16),
        _ => ("Beach", 12, 37)
    };
    // Exercise progression gates while the player has enough money for either ticket.
    world = world with
    {
        Calendar = world.Calendar with { TimeOfDay = 1230 },
        Revision = world.Revision + 1,
        Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = world.Wallet.Gold.Add(0, 5000) },
        Players = world.Players.SetItem(0, world.Players[0] with
            { ResumeLocationId = map, ResumePosition = new(x, y + 0.25) })
    };
    if (args[0] is "unticketed-desert" or "unticketed-island")
    {
        var key = args[0] == "unticketed-desert" ? TravelProgress.Bus : TravelProgress.Ferry;
        world = world with { TeamFlags = world.TeamFlags.Add(key, new(TravelProgress.Enabled, 1, "fixture")) };
    }
}
// Positive route tests use the explicit practice unlocks, never the normal farm defaults.
if (args[0] is "town-tour" or "coast" or "inland" or "center-resume")
    world = world with { Revision = Math.Max(1, world.Revision),
        TeamFlags = LobbySnapshot.PracticeWorld(WalletMode.Shared, 2).TeamFlags };
if (args[0] == "center-resume")
    world = world with { Players = world.Players.SetItem(0, world.Players[0] with
        { ResumeLocationId = "CommunityCenter", ResumePosition = new(32, 23.25) }) };
// Reproduce the prior LAN layout on disk without keeping a generated save in git.
if (args[0] == "legacy")
{
    var entities = world.Entities!;
    world = world with
    {
        Revision = 0,
        Locations = world.Locations.Select(l => l with { ForageSites = default }).ToImmutableArray(),
        Entities = entities with
        {
            Resources = [],
            ItemDefinitions = entities.ItemDefinitions.Select(i => i.Id == "chest"
                ? i with { ChestCapacity = 8 } : i).ToImmutableArray(),
            Inventories = entities.Inventories.Select(i => i.Id == "chest:starter"
                ? i with { Slots = i.Slots[..8] } : i).ToImmutableArray()
        }
    };
}
if (args[0] == "woodlot")
{
    var bag = world.Entities!.Inventories.Single(b => b.Id == "player:1");
    var planted = new Position(59, 18);
    world = world with { Entities = world.Entities with
    {
        Inventories = world.Entities.Inventories.Replace(bag, bag with { Slots = bag.Slots
            .SetItem(9, new("wild-311", 1)).SetItem(10, new("tapper", 1)).SetItem(11, new("wild-309", 1)) })
    }};
    await using var e = await ServerEngine.CreateAsync(new FileSnapshotStore(args[1] + "-grove"), initialWorld: world);
    var session = Guid.NewGuid();
    await e.ExecuteAsync(new OpenSession(session));
    await e.ExecuteAsync(new JoinPlayer(session, 1));
    if ((await e.ExecuteAsync(new PlantTree(session, planted, 9, bag.Version, 0))).Kind != ResultKind.Applied)
        throw new Exception("fixture pine");
    for (int i = 0; i < 224; i++)
    {
        await e.DrainOutboundAsync(session);
        var snapshot = await e.InspectAsync();
        var player = snapshot.OnlinePlayers.Single();
        var tree = snapshot.World.Entities!.Trees.Single();
        long day = snapshot.World.Calendar.DayId;
        if (tree.IsMature && tree.Tap == null)
        {
            if (player.LocationId != "Farm" || player.Position != new Position(60, 17))
                await e.ExecuteAsync(new ChangePlayerLocation(session, "Farm", new(60, 17), 2, player.MovementEpoch));
            var epoch = (await e.InspectAsync()).OnlinePlayers.Single().MovementEpoch;
            long version = snapshot.World.Entities.Inventories.Single(b => b.Id == bag.Id).Version;
            if ((await e.ExecuteAsync(new UseTapper(session, planted, TapAction.Attach, tree.Version, version, epoch, 12)))
                .Kind != ResultKind.Applied) throw new Exception("fixture tapper");
        }
        if (tree.Tap?.Remaining(tree.SeedId, day) == 0) break;
        if ((await e.BeginDayTransitionAsync(new(day))).Kind != ResultKind.Applied)
            throw new Exception("fixture forest night");
    }
    world = (await e.InspectAsync()).World;
    world = world with { Players = world.Players.Select(p => p with
        { ResumeLocationId = "Farm", ResumePosition = new(59 + p.Id, 17) }).ToImmutableArray() };
}
if (args[0] == "orchard")
{
    // Start from real planting and settlement operations so the baseline
    // includes the seed ledger, a mature tree and an unconsumed sapling.
    var bag = world.Entities!.Inventories.Single(b => b.Id == "player:1");
    var date = new Calendar(1, 1, 1, 600);
    world = world with
    {
        Calendar = date, Conditions = DailyConditions.Create(id, date.DayId), Shop = ShopState.Fresh(date.DayId),
        Entities = world.Entities with
        {
            Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision),
            Inventories = world.Entities.Inventories.Replace(bag, bag with
                { Slots = bag.Slots.SetItem(9, new("sapling-633", 2)).SetItem(10, null) })
        }
    };
    await using var e = await ServerEngine.CreateAsync(new FileSnapshotStore(args[1] + "-season"), initialWorld: world);
    var session = Guid.NewGuid();
    await e.ExecuteAsync(new OpenSession(session));
    await e.ExecuteAsync(new JoinPlayer(session, 1));
    if ((await e.ExecuteAsync(new PlantTree(session, new(59, 18), 9, bag.Version, 0))).Kind != ResultKind.Applied)
        throw new Exception("fixture orchard planting");
    for (long day = date.DayId; day < date.DayId + 30; day++)
    {
        await e.DrainOutboundAsync(session);
        if ((await e.BeginDayTransitionAsync(new(day))).Kind != ResultKind.Applied)
            throw new Exception("fixture orchard night");
    }
    world = (await e.InspectAsync()).World;
    world = world with { Players = world.Players.Select(p => p with
        { ResumeLocationId = "Farm", ResumePosition = new(59 + p.Id, 17) }).ToImmutableArray() };
}
if (args[0] == "mining")
{
    var bag = world.Entities!.Inventories.Single(b => b.Id == "player:1");
    world = world with
    {
        Revision = 1,
        Players = world.Players.Select(p => p with
        {
            ResumeLocationId = "UndergroundMine4", ResumePosition = new(18, 6.25),
            Mine = p.Mine with { ShaftDepth = 4, Version = 1 }
        }).ToImmutableArray(),
        Entities = world.Entities with
        {
            Inventories = world.Entities.Inventories.Replace(bag, bag with
            {
                Slots = bag.Slots.SetItem(0, new("ore", 23)).SetItem(1, new("stone", 25))
                    .SetItem(9, null).SetItem(10, null).SetItem(11, null)
            })
        }
    };
}
if (args[0] is "combat" or "sword" or "pursuit")
{
    world = world with
    {
        Revision = 1,
        Players = world.Players.Select(p => p with
        {
            ResumeLocationId = "UndergroundMine101", ResumePosition = new(7, 7.25),
            Mine = p.Mine with { ShaftDepth = 101, Version = 1 }
        }).ToImmutableArray()
    };
}
if (args[0] == "pursuit")
{
    var injured = world.Players[0];
    world = world with
    {
        Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.SetItem(0, 100) },
        Players = world.Players.SetItem(0, injured with { Vitals = injured.Vitals! with { Health = 2, Version = 1 } })
    };
}
if (args[0] == "elevator")
{
    world = world with
    {
        Revision = 1,
        Players = world.Players.Select(p => p with
        {
            ResumeLocationId = "Mine", ResumePosition = new(17, 4.25),
            Mine = p.Id == 1 ? p.Mine with { ShaftDepth = 100, Version = 1 } : p.Mine
        }).ToImmutableArray()
    };
}
if (args[0] == "passive")
{
    var bag = world.Entities!.Inventories.Single(b => b.Id == "player:1");
    world = world with { Entities = world.Entities with
    {
        Inventories = world.Entities.Inventories.Replace(bag, bag with
            { Slots = bag.Slots.SetItem(0, null).SetItem(9, new("bee-house", 2)).SetItem(10, new("lightning-rod", 2)) })
    }};
    await using var e = await ServerEngine.CreateAsync(new FileSnapshotStore(args[1] + "-cycles"), initialWorld: world);
    var p = Guid.NewGuid();
    await e.ExecuteAsync(new OpenSession(p));
    await e.ExecuteAsync(new JoinPlayer(p, 1));
    for (int i = 0; i < 2; ++i)
        if ((await e.ExecuteAsync(new PlaceObject(p, i + 9, new(60 + i, 18), bag.Version + i))).Kind != ResultKind.Applied)
            throw new Exception("fixture outdoor machine");
    var today = world.Conditions.Regions[WeatherRegion.Farm].Today;
    if ((await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Storm, today.DayId, today.Version))).Kind == ResultKind.Rejected)
        throw new Exception("fixture storm");
    for (int day = 1; day <= 4; day++)
    {
        await e.DrainOutboundAsync(p);
        if ((await e.BeginDayTransitionAsync(new(day))).Kind != ResultKind.Applied)
            throw new Exception("fixture production");
    }
    world = (await e.InspectAsync()).World;
    world = world with { Players = world.Players.Select(p => p with
        { ResumeLocationId = "Farm", ResumePosition = new(59 + p.Id, 17) }).ToImmutableArray() };
}
if (args[0] == "preserves")
{
    var bag = world.Entities!.Inventories.Single(b => b.Id == "player:1");
    world = world with { Entities = world.Entities with
    {
        Inventories = world.Entities.Inventories.Replace(bag, bag with
            { Slots = bag.Slots.SetItem(0, new("juice-Broccoli", 1)).SetItem(1, new("cc-613", 1))
                .SetItem(9, new("cc-454", 1)).SetItem(10, new("keg", 1)) })
    }};
    await using var e = await ServerEngine.CreateAsync(new FileSnapshotStore(args[1] + "-batch"), initialWorld: world);
    var p = Guid.NewGuid();
    await e.ExecuteAsync(new OpenSession(p));
    await e.ExecuteAsync(new JoinPlayer(p, 1));
    foreach (var (slot, raw, x) in new[] { (10, 9, 61), (11, 1, 60) })
    {
        var tile = new Position(x, 18);
        if ((await e.ExecuteAsync(new PlaceObject(p, slot, tile, bag.Version))).Kind != ResultKind.Applied)
            throw new Exception("fixture device");
        var entities = (await e.InspectAsync()).World.Entities!;
        bag = entities.Inventories.Single(b => b.Id == "player:1");
        var machine = entities.Objects.Single(o => o.Position == tile);
        if ((await e.ExecuteAsync(new InsertMachineInput(p, machine.Id, raw, bag.Version, machine.Version))).Kind != ResultKind.Applied)
            throw new Exception("fixture intake");
        bag = (await e.InspectAsync()).World.Entities!.Inventories.Single(b => b.Id == "player:1");
    }
    for (int day = 1; day <= 7; day++)
    {
        await e.DrainOutboundAsync(p);
        if ((await e.BeginDayTransitionAsync(new(day))).Kind != ResultKind.Applied)
            throw new Exception("fixture aging");
    }
    world = (await e.InspectAsync()).World;
    world = world with { Players = world.Players.Select(p => p with
        { ResumeLocationId = "Farm", ResumePosition = new(59 + p.Id, 17) }).ToImmutableArray() };
}
if (args[0] == "smelting")
{
    var bag = world.Entities!.Inventories.Single(b => b.Id == "player:1");
    world = world with { Entities = world.Entities with
    {
        Inventories = world.Entities.Inventories.Replace(bag, bag with
            { Slots = bag.Slots.SetItem(1, new("stone", 25)).SetItem(9, new("ore", 25)).SetItem(10, new("cc-382", 1)) })
    }};
}
if (args[0] is "ranch-supplies" or "carpenter-menu")
{
    var date = new Calendar(1, 0, 4, 900);
    world = world with
    {
        Revision = 200,
        Calendar = date, Conditions = DailyConditions.Create(id, 4), Shop = ShopState.Fresh(4),
        Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.Add(0, 12000) },
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "ScienceHouse", ResumePosition = new(7 + p.Id, 20.25) }).ToImmutableArray(),
        Entities = world.Entities! with
        {
            Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision),
            Inventories = world.Entities.Inventories.Select(b => b with
            {
                Slots = b.Slots.Select((s, i) => i >= (b.Id == "player:1" ? 5 : 9) ? null : s).ToImmutableArray()
            }).ToImmutableArray()
        }
    };
}
if (args[0] is "well-menu" or "barn-menu" or "carpenter-separate" or "upgrade-coop" or "upgrade-barn" or "deluxe-coop" or "deluxe-barn")
{
    var date = new Calendar(1, 0, 4, 900);
    int level = args[0].StartsWith("upgrade-") ? 1 : args[0].StartsWith("deluxe-") ? 2 : 0;
    var kind = args[0] == "well-menu" ? BuildingKind.Well :
        args[0].Contains("barn") ? BuildingKind.LivestockBarn : BuildingKind.Coop;
    var cost = Ranch.Next(kind, level)!;
    var house = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000171"),
        kind, new(60, 40), level, 1, null);
    var (width, height) = level == 0 ? (0, 0) : Ranch.RoomSize(kind, level);
    var inventories = world.Entities!.Inventories;
    var bag = inventories.Single(i => i.Id == "player:1");
    if (kind == BuildingKind.Well)
    {
        var user = inventories.Single(i => i.Id == "player:2");
        var can = user.Slots[3]!;
        inventories = inventories.Replace(user, user with { ActiveSlot = 3,
            Slots = user.Slots.SetItem(3, can with { Instance = can.Instance! with { Charge = 0 } }) });
    }
    var slots = new ItemStack?[bag.Slots.Length];
    if (kind == BuildingKind.Well) slots[2] = bag.Slots[2];
    int slot = 0;
    foreach (var (material, amount) in new[] { ("wood", cost.Wood + 10), ("stone", cost.Stone) })
        for (int left = amount; left > 0; left -= 99) slots[slot++] = new(material, Math.Min(99, left));
    world = world with
    {
        Revision = 200,
        Locations = level == 0 ? world.Locations : world.Locations.Add(new LocationDefinition(
            house.RoomId!, width, height, false, house.Id) { BuildingId = house.Id }),
        Calendar = date, Conditions = DailyConditions.Create(id, 4), Shop = ShopState.Fresh(4),
        Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.Add(world.Wallet.GoldOwner(1), cost.Gold + 3100) },
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "ScienceHouse", ResumePosition = new(7 + p.Id, 20.25) }).ToImmutableArray(),
        Entities = world.Entities with
        {
            Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision),
            Buildings = level > 0 ? [house] : [],
            Inventories = inventories.Replace(bag, bag with { Slots = slots.ToImmutableArray() })
        }
    };
}
if (args[0] == "well-layout")
{
    var well = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000171"),
        BuildingKind.Well, new(60, 40), 1, 1, null);
    var bags = world.Entities!.Inventories.Select(b =>
    {
        if (!b.Id.StartsWith("player:", StringComparison.Ordinal)) return b;
        var can = b.Slots[3]!;
        return b with { ActiveSlot = 3, Slots = b.Slots.SetItem(3, can with { Instance = can.Instance! with { Charge = 0 } }) };
    });
    world = world with
    {
        Revision = 200,
        Players = world.Players.Select(p => p with { ResumeLocationId = "Farm",
            ResumePosition = new(p.Id == 1 ? 61 : 65, 43.25) }).ToImmutableArray(),
        Entities = world.Entities with { Buildings = [well], Inventories = bags.ToImmutableArray() }
    };
}
if (args[0] is "incubation" or "incubator-input")
{
    var coop = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000171"),
        BuildingKind.Coop, new(50, 40), 2, 10, null);
    var bags = world.Entities!.Inventories.Select(b => b.Id is "player:1" or "player:2" ? b with
    {
        Slots = b.Slots.SetItem(8, b.Id == "player:1" ? new("cc-182", 2, ItemQuality.Gold) : new("cc-442", 1))
            .SetItem(9, new("cc-444", 1)), ActiveSlot = 8
    } : b);
    world = world with
    {
        Revision = 200,
        Locations = world.Locations.Add(new LocationDefinition(coop.RoomId!, 16, 10, false, coop.Id) { BuildingId = coop.Id }),
        Players = world.Players.Select(p => p with { ResumeLocationId = "Farm",
            ResumePosition = new(50 + p.Id, 43.25) }).ToImmutableArray(),
        Entities = world.Entities with { Buildings = [coop], Inventories = bags.ToImmutableArray() }
    };
}
if (args[0] is "breeding" or "calf-name")
{
    var barn = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000172"),
        BuildingKind.LivestockBarn, new(50, 40), 2, 10, null);
    // A regular successful evening roll, without forcing the engine's result.
    var date = new Calendar(1, 2, 5, 900);
    var cow = new AnimalState(Guid.Parse("01555555-0000-0000-0000-000000000111"), AnimalKind.WhiteCow,
        barn.Id, 1, date.DayId, 80, Fed: true, Petted: true) { OwnerId = 1, Stall = 0, Name = "Daisy" };
    world = world with
    {
        Revision = 200,
        Locations = world.Locations.Add(new LocationDefinition(barn.RoomId!, 22, 15, false, barn.Id) { BuildingId = barn.Id }),
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "Farm", ResumePosition = new(50 + p.Id, 44.25) }).ToImmutableArray(),
        Calendar = date, Conditions = DailyConditions.Create(id, date.DayId), Shop = ShopState.Fresh(date.DayId),
        Entities = world.Entities! with
        {
            Buildings = [barn], Animals = [cow], Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision)
        }
    };
    if (args[0] == "calf-name")
    {
        var calf = new AnimalState(Guid.Parse("abbadada-0000-0000-0000-000000000112"), AnimalKind.WhiteCow,
            barn.Id, date.DayId, date.DayId) { OwnerId = 1, Stall = 0, ParentId = cow.Id };
        world = world with { Entities = world.Entities with { Animals = [cow with { Stall = 1 }, calf] } };
    }
}
if (args[0] == "barn-tools")
{
    var barn = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000172"),
        BuildingKind.LivestockBarn, new(50, 40), 3, 10, null);
    var date = new Calendar(1, 0, 14, 900);
    AnimalState Resident(int slot, AnimalKind kind, int item, ItemQuality quality) =>
        new(Guid.NewGuid(), kind, barn.Id, 1, 14, 20, Produce: new(14, new($"cc-{item}", 1, quality)))
            { OwnerId = 2, Stall = slot, LastProducedDayId = 14 };
    var bag = world.Entities!.Inventories.Single(i => i.Id == "player:1");
    world = world with
    {
        Revision = 200,
        Locations = world.Locations.Add(new LocationDefinition(barn.RoomId!, 25, 15, false, barn.Id) { BuildingId = barn.Id }),
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "Farm", ResumePosition = new(50 + p.Id, 44.25) }).ToImmutableArray(),
        Calendar = date, Conditions = DailyConditions.Create(id, date.DayId), Shop = ShopState.Fresh(date.DayId),
        Entities = world.Entities with
        {
            Buildings = [barn], Animals = [Resident(0, AnimalKind.WhiteCow, 186, ItemQuality.Gold),
                Resident(1, AnimalKind.Sheep, 440, ItemQuality.Silver), Resident(2, AnimalKind.Goat, 436, ItemQuality.Iridium)],
            Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision),
            Inventories = world.Entities.Inventories.Replace(bag, bag with
            {
                Slots = bag.Slots.SetItem(7, null).SetItem(8, new("milk-pail", 1, Instance: new(Guid.NewGuid())))
                    .SetItem(9, new("shears", 1, Instance: new(Guid.NewGuid()))).SetItem(10, null).SetItem(11, null)
            })
        }
    };
}
if (args[0] is "layout" or "pasture" or "ranch" or "buy-animal" or "menu-chicken" or "animal-separate" or "animal-race")
{
    var house = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000171"),
        BuildingKind.Coop, new(60, 40), 1, 1, null) { AnimalDoorOpen = true };
    var barn = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000172"),
        BuildingKind.LivestockBarn, new(50, 40), 0, 1, new(4, 6000, 3));
    var date = new Calendar(1, 0, 4, 900);
    var hen = new AnimalState(Guid.Parse("01234567-0000-0000-0000-000000000173"), AnimalKind.WhiteChicken,
        house.Id, 1, 4, 4, Produce: new(4, new("cc-176", 1))) { OwnerId = 1, Stall = 0, LastProducedDayId = 4 };
    var bag = world.Entities!.Inventories.Single(i => i.Id == "player:1");
    world = world with
    {
        Revision = 200,
        Locations = world.Locations.Add(new LocationDefinition(house.RoomId!, 12, 10, false, house.Id) { BuildingId = house.Id }),
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "Farm", ResumePosition = new(60 + p.Id, 43.25) }).ToImmutableArray(),
        Calendar = date, Conditions = DailyConditions.Create(id, 4), Shop = ShopState.Fresh(4),
        Entities = world.Entities with
        {
            Buildings = [house, barn], Animals = [hen],
            Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision),
            Inventories = world.Entities.Inventories.Replace(bag, bag with
            {
                Slots = bag.Slots.SetItem(8, new("milk-pail", 1, Instance: new(Guid.NewGuid())))
                    .SetItem(9, new("shears", 1, Instance: new(Guid.NewGuid()))).SetItem(10, new("cc-178", 1)).SetItem(11, null)
            })
        }
    };
}
if (args[0] == "layout")
{
    var empty = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000172"),
        BuildingKind.LivestockBarn, new(60, 44), 1, 1, null);
    world = world with
    {
        Locations = world.Locations.Add(new LocationDefinition(empty.RoomId!, 18, 15, false, empty.Id) { BuildingId = empty.Id }),
        Entities = world.Entities! with { Buildings = [world.Entities.Buildings[0] with { AnimalDoorOpen = false }, empty] }
    };
}
if (args[0] == "pasture")
{
    var gate = Ranch.AnimalExit(world.Entities!.Buildings[0]);
    world = world with
    {
        Calendar = world.Calendar with { TimeOfDay = 1630 },
        Entities = world.Entities with { Resources = world.Entities.Resources.Add(new("Farm", gate, ResourceNodeKind.Grass, 4, 190)) },
        Players = world.Players.Select(p => p with
            { ResumePosition = new(p.Id == 1 ? 61 : 63, 43.25) }).ToImmutableArray()
    };
}
if (args[0] is "menu-duck" or "menu-rabbit" or "menu-cow" or "menu-goat" or "menu-sheep" or "menu-pig")
{
    var species = Ranch.Species.Single(s => s.Key == args[0][5..]);
    var house = new BuildingState(Guid.Parse("00000000-0000-0000-0000-000000000171"),
        species.House, new(60, 40), species.Tier, 1, null);
    var date = new Calendar(1, 0, 4, 900);
    var (width, height) = Ranch.RoomSize(house.Kind, house.Level);
    world = world with
    {
        Revision = 200,
        Locations = world.Locations.Add(new LocationDefinition(house.RoomId!, width, height, false, house.Id) { BuildingId = house.Id }),
        Calendar = date, Conditions = DailyConditions.Create(id, 4), Shop = ShopState.Fresh(4),
        Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.Add(0, 1900 + species.Price) },
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "AnimalShop", ResumePosition = new(11 + p.Id, 16.25) }).ToImmutableArray(),
        Entities = world.Entities! with
        {
            Buildings = [house], Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision)
        }
    };
}
if (args[0] == "animal-race")
{
    var hen = world.Entities!.Animals.Single();
    world = world with
    {
        Entities = world.Entities with
        {
            Animals = Enumerable.Range(0, 3).Select(i => hen with { Id = Guid.NewGuid(), Stall = i }).ToImmutableArray()
        }
    };
}
if (args[0] is "buy-animal" or "menu-chicken" or "animal-separate" or "animal-race")
    world = world with
    {
        Wallet = world.Wallet with { Version = 1, Gold = world.Wallet.Gold.Add(world.Wallet.GoldOwner(1), 2700) },
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "AnimalShop", ResumePosition = new(11 + p.Id, 16.25) }).ToImmutableArray()
    };
if (args[0] is "cut-crops" or "cut-rice" or "cut-wheat" or "cut-fiber" or "cut-full" or "cut-race" or "cut-indoor" or "cut-mixed" or "cut-mixed-full")
{
    bool indoor = args[0] == "cut-indoor";
    string location = indoor ? "Greenhouse" : "Farm";
    string seed = args[0] switch
    {
        "cut-rice" => "seed-273", "cut-wheat" => "seed-483", "cut-fiber" or "cut-indoor" => "seed-885", _ => "seed-477"
    };
    var entities = world.Entities!;
    var date = indoor ? world.Calendar :
        new Calendar(seed == "seed-273" ? 2 : 1, seed == "seed-483" ? 1 : 0, 1, 600);
    Position[] cells = indoor ? [new(10, 17), new(11, 17)] : [new(60, 18), new(61, 18)];
    Position Spawn(long player) => indoor ? new(9 + player, 18) : new(59 + player, 17);
    int days = entities.ItemDefinitions.Single(d => d.Id == seed).Crop!.StageDays.Sum();
    world = world with
    {
        Calendar = date, Conditions = DailyConditions.Create(id, date.DayId), Shop = ShopState.Fresh(date.DayId),
        Entities = entities with
        {
            Resources = LobbySnapshot.InitialForage(world.Locations, date, world.Revision),
            Soil = cells.Select(t => new SoilTile(location, t, date.DayId, !indoor, 0)).ToImmutableArray(),
            Inventories = entities.Inventories.Select(b =>
                b.Id == InventoryModel.BackpackId(1) && args[0] is not ("cut-full" or "cut-mixed-full")
                    ? b with { Slots = b.Slots.SetItem(9, null).SetItem(10, null) } :
                b.Id == InventoryModel.BackpackId(2)
                    ? b with { Slots = b.Slots.SetItem(9, new(seed, 2)).SetItem(10, null) } : b)
                .ToImmutableArray()
        }
    };
    if (indoor)
        world = world with { Players = world.Players.Select(p => p.Id == 1
            ? p with { ResumeLocationId = "Farm", ResumePosition = new(30, 16) }
            : p with { ResumeLocationId = location, ResumePosition = Spawn(p.Id) }).ToImmutableArray() };
    await using var e = await ServerEngine.CreateAsync(new FileSnapshotStore(args[1] + "-garden"), initialWorld: world);
    if (indoor)
    {
        var grower = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(grower));
        await e.ExecuteAsync(new JoinPlayer(grower, 1));
        if ((await e.IssueScytheAsync(grower, 0, 12)).Kind != ResultKind.Applied)
            throw new Exception("fixture scythe");
    }
    var session = Guid.NewGuid();
    await e.ExecuteAsync(new OpenSession(session));
    await e.ExecuteAsync(new JoinPlayer(session, 2));
    foreach (var tile in cells)
        if (!await e.ApplyFarmInputAsync(session, 0, tile, 0, seed, 12))
            throw new Exception("fixture scythe planting");
    for (long day = date.DayId; day < date.DayId + days; day++)
    {
        var farm = (await e.InspectAsync()).World.Conditions.Regions[WeatherRegion.Farm];
        await e.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Rain, day, farm.Today.Version));
        await e.DrainOutboundAsync(session);
        if ((await e.BeginDayTransitionAsync(new(day))).Kind != ResultKind.Applied)
            throw new Exception("fixture scythe night");
    }
    world = (await e.InspectAsync()).World;
    world = world with { Players = world.Players.Select(p => p with
        { ResumeLocationId = location, ResumePosition = Spawn(p.Id) }).ToImmutableArray() };
    if (args[0] is "cut-mixed" or "cut-mixed-full")
        world = world with
        {
            Entities = world.Entities! with
            {
                Resources = world.Entities.Resources
                    .Add(new("Farm", new(59, 18), ResourceNodeKind.Grass, 1, world.Revision))
                    .Add(new("Farm", new(59, 17), ResourceNodeKind.Grass, 1, world.Revision) { GrassCuts = 3 })
            }
        };
}
if (args[0] == "greenhouse")
{
    var bag = world.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(1));
    world = world with
    {
        Players = world.Players.Select(p => p with
            { ResumeLocationId = "Greenhouse", ResumePosition = new(9 + p.Id, 18) }).ToImmutableArray(),
        Entities = world.Entities with
        {
            Soil = [new("Greenhouse", new(10, 17), world.Calendar.DayId, false, 0)],
            Inventories = world.Entities.Inventories.Replace(bag, bag with { Slots = bag.Slots.SetItem(9, new("seed-802", 1)) })
        }
    };
}
if (args[0] == "field")
    world = world with { Entities = world.Entities! with
    {
        Soil = [new("Farm", new(60, 16), 1, true, 0), new("Farm", new(60, 18), 1, true, 0),
            new("Farm", new(61, 18), 1, true, 0)]
    }};
if (args[0] == "forage")
    world = world with { Players = world.Players.Select(p => p with
        { ResumePosition = new(55 + p.Id, 21) }).ToImmutableArray() };
if (args[0] == "separate")
    world = world with { Players = world.Players.Select(p => p with
        { ResumePosition = p.Id == 1 ? new(63, 17) : new(66, 17) }).ToImmutableArray() };
if (args[0] == "pair")
{
    var inventory = world.Entities!.Inventories;
    var eater = inventory.Single(b => b.Id == "player:1");
    inventory = inventory.Replace(eater, eater with { Slots = eater.Slots.SetItem(9, new("turnip", 2)) });
    var bag = inventory.Single(b => b.Id == "player:2");
    var can = bag.Slots[3]!;
    var dry = can with { Instance = can.Instance! with { Charge = 0 } };
    world = world with
    {
        Players = world.Players.Select(p => p with
            { ResumePosition = p.Id == 1 ? new(63, 17) : new(71, 27) }).ToImmutableArray(),
        Entities = world.Entities with { Inventories = inventory.Replace(bag,
            bag with { ActiveSlot = 3, Slots = bag.Slots.SetItem(3, dry) }) }
    };
}
if (args[0] == "birthday")
{
    var birthday = new Calendar(1, 0, 26, 1000);
    var conditions = DailyConditions.Create(id, birthday.DayId);
    var npc = ResidentSchedule.ResidentAt("SeedShop", birthday, conditions)!;
    var entities = world.Entities!;
    world = world with
    {
        Revision = 5, Calendar = birthday, Conditions = conditions, Shop = ShopState.Fresh(birthday.DayId),
        Bonds = [new(1, Partner.Npc(npc.Key), Version: 2, Points: 20, LastGiftDay: 25, WeeklyGifts: 2)],
        Entities = entities with { Inventories = entities.Inventories.Select(b =>
            b.Id == InventoryModel.BackpackId(1)
                ? b with { Slots = b.Slots.SetItem(0, new("turnip", 10, ItemQuality.Gold)) } : b).ToImmutableArray() }
    };
}
if (args[0] == "mailbox-full")
{
    var entities = world.Entities!;
    world = world with { Entities = entities with
    {
        Inventories = entities.Inventories.Select(b => b.Id == InventoryModel.BackpackId(2)
            ? b with { Slots = b.Slots.SetItem(0, new("wood", 99)).SetItem(9, new("turnip", 1)) } : b).ToImmutableArray()
    }};
}
if (args[0] == "resident")
    world = world with { Calendar = world.Calendar with { TimeOfDay = 1000 } };
if (args[0] == "craft")
{
    var entities = world.Entities!;
    world = world with { Entities = entities with
    {
        Inventories = entities.Inventories.Select(b => b.Id == InventoryModel.BackpackId(1)
            ? b with { Slots = b.Slots.SetItem(0, new("wood", 95)) } : b).ToImmutableArray()
    }};
}
if (args[0] is "machines" or "workshop")
{
    var entities = world.Entities!;
    world = world with { Entities = entities with
    {
        // Exercise the original short recipe on a pre-extension farm.
        ItemDefinitions = entities.ItemDefinitions.RemoveAll(d => Workshop.Flavors.ContainsKey(d.Id)),
        Inventories = entities.Inventories.Select(b => b.Id == InventoryModel.BackpackId(1)
            ? b with { Slots = b.Slots.SetItem(9, new("turnip", 2)) } : b).ToImmutableArray()
    }};
}
if (args[0] == "contracts") await ContractFixtures.Create(args[1], world);
else await new FileSnapshotStore(args[1]).WriteAsync(Guid.NewGuid(), world);
