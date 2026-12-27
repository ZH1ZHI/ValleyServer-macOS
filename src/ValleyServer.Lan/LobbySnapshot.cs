using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Only expose public lobby data. Inventories, progress and per-session state stay in the engine.
internal sealed record ResumePoint(int Day, string Location, Position Tile);
internal sealed record FarmhandPreview(long Id, string Name, string Home, int Facing, long ProfileVersion = 0, ResumePoint? Resume = null, int Health = 100, int MaxHealth = 100);
internal sealed record LobbySnapshot(Calendar Calendar, ImmutableArray<FarmhandPreview> Players)
{
    public const int DefaultPlayers = 4;
    public const int MaxPlayers = InitialWorld.MaxInitialPlayers;

    // Keep existing 1–4 player layouts. In the larger cabin roster the east
    // beds move one tile to the right, leaving aisles at columns 3 and 8.
    private static readonly ImmutableArray<Position> Beds =
        [new(5, 5), new(9, 5), new(5, 9), new(9, 9), new(2, 5), new(7, 5), new(2, 9), new(7, 9)];
    internal static Position Bed(int index, int count)
    {
        if (count <= 2) return new(5 + 4 * index, 7);
        var spot = Beds[index];
        return count > 4 && spot.X == 9 ? spot with { X = 10 } : spot;
    }

    // Vanilla clients have no UI for repairing a broken hoe or watering can.
    public static Task<ServerEngine> OpenAsync(ISnapshotStore store, WorldSnapshot initialWorld) =>
        ServerEngine.CreateAsync(store, new ServerOptions
        {
            // A loaded save can be extended to add the greenhouse later.
            FarmExclusions = FarmScene.FixedFarmTiles(greenhouse: true, cabin: true)
                .Concat(Travel.FarmArrivals).ToImmutableHashSet(),
            // Bound overnight spreading and the resulting full-map introduction.
            PastureSize = (ClientMap.Supported["Farm"].Width, ClientMap.Supported["Farm"].Height),
            MaxFarmGrass = 256,
            ReusableFarmTools = true, UseRosterCapacity = true, MaxPlayers = LobbySnapshot.MaxPlayers
        }, initialWorld);

    // Caller holds the LAN directory lock. Only --extend-farm updates the old
    // six-use starter definition. Keep the charge and identity of every can.
    // The store validates and retains the previous snapshot.
    public static async Task ExtendMapsAsync(ISnapshotStore store, bool supplies = false)
    {
        var load = await store.LoadWithMetadataAsync();
        if (load.Recovered) throw new InvalidDataException("Restore a verified backup before extending this world.");
        if (load.World is not { } world) return;
        var upgraded = StandardBundles.WithDefinitions(world);
        var additions = ClientMap.Supported.Values.OrderBy(m => m.Id, StringComparer.Ordinal)
            .Where(m => !world.Locations.Any(l => l.Id == m.Id)).ToArray();
        var locations = world.Locations.AddRange(additions.Select(m =>
            new LocationDefinition(m.Id, m.Width, m.Height, false, Region: m.Region,
                WaterSource: m.Id == "Greenhouse" ? new(10, 7) : null)));
        bool changed = false;
        if (supplies)
        {
            var catalog = upgraded.Entities!.ItemDefinitions;
            if (catalog.FirstOrDefault(item => item.Id == "watering-can") is
                { Name: "Sample watering can", WaterCapacity: 6 } oldCan)
            {
                upgraded = upgraded with { Entities = upgraded.Entities with
                {
                    ItemDefinitions = catalog.Replace(oldCan, oldCan with { WaterCapacity = StarterWaterCapacity })
                } };
            }
            for (int i = 0; i < locations.Length; i++)
            {
                var l = locations[i];
                var sites = l.ForageSites.IsDefault ? ImmutableArray<ForageSite>.Empty : l.ForageSites;
                var extra = ClientMap.FarmSupplies(l.Id).Where(site => l.Contains(site.Tile) &&
                    !sites.Any(existing => existing.Tile == site.Tile) && l.WaterSource != site.Tile &&
                    !world.Entities!.Resources.Any(r => r.LocationId == l.Id && r.Position == site.Tile)).ToArray();
                if (extra.Length == 0) continue;
                locations = locations.SetItem(i, l with { ForageSites = sites.AddRange(extra) });
                changed = true;
            }
        }
        if (!changed && additions.Length == 0 && ReferenceEquals(upgraded, world)) return;
        if (!world.Locations.Any(l => l.Id == "Farm") || !world.Locations.Any(l => l.Id == "Cabin"))
            throw new InvalidDataException("Expected a LAN world with a farm and cabin.");
        var expanded = upgraded with
        {
            Revision = checked(world.Revision + 1),
            Locations = locations
        };
        await store.WriteAsync(Guid.NewGuid(), expanded);
        Console.WriteLine($"Added {additions.Length} maps to {world.WorldId} at revision {expanded.Revision}.");
    }

    // Existing saves keep their resume positions. These outdoor spawns are for new LAN worlds only.
    // The unmodified client fills an ordinary can to 40. Installed farms
    // continue to use their own item definitions until explicitly extended.
    internal const int StarterWaterCapacity = SmithUpgrade.BaseWater;

    public static WorldSnapshot NewFarm(WalletMode mode = WalletMode.Shared, int playerCount = DefaultPlayers)
    {
        var world = StandardBundles.WithDefinitions(InitialWorld.Create(playerCount: playerCount));
        if (mode == WalletMode.Separate)
            world = world with { Revision = world.Revision + 1, Wallet = world.Wallet with { Mode = mode, Version = 1 } };
        var locations = ClientMap.NewLocations(world.Locations);
        var starter = world.Entities!.Chests.Single(c => c.Id == "starter").InventoryId;
        var backpacks = world.Players.Select(p => InventoryModel.BackpackId(p.Id)).ToHashSet();
        long revision = Math.Max(1, world.Revision);
        return world with
        {
            Revision = revision,
            Locations = locations,
            Entities = world.Entities! with
            {
                Resources = world.Entities.Resources.AddRange(InitialForage(locations, world.Calendar, revision)),
                ItemDefinitions = world.Entities.ItemDefinitions.Select(item => item.Id switch
                {
                    "turnip" or "bean" => item with { Food = new(11, 25) },
                    // Crops already in a save use their persisted stage lengths.
                    "turnip-seed" => item with { Crop = new("turnip", [0], [1, 1, 1, 1]) },
                    "bean-seed" => item with { Crop = new("bean", [0], [1, 1, 1, 3, 4], RegrowDays: 3) },
                    "chest" => item with { ChestCapacity = ChestTransfer.Limit },
                    "watering-can" => item with { WaterCapacity = StarterWaterCapacity },
                    _ => item
                }).ToImmutableArray(),
                Inventories = world.Entities.Inventories.Select(bag => bag.Id switch
                {
                    var id when id == starter => bag with
                    {
                        Slots = bag.Slots.AddRange(Enumerable.Repeat<ItemStack?>(null, ChestTransfer.Limit - bag.Slots.Length))
                    },
                    var id when backpacks.Contains(id) => bag with { Slots = bag.Slots
                        .SetItem(2, new("tool", 1, Instance: new(Guid.NewGuid())))
                        .SetItem(3, new("watering-can", 1, Instance: new(Guid.NewGuid(), Charge: StarterWaterCapacity)))
                        .SetItem(5, new("turnip-seed", 10))
                        .SetItem(6, new("bean-seed", 3))
                        .SetItem(7, new("fertilizer", 5))
                        .SetItem(8, new("retaining-soil", 3))
                        .SetItem(10, new("sign", 1))
                        .SetItem(11, new("preserver", 1)), ActiveSlot = 2 },
                    _ => bag
                }).ToImmutableArray()
            },
            Players = world.Players.Select((p, index) => p with
            {
                KnownRecipes = CraftBook.Defaults,
                BedPosition = Bed(index, playerCount),
                ResumeLocationId = "Farm", ResumePosition = new Position(60 + index, 17)
            }).ToImmutableArray()
        };
    }

    internal static ImmutableArray<ResourceNode> InitialForage(ImmutableArray<LocationDefinition> locations,
        Calendar date, long revision) =>
        locations.Where(l => !l.ForageSites.IsDefaultOrEmpty)
            .SelectMany(l => l.ForageSites.Where(site => site.ActiveIn(date.Season))
                .Select(site => new ResourceNode(l.Id, site.Tile, ResourceNodeKind.Forage, date.DayId, revision)))
            .ToImmutableArray();

    // Skip the first-day fish shop notice and start during store hours. Only
    // used as the initial snapshot for an explicitly requested practice world.
    internal static WorldSnapshot PracticeWorld(WalletMode mode, int count)
    {
        var world = NewFarm(mode, count);
        var money = world.Players.Select(p => world.Wallet.GoldOwner(p.Id)).Distinct()
            .ToImmutableSortedDictionary(id => id, _ => 100L);
        return world with
        {
            Revision = world.Revision + 1,
            TeamFlags = world.TeamFlags.Add(TravelProgress.Practice, new(TravelProgress.Enabled, 1, "new-scenes")),
            Calendar = new(1, 0, 2, 1230),
            Shop = ShopState.Fresh(2),
            Conditions = DailyConditions.Create(world.WorldId, 2),
            Wallet = world.Wallet with { Version = world.Wallet.Version + 1, Gold = money },
            Players = world.Players.Select((p, index) => p with
            {
                ResumeLocationId = "Town",
                ResumePosition = new(44 - index % 2, 57.25 + index / 2)
            }).ToImmutableArray()
        };
    }

    public static LobbySnapshot Project(AvailablePlayers available) =>
        new(available.Calendar, available.Players.Select(p => new FarmhandPreview(
            p.Id, p.Name, p.HomeLocationId, p.Facing, p.ProfileVersion, Resume(p.ResumeLocationId, p.ResumePosition, available.Calendar),
            p.Vitals!.Health, p.Vitals.MaxHealth))
            .OrderBy(p => p.Id).Take(byte.MaxValue).ToImmutableArray());

    public static ResumePoint? Resume(string location, Position pos, Calendar date)
    {
        if (location != "Cabin" && WarpRequest.InBounds(location, pos))
            return new((int)Math.Min(int.MaxValue, date.DayId), location, pos);
        return null;
    }
}
