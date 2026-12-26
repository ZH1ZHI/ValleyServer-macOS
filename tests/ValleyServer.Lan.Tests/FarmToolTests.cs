using System.Collections.Immutable;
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

    internal static WorldSnapshot LegacyCan(WorldSnapshot farm, int capacity = 6) =>
        farm with { Entities = farm.Entities! with
        {
            ItemDefinitions = farm.Entities.ItemDefinitions.Select(item => item.Id == "watering-can"
                ? item with { WaterCapacity = capacity } : item).ToImmutableArray(),
            Inventories = farm.Entities.Inventories.Select(bag => bag with
            {
                Slots = bag.Slots.Select(item => item?.DefinitionId == "watering-can"
                    ? item with { Instance = item.Instance! with { Charge = capacity } } : item).ToImmutableArray()
            }).ToImmutableArray()
        } };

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
        await CheckGroupedUse(world, pair);
        await CheckRepeatedUse(world);
        var legacy = LegacyCan(world);
        await CheckLegacySave(legacy, Bag(legacy));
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
            transfer is DepositChestStacks { Moves: [{ From: 9, To: 0, Quantity: 1 }] }, "full can deposit chose the empty can");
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
                (slot == 3 ? action == null && after.Slots[9]!.Instance!.Charge == 40 :
                    action != null && after.Slots[9]!.Instance!.Charge == 39), "ignored selected watering can");
        }
        Console.WriteLine("PASS watering respects both dry and full selected cans without switching slots");
    }

    private static async Task CheckGroupedUse(WorldSnapshot world, InventoryState bag)
    {
        var first = bag.Slots[3]!;
        var low = first with { Instance = first.Instance! with { Charge = 1, Durability = 0 } };
        bag = bag with { Slots = bag.Slots.SetItem(3, low) };
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), ReplaceBag(world, bag));
        await engine.SetLocationWeatherAsync(new(WeatherRegion.Farm, WeatherKind.Sunny, 1, 0));
        var session = await Join(engine);
        var row = await engine.ApplyFarmToolsAsync(session, 0, [new(Tile, null), new(new(61, 18), null)], 12);
        Check(row is [{ IsWet: false }, { IsWet: false }], "dry row");
        var targets = row.Select(t => new FarmToolEdit(t.Position, t.Version)).ToImmutableArray();
        var state = (await engine.InspectAsync()).World;
        await engine.ExecuteAsync(new SelectActiveItem(session, 3, Bag(state).Version));
        var before = (await engine.InspectAsync()).World;
        int eventCount = (await engine.EventsAsync()).Length;
        Check((await engine.ApplyFarmToolsAsync(session, 0, targets, 12)).IsEmpty, "switched to spare can");
        var denied = (await engine.InspectAsync()).World;
        Check(denied.Revision == before.Revision && (await engine.EventsAsync()).Length == eventCount &&
            Bag(denied) == Bag(before) && denied.Players[0].Vitals == before.Players[0].Vitals &&
            denied.Entities!.Soil.All(t => !t.IsWet), "partial water, wear or stamina cost");
        await engine.ExecuteAsync(new SelectActiveItem(session, 9, Bag(denied).Version));
        Check((await engine.ApplyFarmToolsAsync(session, 0, targets, 12)) is [{ IsWet: true }, { IsWet: true }],
            "full spare can could not water the same row");
        var saved = (await engine.InspectAsync()).World;
        var uses = (await engine.EventsAsync()).Select(e => e.Payload).OfType<ToolUseResolved>().ToArray();
        Check(Bag(saved).Slots[3] == low && Bag(saved).Slots[9]!.Instance is { Charge: 38, Durability: 100 } &&
            saved.Players[0].Vitals!.Stamina == 262 && uses.Length == 4 && uses.All(e => e.RemainingDurability == 100),
            "grouped water cost or reusable durability event");
        Console.WriteLine("PASS grouped LAN watering respects the selected can, rolls back costs and reports actual wear");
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
