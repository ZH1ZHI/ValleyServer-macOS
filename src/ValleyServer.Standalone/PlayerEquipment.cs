using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum EquipmentSlot { Hat, Boots, LeftRing, RightRing }
public enum EquipmentKind { Hat, Boots, Ring }
public sealed record ItemInstance(Guid Id, int UpgradeLevel = 0, int Durability = 100, int? Charge = null, RuneKind? Rune = null)
{
    internal static ItemInstance Create(ItemDefinition? definition = null) => new(Guid.NewGuid(), Charge: definition?.WaterCapacity);
    internal int? Capacity(ItemDefinition definition) =>
        definition is { Id: "watering-can", WaterCapacity: SmithUpgrade.BaseWater }
            ? SmithUpgrade.CanCapacity(UpgradeLevel) : definition.WaterCapacity;
    internal bool ValidCharge(ItemDefinition definition) => Capacity(definition) is int capacity
        ? Charge is int value && value >= 0 && value <= capacity : Charge is null;
}

// Host-only rule input. The inventory version identifies the exact contents being edited.
public sealed record ChangeItemAttributes(string InventoryId, int Slot, long ExpectedVersion,
    ItemQuality Quality, int? UpgradeLevel = null, int? Durability = null);
public sealed record EquipItem(Guid SessionId, int SourceSlot, EquipmentSlot Slot, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);
public sealed record UnequipItem(Guid SessionId, EquipmentSlot Slot, int TargetSlot, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);
public sealed record SelectActiveItem(Guid SessionId, int? Slot, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId);

public sealed record ItemAttributesChanged(SlotChange Change, InventoryVersion Version) : ServerEvent;
public sealed record EquipmentChanged(long PlayerId, EquipmentSlot Slot, ItemStack? Before, ItemStack? After,
    SlotChange BackpackChange, InventoryVersion BackpackVersion) : ServerEvent;
public sealed record ActiveItemChanged(long PlayerId, int? BeforeSlot, int? AfterSlot, ItemStack? Item,
    InventoryVersion BackpackVersion) : ServerEvent;

internal static class EquipmentModel
{
    internal static readonly ImmutableArray<ItemDefinition> Definitions =
        [new("hat", "Sample hat", 1, Equipment: EquipmentKind.Hat),
         new("boots", "Sample boots", 1, Equipment: EquipmentKind.Boots),
         new("ring", "Sample ring", 1, Equipment: EquipmentKind.Ring)];

    internal static bool Fits(EquipmentKind? kind, EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Hat => kind == EquipmentKind.Hat,
        EquipmentSlot.Boots => kind == EquipmentKind.Boots,
        EquipmentSlot.LeftRing or EquipmentSlot.RightRing => kind == EquipmentKind.Ring,
        _ => false
    };

    internal static WorldEntities Upgrade(WorldEntities entities)
    {
        var definitions = entities.ItemDefinitions;
        foreach (var sample in Definitions)
            if (!definitions.Any(d => d.Id == sample.Id)) definitions = definitions.Add(sample);
        var unique = definitions.Where(d => d.IsInstance).ToDictionary(d => d.Id, StringComparer.Ordinal);
        ItemStack UpgradeStack(ItemStack stack) => unique.TryGetValue(stack.DefinitionId, out var definition) && stack.Instance is null
            ? stack with { Instance = ItemInstance.Create(definition) } : stack;
        return entities with
        {
            ItemDefinitions = definitions,
            Inventories = entities.Inventories.Select(i => i with
            {
                Slots = i.Slots.Select(s => s is null ? null : UpgradeStack(s)).ToImmutableArray()
            }).ToImmutableArray(),
            Drops = entities.Drops.Select(d => d with { Item = UpgradeStack(d.Item) }).ToImmutableArray()
        };
    }

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions,
        Dictionary<string, InventoryState> inventories)
    {
        var instances = new HashSet<Guid>();
        var orders = new HashSet<Guid>();
        void Inspect(ItemStack item)
        {
            if (item.Instance is null)
            {
                if (world.SchemaVersion >= 12 && definitions[item.DefinitionId].IsInstance)
                    throw new InvalidDataException("Missing item instance.");
                return;
            }
            var instance = item.Instance;
            if (!definitions[item.DefinitionId].IsInstance || item.Quantity != 1 || instance.Id == Guid.Empty
                || (instance.Rune is { } rune && (world.SchemaVersion < 45 || !Enum.IsDefined(rune)
                    || definitions[item.DefinitionId].Equipment != EquipmentKind.Ring))
                || !instance.ValidCharge(definitions[item.DefinitionId])
                || !instances.Add(instance.Id) || instance.UpgradeLevel is < 0 or > 10 || instance.Durability is < 0 or > 100)
                throw new InvalidDataException("Invalid or duplicated item instance.");
        }
        var entities = world.Entities!;
        foreach (var inventory in inventories.Values)
        {
            if (inventory.ActiveSlot is int index && (world.SchemaVersion < 12 || index < 0 || index >= inventory.Slots.Length
                || inventory.Slots[index] is null || !world.Players.Any(p => InventoryModel.BackpackId(p.Id) == inventory.Id)))
                throw new InvalidDataException("Invalid active backpack slot.");
            foreach (var item in inventory.Slots.OfType<ItemStack>()) Inspect(item);
        }
        if (!entities.Drops.IsDefault) foreach (var drop in entities.Drops) Inspect(drop.Item);
        foreach (var chest in entities.Chests)
            if (chest.ReturnItem is { } returned) Inspect(returned);
        if (!entities.Objects.IsDefault) foreach (var obj in entities.Objects) Inspect(obj.ReturnItem);
        foreach (var player in world.Players)
        {
            if (player.Upgrade is { } order)
            {
                if (!order.Valid(world, player.Id, definitions) || !orders.Add(order.Id))
                    throw new InvalidDataException("Invalid tool upgrade order.");
                Inspect(order.Tool);
            }
            if (player.Equipment is null || (world.SchemaVersion < 12 && player.Equipment.Count != 0))
                throw new InvalidDataException("Invalid equipment collection.");
            foreach (var (slot, item) in player.Equipment)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.DefinitionId) || !Enum.IsDefined(item.Quality)
                    || !definitions.TryGetValue(item.DefinitionId, out var definition) || !Fits(definition.Equipment, slot))
                    throw new InvalidDataException("Invalid equipped item.");
                Inspect(item);
            }
        }
    }
}
