using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

// Synthetic definitions, not Stardew item IDs or quality codes.
public enum ItemQuality { Normal, Silver, Gold, Iridium }
public sealed record ItemDefinition(string Id, string Name, int MaxStack, int? ChestCapacity = null, string? BaseChestId = null,
    bool PlaceableObject = false, EquipmentKind? Equipment = null, FoodEffect? Food = null, int? WaterCapacity = null,
    FertilizerKind? Fertilizer = null, CropDefinition? Crop = null, TreeKind? Tree = null, MachineKind? Machine = null,
    FixtureKind? Fixture = null, bool CrabPot = false)
{
    internal bool IsInstance => MaxStack == 1 && ChestCapacity is null && !PlaceableObject;
}
public sealed record ItemStack(string DefinitionId, int Quantity, ItemQuality Quality = ItemQuality.Normal, ItemInstance? Instance = null);
public sealed record InventoryState(string Id, long Version, ImmutableArray<ItemStack?> Slots, int? ActiveSlot = null)
{
    internal InventoryState ReplaceSlot(int index, ItemStack? stack) => this with
    {
        Slots = Slots.SetItem(index, stack), Version = Version + 1,
        ActiveSlot = stack is null && ActiveSlot == index ? null : ActiveSlot
    };
}
public sealed record ChestState(string Id, string LocationId, Position Position, string InventoryId,
    long Version = 0, ItemStack? ReturnItem = null, int? ColorRgb = null, SharedContainerKind? SharedKind = null);
public sealed record ChestLease(string ChestId, Guid SessionId, Guid LeaseId);
public sealed record WorldEntities(ImmutableArray<ItemDefinition> ItemDefinitions,
    ImmutableArray<InventoryState> Inventories, ImmutableArray<ChestState> Chests,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<WorldDropState> Drops = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<WorldObjectState> Objects = default)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<SoilTile> Soil { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<TreeState> Trees { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<ResourceNode> Resources { get; init; }
    public ImmutableArray<NpcState> Npcs { get; init; } = [];
    public ImmutableArray<AnimalState> Animals { get; init; } = [];
    public ImmutableArray<BuildingState> Buildings { get; init; } = [];
    public long LastSoilRemovalRevision { get; init; }
}
public sealed record SlotChange(string InventoryId, int Slot, ItemStack? Before, ItemStack? After);
public sealed record InventoryVersion(string InventoryId, long Before, long After);

public static class InventoryModel
{
    internal static bool SupportsResource(ItemDefinition item, int count) => item.MaxStack >= count && !item.IsInstance
        && !item.PlaceableObject && item.ChestCapacity is null && (item.Crop is null || item.Id == "seed-433" && item.Crop.Id == item.Id) && item.Tree is null
        && item.Fertilizer is null;

    public static string BackpackId(long playerId) => $"player:{playerId}";
    private static readonly ItemDefinition Sign = new("sign", "Sample sign", 99, PlaceableObject: true);
    private static readonly ItemDefinition WateringCan = new("watering-can", "Sample watering can", 1, WaterCapacity: 6);
    public static ImmutableArray<ItemDefinition> Definitions =>
        [new("wood", "Wood", 99), new("stone", "Stone", 99), new("tool", "Sample tool", 1),
         new("chest", "Sample chest", 99, ChestCapacity: 8), Sign, WateringCan, .. EquipmentModel.Definitions, .. FoodEffect.Samples, .. FertilizerState.Samples,
         .. CropDefinition.Samples, .. TreeState.Samples, ResourceNode.Fiber, .. DailySearches.Samples, .. MachineRecipe.Samples, .. FixtureState.Samples, .. AnimalState.Samples, .. FishPondState.Samples, .. Fishing.Samples, .. CommunityState.Samples];
    public static InventoryState EmptyInventory(string id, int capacity = 12) => new(id, 0,
        Enumerable.Repeat<ItemStack?>(null, capacity).ToImmutableArray());
    public static WorldEntities EmptyFor(IEnumerable<PlayerRecord> players) => new(Definitions,
        players.Select(p => EmptyInventory(BackpackId(p.Id))).ToImmutableArray(), [], [], []) { Soil = [], Trees = [], Resources = [] };
    public static WorldEntities Starter(IEnumerable<PlayerRecord> players)
    {
        var entities = EmptyFor(players);
        var inventories = entities.Inventories.Select(i => i with
        { Slots = i.Slots.SetItem(0, new("wood", 10)).SetItem(1, new("stone", 5)).SetItem(4, new("chest", 2)) }).ToImmutableArray();
        var chest = EmptyInventory("chest:starter", 8);
        chest = chest with { Slots = chest.Slots.SetItem(0, new("wood", 5)).SetItem(1, new("tool", 1, Instance: ItemInstance.Create())) };
        return entities with { Inventories = inventories.Add(chest),
            Chests = [new("starter", "Cabin", new(3, 3), chest.Id, ReturnItem: new("chest", 1))] };
    }
    public static WorldSnapshot Upgrade(WorldSnapshot world)
    {
        InitialWorld.Validate(world);
        if (world.SchemaVersion == InitialWorld.CurrentSchema) return world;
        WorldEntities entities;
        if (world.SchemaVersion >= 3) entities = world.Entities!;
        else if (world.SchemaVersion == 1) entities = EmptyFor(world.Players);
        else
        {
            // Old boxes have no item provenance. Assign a capacity-specific synthetic return type,
            // preserving inventories and avoiding collisions with existing custom item IDs.
            entities = world.Entities!;
            var definitions = entities.ItemDefinitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
            var inventories = entities.Inventories.ToDictionary(i => i.Id, StringComparer.Ordinal);
            var returnTypes = new Dictionary<int, string>();
            var chests = ImmutableArray.CreateBuilder<ChestState>();
            foreach (var chest in entities.Chests)
            {
                int capacity = inventories[chest.InventoryId].Slots.Length;
                if (!returnTypes.TryGetValue(capacity, out var itemId))
                {
                    string prefix = $"legacy-chest-{capacity}";
                    itemId = prefix;
                    for (int suffix = 1; definitions.ContainsKey(itemId); suffix++) itemId = $"{prefix}-{suffix}";
                    definitions.Add(itemId, new(itemId, $"Legacy chest ({capacity})", 99, capacity));
                    returnTypes.Add(capacity, itemId);
                }
                chests.Add(chest with { Version = 0, ReturnItem = new(itemId, 1) });
            }
            entities = entities with { ItemDefinitions = definitions.Values.ToImmutableArray(), Chests = chests.ToImmutable() };
        }
        var drops = world.SchemaVersion == 4
            ? entities.Drops.Select(d => d with { ExpiresAtStep = world.Calendar.Step + DropTime.LifetimeSteps }).ToImmutableArray()
            : world.SchemaVersion >= 5 ? entities.Drops : ImmutableArray<WorldDropState>.Empty;
        if (world.SchemaVersion < 9 && !entities.ItemDefinitions.Any(d => d.Id == Sign.Id))
            entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(Sign) };
        if (world.SchemaVersion < 12)
            entities = EquipmentModel.Upgrade(entities with { Drops = drops, Objects = world.SchemaVersion >= 9 ? entities.Objects : [] });
        if (world.SchemaVersion < 14)
            foreach (var sample in FoodEffect.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        if (world.SchemaVersion < 15 && !entities.ItemDefinitions.Any(d => d.Id == WateringCan.Id))
            entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(WateringCan) };
        if (world.SchemaVersion < 24) entities = entities with { Soil = [] };
        if (world.SchemaVersion < 25)
            foreach (var sample in FertilizerState.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        if (world.SchemaVersion < 26)
            foreach (var sample in CropDefinition.Samples)
            {
                if (entities.ItemDefinitions.Any(d => d.Id == sample.Id)) continue;
                if (sample.Crop is { } rule && !entities.ItemDefinitions.Any(rule.CanProduce)) continue;
                entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
            }
        if (world.SchemaVersion == 26)
        {
            // Upgrade only the stock turnip rule. Preserve custom definitions.
            var items = entities.ItemDefinitions;
            var sample = CropDefinition.Samples.Single(d => d.Id == "turnip-seed");
            if (items.Any(sample.Crop!.CanProduce))
                entities = entities with { ItemDefinitions = items.Select(d =>
                    d.Id == sample.Id && d.Name == sample.Name && d.Crop is { Id: "turnip", Yield: 1, RegrowDays: 0, GiantYield: 0 } rule
                    && rule.Seasons.SequenceEqual(sample.Crop!.Seasons) && rule.StageDays.SequenceEqual(sample.Crop.StageDays)
                    ? d with { Crop = sample.Crop } : d).ToImmutableArray() };
        }
        if (world.SchemaVersion < 28)
        {
            entities = entities with { Trees = [] };
            foreach (var sample in TreeState.Samples)
            {
                var items = entities.ItemDefinitions;
                if (items.Any(d => d.Id == sample.Id)) continue;
                if (sample.Tree.HasValue && !items.Any(d => d.Id == "wood" && InventoryModel.SupportsResource(d, 3))) continue;
                if (sample.Tree == TreeKind.Apple && !items.Any(d => d.Id == "apple" && InventoryModel.SupportsResource(d, TreeState.MaxFruit))) continue;
                entities = entities with { ItemDefinitions = items.Add(sample) };
            }
        }
        if (world.SchemaVersion < 29)
        {
            entities = entities with { Resources = [] };
            if (!entities.ItemDefinitions.Any(d => d.Id == ResourceNode.Fiber.Id))
                entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(ResourceNode.Fiber) };
        }
        if (world.SchemaVersion < 30)
            foreach (var sample in DailySearches.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        if (world.SchemaVersion < 31)
        {
            foreach (var sample in MachineRecipe.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
            var machines = entities.ItemDefinitions.Where(d => d.Machine.HasValue).Select(d => d.Id).ToHashSet();
            if (!entities.Objects.IsDefaultOrEmpty)
                entities = entities with { Objects = entities.Objects.Select(o => machines.Contains(o.ReturnItem.DefinitionId)
                    ? o with { Machine = new(true) } : o).ToImmutableArray() };
        }
        if (world.SchemaVersion < 38)
            foreach (var sample in FixtureState.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        if (world.SchemaVersion < 40)
            foreach (var sample in AnimalState.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        if (world.SchemaVersion < 42)
            foreach (var sample in FishPondState.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        if (world.SchemaVersion < 43)
            foreach (var sample in Fishing.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        if (world.SchemaVersion < 50)
            foreach (var sample in CommunityState.Samples)
                if (!entities.ItemDefinitions.Any(d => d.Id == sample.Id))
                    entities = entities with { ItemDefinitions = entities.ItemDefinitions.Add(sample) };
        var upgraded = world with { SchemaVersion = InitialWorld.CurrentSchema,
            Shop = world.SchemaVersion < 34 ? ShopState.Fresh(world.Calendar.DayId) : world.Shop,
            Shipping = world.SchemaVersion < 33 ? ShippingState.Empty : world.Shipping,
            Wallet = world.SchemaVersion < 32 ? WalletState.Empty : world.Wallet,
            TeamFlags = world.SchemaVersion < 19 ? ImmutableDictionary<string, WorldFlagState>.Empty : world.TeamFlags,
            Conditions = world.SchemaVersion < 22 ? DailyConditions.Create(world.WorldId, world.Calendar.DayId) : world.Conditions,
            Locations = world.Locations.Select(l =>
            {
                if (l.InstanceId.HasValue) return l;
                if (world.SchemaVersion < 15 && l.Id == "Farm" && l.WaterSource is null && l.Contains(InitialWorld.FarmWater))
                    l = l with { WaterSource = InitialWorld.FarmWater };
                if (world.SchemaVersion < 22)
                    l = l with { Region = l.Id switch { "Farm" => WeatherRegion.Farm, "Town" => WeatherRegion.Town, _ => null } };
                return l;
            }).ToImmutableArray(),
            Players = world.Players.Select((p, index) => p with
            {
                Access = p.Access ?? new PlayerAccess(),
                BedPosition = p.BedPosition ?? DefaultBed(world.Locations.Single(l => l.Id == p.HomeLocationId), index),
                PersonalFlags = world.SchemaVersion < 19 ? ImmutableDictionary<string, WorldFlagState>.Empty : p.PersonalFlags,
                Activity = world.SchemaVersion < 18 ? PlayerActivity.Initial : p.Activity,
                Passout = p.Passout ?? (p.Vitals?.Health == 0 ? PassoutState.Create(p, world.Calendar, PassoutReason.HealthDepleted) : null),
                Vitals = p.Vitals ?? PlayerVitals.Initial,
                Skills = world.SchemaVersion < 16 ? SkillProgress.InitialSkills : p.Skills,
                Professions = world.SchemaVersion < 17 ? ProfessionState.InitialStates : p.Professions
            }).ToImmutableArray(),
            ItemFlows = world.ItemFlows ?? [],
            Revision = checked(world.Revision + 1), Entities = entities };
        InitialWorld.Validate(upgraded);
        return upgraded;
    }
    private static Position DefaultBed(LocationDefinition home, int index) =>
        new(Math.Min(2 + index, home.Width - 1), Math.Min(2, home.Height - 1));

    public static void Validate(WorldSnapshot world)
    {
        if (world.Entities is not { } entities || entities.ItemDefinitions.IsDefault
            || entities.Inventories.IsDefault || entities.Chests.IsDefault)
            throw new InvalidDataException("Missing entity collections.");
        var definitions = new Dictionary<string, ItemDefinition>(StringComparer.Ordinal);
        foreach (var definition in entities.ItemDefinitions)
            if (definition is null || string.IsNullOrWhiteSpace(definition.Id) || string.IsNullOrWhiteSpace(definition.Name)
                || definition.MaxStack is < 1 or > 999999 || definition.ChestCapacity is < 1 or > 1024
                || (world.SchemaVersion == 2 && definition.ChestCapacity is not null)
                || (definition.PlaceableObject && definition.ChestCapacity is not null)
                || (definition.Equipment is { } kind && (!Enum.IsDefined(kind) || !definition.IsInstance))
                || (definition.WaterCapacity is int capacity && (capacity <= 0 || !definition.IsInstance
                    || definition.Equipment.HasValue || definition.Food is not null))
                || (definition.Food is { } food && (!food.IsValid() || definition.PlaceableObject
                    || definition.ChestCapacity.HasValue || definition.Equipment.HasValue
                    || !ItemFlowModel.ValidReference($"food:{definition.Id}")))
                || (definition.Fertilizer is { } fertilizer && (!Enum.IsDefined(fertilizer) || definition.MaxStack == 1
                    || definition.PlaceableObject || definition.ChestCapacity.HasValue || definition.Food is not null
                    || definition.Equipment.HasValue || definition.WaterCapacity.HasValue))
                || (definition.Crop is { } crop && (!crop.Valid() || definition.MaxStack == 1
                    || definition.PlaceableObject || definition.ChestCapacity.HasValue || definition.Food is not null
                    || definition.Equipment.HasValue || definition.WaterCapacity.HasValue || definition.Fertilizer.HasValue))
                || (definition.Tree is { } tree && (!Enum.IsDefined(tree) || definition.MaxStack == 1
                    || definition.PlaceableObject || definition.ChestCapacity.HasValue || definition.Food is not null
                    || definition.Crop is not null || definition.Fertilizer.HasValue || definition.WaterCapacity.HasValue))
                || (definition.Machine is { } machine && (!Enum.IsDefined(machine) || !definition.PlaceableObject))
                || (definition.Fixture is { } fixture && (!Enum.IsDefined(fixture) || !definition.PlaceableObject
                    || definition.Machine.HasValue))
                || (definition.CrabPot && (!definition.PlaceableObject || definition.Machine != null || definition.Fixture != null))
                || !definitions.TryAdd(definition.Id, definition))
                throw new InvalidDataException("Invalid or duplicate item definition.");
        if (definitions.Values.Any(d => d.Tree.HasValue) &&
            (!definitions.TryGetValue("wood", out var wood) || !InventoryModel.SupportsResource(wood, 3)))
            throw new InvalidDataException("Invalid wood definition.");
        if (definitions.Values.Any(d => d.Tree == TreeKind.Apple) &&
            (!definitions.TryGetValue("apple", out var apple) || !InventoryModel.SupportsResource(apple, TreeState.MaxFruit)))
            throw new InvalidDataException("Invalid apple definition.");
        foreach (var wild in definitions.Values.Where(d => d.Tree == TreeKind.Wild))
            if (!Woodlot.Seeds.TryGetValue(wild.Id, out var species) ||
                !definitions.TryGetValue(species.Product, out var product) || !InventoryModel.SupportsResource(product, 1))
                throw new InvalidDataException("Invalid wild tree definition.");
        foreach (var sapling in definitions.Values.Where(d => d.Tree == TreeKind.Orchard))
            if (!Orchard.Seeds.TryGetValue(sapling.Id, out var tree) ||
                !definitions.TryGetValue(tree.ProductId, out var fruit) || !InventoryModel.SupportsResource(fruit, TreeState.MaxFruit))
                throw new InvalidDataException("Invalid orchard definition.");
        foreach (var seed in definitions.Values)
            if (seed.Crop is { } crop && (!definitions.TryGetValue(crop.Id, out var produce) || !crop.CanProduce(produce)))
                throw new InvalidDataException("Invalid crop output.");
        foreach (var player in world.Players)
        {
            if (player.Activity is null || !player.Activity.IsValid(world, definitions))
                throw new InvalidDataException("Invalid player statistics or collection entries.");
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in player.KnownRecipes)
                if (!known.Add(id) || CraftingRecipes.Find(id, definitions) is null)
                    throw new InvalidDataException("Invalid or duplicate learned recipe.");
        }
        var variants = new HashSet<(string, int)>();
        foreach (var definition in definitions.Values)
            if (definition.BaseChestId is { } baseId && (world.SchemaVersion < 7
                || !definitions.TryGetValue(baseId, out var original) || original.BaseChestId is not null
                || original.ChestCapacity is null || definition.ChestCapacity is not int capacity
                || capacity == original.ChestCapacity || definition.MaxStack != original.MaxStack
                || !variants.Add((baseId, capacity))))
                throw new InvalidDataException("Invalid chest capacity variant.");
        var inventories = new Dictionary<string, InventoryState>(StringComparer.Ordinal);
        foreach (var inventory in entities.Inventories)
        {
            if (inventory is null || string.IsNullOrWhiteSpace(inventory.Id) || inventory.Version < 0
                || inventory.Slots.IsDefault || inventory.Slots.Length is < 1 or > 1024
                || !inventories.TryAdd(inventory.Id, inventory))
                throw new InvalidDataException("Invalid or duplicate inventory.");
            foreach (var stack in inventory.Slots)
                if (stack is not null && (string.IsNullOrWhiteSpace(stack.DefinitionId)
                    || !definitions.TryGetValue(stack.DefinitionId, out var definition)
                    || stack.Quantity < 1 || stack.Quantity > definition.MaxStack || !Enum.IsDefined(stack.Quality)))
                    throw new InvalidDataException("Invalid item stack.");
        }
        var owned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var player in world.Players)
            if (!inventories.ContainsKey(BackpackId(player.Id)) || !owned.Add(BackpackId(player.Id)))
                throw new InvalidDataException("Missing player inventory.");
        var locations = world.Locations.ToDictionary(l => l.Id, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var tiles = locations.Values.SelectMany(l => l.BinTiles().Select(t => (l.Id, t))).ToHashSet();
        var shared = new Dictionary<string, SharedContainerKind>(StringComparer.Ordinal);
        foreach (var chest in entities.Chests)
        {
            if (chest is null || string.IsNullOrWhiteSpace(chest.Id) || !ids.Add(chest.Id)
                || string.IsNullOrWhiteSpace(chest.LocationId) || !locations.TryGetValue(chest.LocationId, out var location)
                || !location.Contains(chest.Position) || chest.Position.X != Math.Floor(chest.Position.X)
                || chest.Position.Y != Math.Floor(chest.Position.Y) || !tiles.Add((chest.LocationId, chest.Position))
                || string.IsNullOrWhiteSpace(chest.InventoryId) || !inventories.ContainsKey(chest.InventoryId)
                || (!owned.Add(chest.InventoryId) && (!shared.TryGetValue(chest.InventoryId, out var existingKind)
                    || existingKind != chest.SharedKind)))
                throw new InvalidDataException("Invalid chest or inventory ownership.");
            if (chest.SharedKind is { } kind)
            {
                if (world.SchemaVersion < 39 || !Enum.IsDefined(kind) || chest.Version < 1
                    || kind == SharedContainerKind.Fridge && !FixtureState.Home(location, entities.Buildings))
                    throw new InvalidDataException("Invalid shared inventory endpoint.");
                shared[chest.InventoryId] = kind;
            }
            if (chest.ColorRgb is < 0 or > 0xFFFFFF || (world.SchemaVersion < 8 && chest.ColorRgb.HasValue))
                throw new InvalidDataException("Invalid chest color.");
            if (chest.Version < 0) throw new InvalidDataException("Invalid chest version.");
            if (world.SchemaVersion == 2)
            {
                if (chest.Version != 0 || chest.ReturnItem is not null)
                    throw new InvalidDataException("Legacy chest cannot contain v3 metadata.");
            }
            else if (chest.ReturnItem is not { Quantity: 1 } returned || string.IsNullOrWhiteSpace(returned.DefinitionId)
                || !Enum.IsDefined(returned.Quality) || !definitions.TryGetValue(returned.DefinitionId, out var definition)
                || definition.ChestCapacity != inventories[chest.InventoryId].Slots.Length)
                throw new InvalidDataException("Chest return item and capacity must match its inventory.");
        }
        if (world.SchemaVersion < 9)
        {
            if (!entities.Objects.IsDefaultOrEmpty) throw new InvalidDataException("Unexpected legacy world objects.");
        }
        else
        {
            if (entities.Objects.IsDefault) throw new InvalidDataException("Missing world objects.");
            foreach (var obj in entities.Objects)
                if (obj is null || string.IsNullOrWhiteSpace(obj.Id) || !ids.Add(obj.Id) || obj.Version < 0
                    || string.IsNullOrWhiteSpace(obj.LocationId) || !locations.TryGetValue(obj.LocationId, out var location)
                    || !location.Contains(obj.Position) || obj.Position.X != Math.Floor(obj.Position.X)
                    || obj.Position.Y != Math.Floor(obj.Position.Y) || !tiles.Add((obj.LocationId, obj.Position))
                    || obj.ReturnItem is not { Quantity: 1 } item || string.IsNullOrWhiteSpace(item.DefinitionId)
                    || !Enum.IsDefined(item.Quality) || !definitions.TryGetValue(item.DefinitionId, out var definition)
                    || !definition.PlaceableObject || obj.Display != null &&
                        (item.DefinitionId != "sign" || !obj.Display.Valid(definitions)))
                    throw new InvalidDataException("Invalid world object or duplicate occupancy.");
        }
        if (world.SchemaVersion >= 24 && entities.Soil.IsDefault)
            throw new InvalidDataException("Missing soil data.");
        if (world.SchemaVersion < 24 && !entities.Soil.IsDefaultOrEmpty)
            throw new InvalidDataException("Unexpected legacy soil data.");
        if (world.SchemaVersion >= 24)
        {
            foreach (var tile in entities.Soil)
                if (tile is null || string.IsNullOrWhiteSpace(tile.LocationId)
                    || !locations.TryGetValue(tile.LocationId, out var land) || !SoilTile.CanTill(land, tile.Position)
                    || tile.TilledDayId < 1 || tile.TilledDayId > world.Calendar.DayId
                    || tile.Version < 0 || tile.Version > world.Revision || !tiles.Add((tile.LocationId, tile.Position)))
                    throw new InvalidDataException("Invalid soil tile or duplicate occupancy.");
        }
        if (world.SchemaVersion < 4)
        {
            if (!entities.Drops.IsDefaultOrEmpty) throw new InvalidDataException("Legacy snapshot cannot contain drops.");
        }
        else
        {
            if (entities.Drops.IsDefault) throw new InvalidDataException("Missing world drops.");
            var dropIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var drop in entities.Drops)
                if (drop is null || string.IsNullOrWhiteSpace(drop.Id) || !dropIds.Add(drop.Id) || ids.Contains(drop.Id)
                    || (world.SchemaVersion == 4 && (drop.ExpiresAtStep != 0 || drop.Claim is not null))
                    || (world.SchemaVersion >= 5 && (drop.ExpiresAtStep <= world.Calendar.Step
                        || (drop.Claim is { } claim && (claim.UntilStep <= world.Calendar.Step
                            || claim.UntilStep > drop.ExpiresAtStep || drop.Version == long.MaxValue
                            || !world.Players.Any(p => p.Id == claim.PlayerId)))))
                    || drop.Version < 0 || string.IsNullOrWhiteSpace(drop.LocationId)
                    || !locations.TryGetValue(drop.LocationId, out var location) || !location.Contains(drop.Position)
                    || !world.WasPlayer(drop.DroppedByPlayerId)
                    || drop.Item is not { } item || string.IsNullOrWhiteSpace(item.DefinitionId)
                    || !definitions.TryGetValue(item.DefinitionId, out var definition)
                    || item.Quantity < 1 || item.Quantity > definition.MaxStack || !Enum.IsDefined(item.Quality))
                    throw new InvalidDataException("Invalid world drop.");
        }
        EquipmentModel.Validate(world, definitions, inventories);
        ItemFlowModel.Validate(world, definitions, inventories);
        FertilizerState.Validate(world, definitions);
        CropState.Validate(world, definitions);
        GiantCrop.Validate(world, definitions);
        TreeState.Validate(world, definitions, locations, tiles);
        ForageSite.Validate(world, definitions);
        ResourceNode.Validate(world, definitions, locations, tiles);
        DailySearches.Validate(world);
        MachineState.Validate(world, definitions);
        ShippingState.Validate(world, definitions);
        ShopState.Validate(world, definitions);
        BuildingState.Validate(world, locations, tiles);
        FixtureState.Validate(world, locations, definitions);
        AnimalState.Validate(world, definitions);
        IncubatingEgg.Validate(world, definitions);
        Companions.Validate(world, locations);
        FishPondState.Validate(world, definitions);
        Fishing.Validate(world, locations, definitions);
        LostItem.Validate(world, definitions);
        NpcState.Validate(world, locations);
        var rewards = new RewardAudit(world);
        ObjectiveState.Validate(world, definitions, rewards);
        MailState.Validate(world, definitions, rewards);
        Bond.Validate(world);
        CommunityState.Validate(world, locations, rewards);
        IslandState.Validate(world, rewards);
        FestivalState.Validate(world, rewards);
        DiscoveryState.Validate(world, rewards);
        HarborStory.Validate(world);
        MinigameRecord.Validate(world, rewards);
        WorldEvents.Validate(world);
        rewards.Verify();
        if (owned.Count != inventories.Count) throw new InvalidDataException("Unowned inventory.");
    }
}

public sealed record OpenChest(Guid SessionId, string ChestId) : AwakePlayerCommand(SessionId);
public sealed record CloseChest(Guid SessionId, string ChestId, Guid LeaseId) : AwakePlayerCommand(SessionId);
public sealed record TransferItems(Guid SessionId, string SourceInventoryId, int SourceSlot,
    string TargetInventoryId, int TargetSlot, int Quantity, long ExpectedSourceVersion,
    long ExpectedTargetVersion, Guid? ChestLeaseId = null) : AwakePlayerCommand(SessionId);
public sealed record ChestOpened(long PlayerId, string ChestId, Guid SessionId, Guid LeaseId) : ServerEvent;
public sealed record ChestClosed(long PlayerId, string ChestId, Guid SessionId, Guid LeaseId, string Reason) : ServerEvent;
public sealed record ItemsTransferred(long PlayerId, string DefinitionId, ItemQuality Quality, int Quantity,
    ImmutableArray<SlotChange> Changes, ImmutableArray<InventoryVersion> Versions) : ServerEvent;
public sealed record ChestInventoryBaseline(ChestState Chest, InventoryState Inventory, Guid LeaseId) : ReplicationPayload;
