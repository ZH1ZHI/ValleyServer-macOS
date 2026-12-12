using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private bool InventoryLocked(string id) => ChestLocks.Any(l => _chests[l.Resource.Id].InventoryId == id);
    private bool MultipleEndpoints(ChestState chest) =>
        chest.SharedKind.HasValue && _chests.Values.Any(c => c.Id != chest.Id && c.InventoryId == chest.InventoryId);

    public Task<CommandResult> LinkGlobalInventoryAsync(LinkGlobalInventory command) => InvokeAsync(() =>
    {
        var error = CheckWorldWrite(command.ExpectedRevision);
        if (error != ErrorCode.None) return Reject(error);
        if (!Enum.IsDefined(command.Kind)) return Reject(ErrorCode.InvalidPayload);
        if (string.IsNullOrWhiteSpace(command.ChestId) || !_chests.TryGetValue(command.ChestId, out var chest)
            || string.IsNullOrWhiteSpace(command.SharedChestId) || !_chests.TryGetValue(command.SharedChestId, out var destination))
            return Reject(ErrorCode.InvalidContainer);
        if (chest.SharedKind == command.Kind && chest.InventoryId == destination.InventoryId) return NoChange();
        if (chest.SharedKind.HasValue || (chest != destination && destination.SharedKind != command.Kind))
            return Reject(ErrorCode.InvalidContainer);
        if (InventoryLocked(chest.InventoryId) || InventoryLocked(destination.InventoryId)) return Reject(ErrorCode.ContainerBusy);
        if (command.Kind == SharedContainerKind.Fridge && !FixtureState.Home(_locations[chest.LocationId], _buildings.Values))
            return Reject(ErrorCode.InvalidLocation);
        var original = _inventories[chest.InventoryId];
        if (chest != destination && original.Slots.Any(s => s != null)) return Reject(ErrorCode.ContainerNotEmpty);
        if (original.Slots.Length != _inventories[destination.InventoryId].Slots.Length) return Reject(ErrorCode.CapacityExceeded);
        if (chest.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        var next = chest with { SharedKind = command.Kind, InventoryId = destination.InventoryId, Version = chest.Version + 1 };
        _chests[chest.Id] = next;
        if (chest != destination) _inventories.Remove(original.Id);
        _revision++;
        Broadcast(Emit(new GlobalInventoryLinked(chest, next, chest != destination)));
        return Applied();
    });

    private void PublishFridge(InventoryState before, InventoryState after, string reason)
    {
        if (before.Version != after.Version && _chests.Values.Any(c => c.SharedKind == SharedContainerKind.Fridge
            && c.InventoryId == before.Id))
            Broadcast(Emit(new FridgeContentsChanged(before.Id, before.Version, after, reason)));
    }

    private CommandResult Cook(CookMeal c)
    {
        var error = CheckActor(c.SessionId, c.ExpectedMovementEpoch, out var actor);
        if (error != ErrorCode.None) return Reject(error);
        if (string.IsNullOrWhiteSpace(c.ChestId) || !_chests.TryGetValue(c.ChestId, out var chest)
            || chest.SharedKind != SharedContainerKind.Fridge) return Reject(ErrorCode.InvalidContainer);
        if (!CanReach(actor, chest)) return Reject(ErrorCode.OutOfReach);
        if (!_locks.TryGetValue(new(ResourceKind.Chest, chest.Id), out var lease)
            || lease.SessionId != actor.SessionId || lease.LeaseId != c.LeaseId) return Reject(ErrorCode.AccessDenied);
        var recipe = CraftingRecipes.Find(c.RecipeId, _itemDefinitions);
        if (recipe is not { Kitchen: true }) return Reject(ErrorCode.InvalidRecipe);
        var owner = _players[actor.PlayerId];
        if (!owner.KnownRecipes.Contains(recipe.Id)) return Reject(ErrorCode.RecipeNotLearned);
        var bag = _inventories[InventoryModel.BackpackId(owner.Id)];
        var fridge = _inventories[chest.InventoryId];
        if (bag.Version != c.ExpectedBackpackVersion || fridge.Version != c.ExpectedFridgeVersion) return Reject(ErrorCode.StaleInventory);
        if (bag.Version == long.MaxValue || fridge.Version == long.MaxValue) return Reject(ErrorCode.InvalidPhase);
        if (c.TargetSlot < 0 || c.TargetSlot >= bag.Slots.Length) return Reject(ErrorCode.InvalidSlot);

        var context = new MealContext(owner.Id, fridge.Id);
        var flows = new List<ItemFlow>();
        var next = new Dictionary<string, InventoryState> { [bag.Id] = bag, [fridge.Id] = fridge };
        void Plan(InventoryState original, int slot, ItemFlowKind kind, ItemStack quantity, ItemStack? after)
        {
            var current = next[original.Id];
            var version = new InventoryVersion(original.Id, original.Version, original.Version + 1);
            var change = new SlotChange(original.Id, slot, current.Slots[slot], after);
            flows.Add(new(Guid.NewGuid(), kind, $"cook:{recipe.Id}", quantity, change, version, _revision + 1, recipe.Id, Meal: context));
            next[original.Id] = current with
            {
                Version = version.After, Slots = current.Slots.SetItem(slot, after),
                ActiveSlot = current.ActiveSlot == slot && after == null ? null : current.ActiveSlot
            };
        }

        foreach (var ingredient in recipe.Ingredients)
        {
            int needed = ingredient.Quantity;
            foreach (var source in new[] { fridge, bag })
                for (int i = 0; i < source.Slots.Length && needed > 0; i++)
                {
                    var stack = next[source.Id].Slots[i];
                    if (stack == null || stack.DefinitionId != ingredient.DefinitionId || stack.Quality != ingredient.Quality) continue;
                    int used = Math.Min(needed, stack.Quantity);
                    Plan(source, i, ItemFlowKind.Consume, ingredient with { Quantity = used },
                        used == stack.Quantity ? null : stack with { Quantity = stack.Quantity - used });
                    needed -= used;
                }
            if (needed > 0) return Reject(ErrorCode.InsufficientItems);
        }
        var output = recipe.Output;
        error = CheckReturnSlot(next[bag.Id], c.TargetSlot, output);
        if (error != ErrorCode.None) return Reject(error);
        int quantity = (next[bag.Id].Slots[c.TargetSlot]?.Quantity ?? 0) + 1;
        Plan(bag, c.TargetSlot, ItemFlowKind.Grant, output, output with { Quantity = quantity });
        var activity = PlanCollection(owner, CollectionKind.Crafted, output.DefinitionId, 1, output.Quality, $"cook:{recipe.Id}");
        if (activity == null) return Reject(ErrorCode.CapacityExceeded);

        _players[owner.Id] = owner with { Activity = activity.State };
        _inventories[bag.Id] = next[bag.Id];
        _inventories[fridge.Id] = next[fridge.Id];
        _itemFlows = _itemFlows.AddRange(flows);
        foreach (var flow in flows) _flowsById.Add(flow.OperationId, flow);
        _revision++;
        foreach (var flow in flows)
            Broadcast(Emit(flow.Kind == ItemFlowKind.Consume ? new ItemsConsumed(flow) : new ItemsGranted(flow)));
        PublishSelection(owner.Id, bag, next[bag.Id]);
        PublishFridge(fridge, next[fridge.Id], "cooking");
        PublishActivity(activity);
        Broadcast(Emit(new MealCooked(owner.Id, recipe.Id, fridge.Id, output, flows.Select(f => f.OperationId).ToImmutableArray())));
        return Applied();
    }
}
