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
var world = LobbySnapshot.NewFarm(args[0] == "separate" ? WalletMode.Separate : WalletMode.Shared);
// Farm starts dry, has rain on day 3, then wind. Town starts with rain.
var id = Guid.Parse("00000000-0000-0000-0000-000000000140");
world = world with
{
    WorldId = id,
    Conditions = DailyConditions.Create(id, 1),
    Calendar = world.Calendar with { TimeOfDay = args[0] is "forced" or "mixed" ? 2530 : 600 }
};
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
        Inventories = entities.Inventories.Select(b => b.Id == InventoryModel.BackpackId(1)
            ? b with { Slots = b.Slots.SetItem(9, new("turnip", 2)) } : b).ToImmutableArray()
    }};
}
if (args[0] == "contracts") await ContractFixtures.Create(args[1], world);
else await new FileSnapshotStore(args[1]).WriteAsync(Guid.NewGuid(), world);
