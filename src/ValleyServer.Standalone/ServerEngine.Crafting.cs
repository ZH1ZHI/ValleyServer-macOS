using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    public Task<CommandResult> LearnRecipeAsync(LearnRecipe command) => InvokeAsync(() =>
    {
        if (_phase == WorldPhase.Stopping) return Reject(ErrorCode.ServerStopping);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (!_players.TryGetValue(command.PlayerId, out var player)) return Reject(ErrorCode.RoleUnavailable);
        if (!ItemFlowModel.ValidReference(command.Source)) return Reject(ErrorCode.InvalidPayload);
        if (CraftingRecipes.Find(command.RecipeId, _itemDefinitions) is null) return Reject(ErrorCode.InvalidRecipe);
        if (player.KnownRecipes.Contains(command.RecipeId)) return NoChange();
        if (_revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        _players[player.Id] = player with { KnownRecipes = player.KnownRecipes.Add(command.RecipeId) };
        _revision++;
        Broadcast(Emit(new RecipeLearned(player.Id, command.RecipeId, command.Source)));
        return Applied();
    });

    private CommandResult Craft(CraftItem command)
    {
        if (!TryPlayer(command.SessionId, out var player)) return Reject(ErrorCode.InvalidSession);
        if (_phase != WorldPhase.Running) return Reject(ErrorCode.InvalidPhase);
        if (command.Count <= 0 || command.VisibleSlots <= 0) return Reject(ErrorCode.InvalidPayload);
        var recipe = CraftingRecipes.Find(command.RecipeId, _itemDefinitions);
        if (recipe is null || recipe.Kitchen) return Reject(ErrorCode.InvalidRecipe);
        var owner = _players[player.PlayerId];
        if (recipe.Station != null && player.LocationId != recipe.Station) return Reject(ErrorCode.InvalidLocation);
        if (recipe.Skill is { } skill && owner.Skills[skill].Level < recipe.Level) return Reject(ErrorCode.SkillLevelTooLow);
        bool learn = !owner.KnownRecipes.Contains(recipe.Id);
        if (learn && recipe.Station == null && recipe.Skill == null) return Reject(ErrorCode.RecipeNotLearned);
        var bag = _inventories[InventoryModel.BackpackId(player.PlayerId)];
        if (bag.Version != command.ExpectedBackpackVersion) return Reject(ErrorCode.StaleInventory);
        if (bag.Version == long.MaxValue || _revision == long.MaxValue) return Reject(ErrorCode.InvalidPhase);

        int limit = Math.Min(command.VisibleSlots, bag.Slots.Length);
        var slots = bag.Slots.ToBuilder();
        var active = bag.ActiveSlot;
        var version = new InventoryVersion(bag.Id, bag.Version, bag.Version + 1);
        var flows = new List<ItemFlow>();
        void Plan(ItemFlowKind kind, int index, ItemStack amount, ItemStack? after)
        {
            var change = new SlotChange(bag.Id, index, slots[index], after);
            flows.Add(new(Guid.NewGuid(), kind, $"craft:{recipe.Id}", amount, change, version, _revision + 1, recipe.Id));
            slots[index] = after;
            if (active == index && after is null) active = null;
        }

        foreach (var ingredient in recipe.Ingredients)
        {
            long needed = (long)ingredient.Quantity * command.Count;
            for (int i = 0; i < limit && needed > 0; i++)
            {
                var stack = slots[i];
                if (stack is null || !recipe.Matches(ingredient, stack)) continue;
                int taken = (int)Math.Min(needed, stack.Quantity);
                Plan(ItemFlowKind.Consume, i, stack with { Quantity = taken },
                    taken == stack.Quantity ? null : stack with { Quantity = stack.Quantity - taken });
                needed -= taken;
            }
            if (needed > 0) return Reject(ErrorCode.InsufficientItems);
        }

        var output = recipe.Output;
        var definition = _itemDefinitions[output.DefinitionId];
        long remaining = (long)output.Quantity * command.Count;
        // Fill compatible stacks before using empty slots, including those freed by the recipe.
        foreach (bool fillEmpty in new[] { false, true })
        {
            for (int i = 0; i < limit && remaining > 0; i++)
            {
                var stack = slots[i];
                if ((stack is null) != fillEmpty) continue;
                if (stack is not null && (stack.DefinitionId != output.DefinitionId || stack.Quality != output.Quality)) continue;
                int current = stack?.Quantity ?? 0;
                int added = (int)Math.Min(remaining, definition.MaxStack - current);
                if (added == 0) continue;
                var result = output with { Quantity = current + added, Instance = definition.IsInstance ? ItemInstance.Create(definition) : null };
                Plan(ItemFlowKind.Grant, i, output with { Quantity = added }, result);
                remaining -= added;
            }
        }
        if (remaining > 0) return Reject(ErrorCode.InventoryFull);

        var change = PlanCollection(owner, CollectionKind.Crafted, output.DefinitionId,
            (long)output.Quantity * command.Count, output.Quality, $"craft:{recipe.Id}");
        if (change is null) return Reject(ErrorCode.CapacityExceeded);
        var updated = bag with { Slots = slots.ToImmutable(), ActiveSlot = active, Version = version.After };
        _players[owner.Id] = owner with { Activity = change.State,
            KnownRecipes = learn ? owner.KnownRecipes.Add(recipe.Id) : owner.KnownRecipes };
        _inventories[bag.Id] = updated;
        _itemFlows = _itemFlows.AddRange(flows);
        foreach (var flow in flows) _flowsById.Add(flow.OperationId, flow);
        _revision++;
        if (learn) Broadcast(Emit(new RecipeLearned(player.PlayerId, recipe.Id, recipe.Station ?? "skill")));
        foreach (var flow in flows)
            Broadcast(Emit(flow.Kind == ItemFlowKind.Consume ? new ItemsConsumed(flow) : new ItemsGranted(flow)));
        Broadcast(Emit(new ItemCrafted(player.PlayerId, recipe.Id, command.Count, version,
            flows.Select(f => f.OperationId).ToImmutableArray())));
        PublishActivity(change);
        PublishSelection(player.PlayerId, bag, updated);
        return Applied();
    }
}
