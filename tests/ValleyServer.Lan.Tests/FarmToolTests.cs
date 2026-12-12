using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class FarmToolTests
{
    private static readonly Position Tile = new(60, 18);

    private static InventoryState Bag(WorldSnapshot world) =>
        world.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(1));

    private static WorldSnapshot ReplaceBag(WorldSnapshot world, InventoryState bag) =>
        world with { Entities = world.Entities! with { Inventories = world.Entities.Inventories.Replace(Bag(world), bag) } };

    private static async Task<Guid> Join(ServerEngine engine)
    {
        var session = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(session));
        Check((await engine.ExecuteAsync(new JoinPlayer(session, 1))).Kind == ResultKind.Applied, "tool test join");
        await engine.DrainOutboundAsync(session);
        return session;
    }

    public static async Task Run()
    {
        var world = LobbySnapshot.NewFarm();
        var bag = Bag(world);
        var empty = new ItemStack("watering-can", 1, Instance: new(Guid.NewGuid(), Charge: 0));
        var full = bag.Slots[3]!;
        var pair = bag with { Slots = bag.Slots.SetItem(3, empty).SetItem(9, full) };
        CheckDeposits(pair, full);
        await CheckSelection(ReplaceBag(world, pair));
        await CheckRepeatedUse(world);
        await CheckLegacySave(world, bag);
    }

    private static void CheckDeposits(InventoryState bag, ItemStack full)
    {
        var clock = new NetVersion(1, 25);
        var access = new ChestInventoryBaseline(new ChestState("c", "Farm", Tile, "i"),
            InventoryModel.EmptyInventory("i", 8), Guid.NewGuid());
        byte[] Put(ItemStack can)
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            w.Fields(1, 0); w.Write(1); w.Write(false);
            w.Block(items =>
            {
                items.Fields(10, 0); items.Write(true);
                items.Block(item => LobbyProtocol.WriteItem(item, can, clock));
            });
            return stream.ToArray();
        }
        var session = Guid.NewGuid();
        Check(ChestTransfer.Plan(Put(full), clock, access, bag, session, out var transfer) &&
            transfer is { SourceSlot: 9, Quantity: 1 }, "full can deposit chose the empty can");
        var invented = full with { Instance = full.Instance! with { Charge = 4 } };
        Check(!ChestTransfer.Plan(Put(invented), clock, access, bag, session, out _), "accepted forged water");
        var twin = full with { Instance = full.Instance! with { Id = Guid.NewGuid() } };
        var ambiguous = bag with { Slots = bag.Slots.SetItem(3, twin) };
        Check(!ChestTransfer.Plan(Put(full), clock, access, ambiguous, session, out _), "ambiguous can transfer");
        Console.WriteLine("PASS chest deposits match server-held water levels and reject invented ones");
    }

    private static async Task CheckSelection(WorldSnapshot world)
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        var session = await Join(engine);
        var tile = await engine.ApplyFarmToolAsync(session, 0, Tile, null);
        Check(tile is { IsWet: false }, "dry soil");
        foreach (int slot in new[] { 3, 9 })
        {
            var before = Bag((await engine.InspectAsync()).World);
            await engine.ExecuteAsync(new SelectActiveItem(session, slot, before.Version));
            var action = await engine.ApplyFarmToolAsync(session, 0, Tile, tile!.Version);
            var after = Bag((await engine.InspectAsync()).World);
            Check(after.ActiveSlot == slot && after.Slots[3]!.Instance!.Charge == 0 &&
                (slot == 3 ? action == null && after.Slots[9]!.Instance!.Charge == 6 :
                    action != null && after.Slots[9]!.Instance!.Charge == 5), "ignored selected watering can");
        }
        Console.WriteLine("PASS watering respects both dry and full selected cans without switching slots");
    }

    private static async Task CheckRepeatedUse(WorldSnapshot world)
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        var session = await Join(engine);
        long? version = null;
        for (int i = 1; i <= 101; i++)
        {
            var tile = await engine.ApplyFarmToolAsync(session, 0, Tile, version, remove: version.HasValue);
            Check(tile != null, $"hoe failed on action {i}");
            version = version.HasValue ? null : tile!.Version;
            await engine.DrainOutboundAsync(session);
        }
        var result = (await engine.InspectAsync()).World;
        Check(Bag(result).Slots[2] == Bag(world).Slots[2] && result.Players[0].Vitals!.Stamina == 68,
            "hoe wear or wrong stamina");
        Console.WriteLine("PASS 101 LAN hoe actions preserve the tool and consume stamina");
    }

    private static async Task CheckLegacySave(WorldSnapshot world, InventoryState bag)
    {
        var hoe = bag.Slots[2]!;
        var can = bag.Slots[3]!;
        var slots = bag.Slots.SetItem(2, hoe with { Instance = hoe.Instance! with { Durability = 0 } })
            .SetItem(3, can with { Instance = can.Instance! with { Durability = 0 } });
        var directory = Directory.CreateTempSubdirectory("lan-tools-");
        try
        {
            var store = new FileSnapshotStore(directory.FullName);
            await store.WriteAsync(Guid.NewGuid(), ReplaceBag(world, bag with { Slots = slots }));
            await using var engine = await LobbySnapshot.OpenAsync(store, LobbySnapshot.NewFarm());
            await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
            var session = await Join(engine);
            var soil = await engine.ApplyFarmToolAsync(session, 0, Tile, null);
            Check(soil != null && await engine.ApplyFarmToolAsync(session, 0, Tile, soil.Version) != null,
                "depleted tools unusable after load");
            await engine.CheckpointAsync("legacy tools");
            var saved = Bag((await store.LoadAsync())!);
            Check(saved.Slots[2] == hoe && saved.Slots[3]!.Instance == (can.Instance! with { Charge = 5 }),
                "save lost identity, durability or water");
        }
        finally { directory.Delete(true); }
        Console.WriteLine("PASS depleted LAN tools from older saves recover on use with identity and water intact");
    }
}
