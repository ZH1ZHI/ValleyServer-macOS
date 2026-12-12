using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public enum SharedContainerKind { Storage, Fridge }

// The first endpoint points at itself. Subsequent links replace an empty local inventory.
public sealed record LinkGlobalInventory(string ChestId, string SharedChestId, SharedContainerKind Kind, long ExpectedRevision);
public sealed record GlobalInventoryLinked(ChestState Before, ChestState After, bool PreviousInventoryRemoved) : ServerEvent;
public sealed record FridgeContentsChanged(string InventoryId, long PreviousVersion, InventoryState Inventory, string Reason) : ServerEvent;

public sealed record CookMeal(Guid SessionId, string RecipeId, string ChestId, Guid LeaseId, int TargetSlot,
    long ExpectedBackpackVersion, long ExpectedFridgeVersion, long ExpectedMovementEpoch) : AwakePlayerCommand(SessionId);
public sealed record MealContext(long PlayerId, string FridgeId);
public sealed record MealCooked(long PlayerId, string RecipeId, string FridgeId, ItemStack Meal, ImmutableArray<Guid> FlowIds)
    : ServerEvent;
