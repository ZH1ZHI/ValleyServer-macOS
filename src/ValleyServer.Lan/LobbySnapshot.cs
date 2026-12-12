using System.Collections.Immutable;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// Only expose public lobby data. Inventories, progress and per-session state stay in the engine.
internal sealed record ResumePoint(int Day, string Location, Position Tile);
internal sealed record FarmhandPreview(long Id, string Name, string Home, int Facing, long ProfileVersion = 0, ResumePoint? Resume = null, int Health = 100, int MaxHealth = 100);
internal sealed record LobbySnapshot(Calendar Calendar, ImmutableArray<FarmhandPreview> Players)
{
    // Vanilla clients have no UI for repairing a broken hoe or watering can.
    public static Task<ServerEngine> OpenAsync(ISnapshotStore store, WorldSnapshot initialWorld) =>
        ServerEngine.CreateAsync(store, new ServerOptions { ReusableFarmTools = true }, initialWorld);

    // Caller holds the LAN directory lock. Preserve existing definitions and all
    // player and world state. The store validates and retains the previous snapshot.
    public static async Task ExtendMapsAsync(ISnapshotStore store)
    {
        var load = await store.LoadWithMetadataAsync();
        if (load.Recovered) throw new InvalidDataException("Restore a verified backup before extending this world.");
        if (load.World is not { } world) return;
        var upgraded = StandardBundles.WithDefinitions(world);
        var additions = ClientMap.Supported.Values.OrderBy(m => m.Id, StringComparer.Ordinal)
            .Where(m => !world.Locations.Any(l => l.Id == m.Id)).ToArray();
        if (additions.Length == 0 && ReferenceEquals(upgraded, world)) return;
        if (!world.Locations.Any(l => l.Id == "Farm") || !world.Locations.Any(l => l.Id == "Cabin"))
            throw new InvalidDataException("Expected a LAN world with a farm and cabin.");
        var expanded = upgraded with
        {
            Revision = checked(world.Revision + 1),
            Locations = world.Locations.AddRange(additions.Select(m =>
                new LocationDefinition(m.Id, m.Width, m.Height, false, Region: m.Region)))
        };
        await store.WriteAsync(Guid.NewGuid(), expanded);
        Console.WriteLine($"Added {additions.Length} maps to {world.WorldId} at revision {expanded.Revision}.");
    }

    // Existing saves keep their resume positions. These outdoor spawns are for new LAN worlds only.
    public static WorldSnapshot NewFarm(WalletMode mode = WalletMode.Shared, int playerCount = 2)
    {
        var world = StandardBundles.WithDefinitions(InitialWorld.Create(playerCount: playerCount));
        if (mode == WalletMode.Separate)
            world = world with { Revision = world.Revision + 1, Wallet = world.Wallet with { Mode = mode, Version = 1 } };
        return world with
        {
            Locations = ClientMap.NewLocations(world.Locations),
            Entities = world.Entities! with
            {
                ItemDefinitions = world.Entities.ItemDefinitions.Select(item => item.Id is "turnip" or "bean"
                    ? item with { Food = new(11, 25) } : item).ToImmutableArray(),
                Inventories = world.Entities.Inventories.Select(bag =>
                    world.Players.Any(p => InventoryModel.BackpackId(p.Id) == bag.Id)
                    ? bag with { Slots = bag.Slots
                        .SetItem(2, new("tool", 1, Instance: new(Guid.NewGuid())))
                        .SetItem(3, new("watering-can", 1, Instance: new(Guid.NewGuid(), Charge: 6)))
                        .SetItem(5, new("turnip-seed", 10))
                        .SetItem(6, new("bean-seed", 3))
                        .SetItem(7, new("fertilizer", 5))
                        .SetItem(8, new("retaining-soil", 3))
                        .SetItem(10, new("sign", 1))
                        .SetItem(11, new("preserver", 1)), ActiveSlot = 2 }
                    : bag).ToImmutableArray()
            },
            Players = world.Players.Select((p, index) => p with
            {
                KnownRecipes = CraftBook.Defaults,
                BedPosition = new Position(5 + 4 * (index % 2), playerCount <= 2 ? 7 : 5 + 4 * (index / 2)),
                ResumeLocationId = "Farm", ResumePosition = new Position(60 + index, 17)
            }).ToImmutableArray()
        };
    }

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
