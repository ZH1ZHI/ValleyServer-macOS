namespace ValleyServer.Standalone;

// Host requests carry the version seen by the rule that made the decision.
public sealed record GrantItems(Guid OperationId, string InventoryId, int Slot, ItemStack Item,
    long ExpectedVersion, string Source);
public sealed record ConsumeItems(Guid OperationId, string InventoryId, int Slot, ItemStack Item,
    long ExpectedVersion, string Destination);

public sealed record ProcessingCost(string Recipe, Guid? FuelId);
public enum ItemFlowKind { Grant, Consume }
// For grants RuleReference is the source and the inventory slot is the destination.
// For consumption the slot is the source and RuleReference is the destination.
public sealed record ItemFlow(Guid OperationId, ItemFlowKind Kind, string RuleReference,
    ItemStack Item, SlotChange Change, InventoryVersion InventoryVersion, long WorldRevision, string? RecipeId = null,
    string? BarterOfferId = null, Guid? ClosedOperationId = null, long? ShopDayId = null, MealContext? Meal = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RetailReceipt? Retail { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProcessingCost? Processing { get; init; }
}
public sealed record ItemsGranted(ItemFlow Flow) : ServerEvent;
public sealed record ItemsConsumed(ItemFlow Flow) : ServerEvent;

internal static class ItemFlowModel
{
    internal static bool ValidReference(string? value) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= 256 && value == value.Trim() && !value.Any(char.IsControl);

    internal static void Validate(WorldSnapshot world, Dictionary<string, ItemDefinition> definitions,
        Dictionary<string, InventoryState> inventories)
    {
        if (world.SchemaVersion < 6)
        {
            if (world.ItemFlows is { Count: > 0 }) throw new InvalidDataException("Unexpected item flow history.");
            return;
        }
        if (world.ItemFlows is null) throw new InvalidDataException("Missing item flow history.");
        var seen = new Dictionary<Guid, ItemFlow>();
        var closed = new HashSet<Guid>();
        var versions = new Dictionary<string, (long Revision, InventoryVersion Version)>(StringComparer.Ordinal);
        long revision = 0;
        ItemFlow? previous = null;
        foreach (var f in world.ItemFlows)
        {
            bool sameBatch = f is not null && previous is not null && f.WorldRevision == previous.WorldRevision
                && ((f.RecipeId != null && f.RecipeId == previous.RecipeId && f.Meal == previous.Meal
                        && (f.Meal != null || f.InventoryVersion == previous.InventoryVersion))
                    || (f.Retail != null && f.Retail == previous.Retail && f.InventoryVersion == previous.InventoryVersion)
                    || (f.BarterOfferId != null && f.BarterOfferId == previous.BarterOfferId && f.InventoryVersion == previous.InventoryVersion));
            if (f is null || !Enum.IsDefined(f.Kind) || f.OperationId == Guid.Empty || !seen.TryAdd(f.OperationId, f)
                || (!sameBatch && f.WorldRevision <= revision) || f.WorldRevision > world.Revision || !ValidReference(f.RuleReference)
                || f.Item is not { } item || string.IsNullOrWhiteSpace(item.DefinitionId)
                || !definitions.TryGetValue(item.DefinitionId, out var definition) || !Enum.IsDefined(item.Quality)
                || item.Quantity < 1 || item.Quantity > definition.MaxStack
                || f.Change is not { } change || string.IsNullOrWhiteSpace(change.InventoryId) || change.Slot is < 0 or >= 1024
                || f.InventoryVersion is not { } v || v.InventoryId != change.InventoryId
                || v.Before < 0 || (versions.TryGetValue(v.InventoryId, out var last)
                    && (last.Revision == f.WorldRevision ? last.Version != v : v.Before < last.Version.After)) || v.Before == long.MaxValue || v.After != v.Before + 1
                || (inventories.TryGetValue(v.InventoryId, out var current) && current.Version < v.After))
                throw new InvalidDataException("Invalid item flow.");
            if (f.Processing is { } run)
            {
                if (f.Kind != ItemFlowKind.Consume || !f.RuleReference.StartsWith("machine:", StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(run.Recipe) || !MachineRecipe.ById.TryGetValue(run.Recipe, out var recipe) || recipe.Rule == null ||
                    f.Item.DefinitionId != recipe.InputId || f.Item.Quantity != recipe.InputCount ||
                    recipe.NeedsFuel != run.FuelId.HasValue || run.FuelId is Guid key &&
                    (!seen.TryGetValue(key, out var fuel) || fuel.Kind != ItemFlowKind.Consume ||
                     fuel.RuleReference != $"fuel:{f.OperationId:N}" || fuel.Item != new ItemStack("cc-382", 1) ||
                     fuel.WorldRevision + 1 != f.WorldRevision || fuel.Change.InventoryId != f.Change.InventoryId ||
                     fuel.InventoryVersion.After != f.InventoryVersion.Before))
                    throw new InvalidDataException("Invalid machine recipe or missing fuel.");
            }
            if (f.ClosedOperationId is Guid parent)
            {
                if (world.SchemaVersion < 35 || f.Kind != ItemFlowKind.Grant || !closed.Add(parent)
                    || !seen.TryGetValue(parent, out var cost) || cost.Kind != ItemFlowKind.Consume
                    || cost.WorldRevision >= f.WorldRevision || !ValidClosure(cost, f))
                    throw new InvalidDataException("Invalid or repeated settlement of an item flow.");
            }
            if (f.Retail != null && world.SchemaVersion < 35)
                throw new InvalidDataException("Unexpected retail receipt.");
            if (f.ShopDayId is long day && (world.SchemaVersion < 35 || day < 1 || day > world.Calendar.DayId
                || f.Kind != ItemFlowKind.Grant || ShopOffer.Find(f.Item.DefinitionId) is not { } offer
                || f.RuleReference != ShopState.Source(offer, day)))
                throw new InvalidDataException("Invalid shop day.");
            if (f.BarterOfferId is not null && (world.SchemaVersion < 34 || f.RecipeId != null
                || !world.IsRetiredBag(v.InventoryId) && !world.Players.Any(p => InventoryModel.BackpackId(p.Id) == v.InventoryId)))
                throw new InvalidDataException("Invalid barter reference.");
            if (f.Meal is { } meal)
            {
                if (world.SchemaVersion < 39 || f.RecipeId == null || f.RuleReference != $"cook:{f.RecipeId}"
                    || string.IsNullOrWhiteSpace(meal.FridgeId) || meal.FridgeId == InventoryModel.BackpackId(meal.PlayerId)
                    || (!world.RetiredPlayers.Contains(meal.PlayerId) && !world.Players.Any(p => p.Id == meal.PlayerId && p.KnownRecipes.Contains(f.RecipeId)))
                    || (v.InventoryId != InventoryModel.BackpackId(meal.PlayerId)
                        && (v.InventoryId != meal.FridgeId || f.Kind != ItemFlowKind.Consume))
                    || (inventories.ContainsKey(meal.FridgeId) && !world.Entities!.Chests.Any(c => c.InventoryId == meal.FridgeId
                        && c.SharedKind == SharedContainerKind.Fridge)))
                    throw new InvalidDataException("Invalid cooking endpoint.");
            }
            else if (f.RecipeId is not null && (world.SchemaVersion < 13 || f.RuleReference != $"craft:{f.RecipeId}"
                || !world.IsRetiredBag(v.InventoryId) && !world.Players.Any(p => InventoryModel.BackpackId(p.Id) == v.InventoryId && p.KnownRecipes.Contains(f.RecipeId))))
                throw new InvalidDataException("Invalid crafting reference.");
            // A removed chest still has a valid historical inventory endpoint.
            bool Matches(ItemStack? stack) => stack is null || (stack.DefinitionId == item.DefinitionId
                && (stack.Instance?.ValidCharge(definition) ?? definition.WaterCapacity is null)
                && stack.Quality == item.Quality && stack.Quantity >= 1 && stack.Quantity <= definition.MaxStack);
            long delta = (long)(change.After?.Quantity ?? 0) - (change.Before?.Quantity ?? 0);
            if (item.Instance?.ValidCharge(definition) == false || !Matches(change.Before) || !Matches(change.After) || delta != (f.Kind == ItemFlowKind.Grant ? item.Quantity : -item.Quantity))
                throw new InvalidDataException("Item flow quantity or quality mismatch.");
            versions[v.InventoryId] = (f.WorldRevision, v);
            previous = f;
            revision = f.WorldRevision;
        }
        foreach (var batch in world.ItemFlows.Where(f => f.BarterOfferId != null).GroupBy(f => f.WorldRevision))
        {
            if (batch.ToArray() is not [var cost, var grant] || cost.Kind != ItemFlowKind.Consume || grant.Kind != ItemFlowKind.Grant
                || ShopOffer.Find(grant.BarterOfferId!) is not { BarterItem: not null } offer || !offer.Available(definitions)
                || grant.Item.DefinitionId != offer.ItemId || grant.Item.Quality != ItemQuality.Normal
                || cost.Item.DefinitionId != offer.BarterItem || grant.Item.Quantity > offer.PerPlayer
                || (long)grant.Item.Quantity * offer.UnitCost != cost.Item.Quantity || cost.RuleReference != grant.RuleReference
                || (cost.Change.Slot == grant.Change.Slot && cost.Change.After != grant.Change.Before))
                throw new InvalidDataException("Invalid barter exchange.");
        }
        foreach (var batch in world.ItemFlows.Where(f => f.RecipeId is not null).GroupBy(f => f.WorldRevision))
            ValidateCraft(batch, definitions);
    }

    private static bool ValidClosure(ItemFlow cost, ItemFlow grant)
    {
        bool returned = grant.Item == cost.Item && grant.Change.InventoryId == cost.Change.InventoryId;
        if (grant.RuleReference == $"recovered:{cost.OperationId:N}")
            return returned && cost.RuleReference.StartsWith("lost:", StringComparison.Ordinal);
        if (grant.RuleReference == $"unship:{cost.OperationId:N}")
            return returned && cost.RuleReference.StartsWith("shipping:", StringComparison.Ordinal);
        if (grant.RuleReference == $"pot-output:{cost.OperationId:N}")
            return cost.RuleReference.StartsWith("pot:", StringComparison.Ordinal) && cost.Item is { DefinitionId: "bait", Quantity: 1 }
                && grant.Item is { DefinitionId: "river-fish" or "lake-fish", Quantity: 1, Quality: ItemQuality.Normal };
        if (!cost.RuleReference.StartsWith("machine:", StringComparison.Ordinal)) return false;
        if (grant.RuleReference == $"refund:{cost.OperationId:N}") return returned && cost.Processing == null;
        if (grant.RuleReference != $"output:{cost.OperationId:N}") return false;
        if (cost.Processing is { } run)
            return grant.Item == MachineRecipe.ById[run.Recipe].Result(cost.Item, cost.OperationId);
        return MachineRecipe.All.Any(r => r.Rule == null &&
            cost.Item.DefinitionId == r.InputId && cost.Item.Quantity == r.InputCount
            && grant.Item == new ItemStack(r.OutputId, 1, cost.Item.Quality));
    }

    private static void ValidateCraft(IEnumerable<ItemFlow> batch, Dictionary<string, ItemDefinition> definitions)
    {
        var recipe = CraftingRecipes.Find(batch.First().RecipeId!, definitions)
            ?? throw new InvalidDataException("Unknown crafting recipe.");
        var costs = new Dictionary<string, long>(StringComparer.Ordinal);
        if (recipe.Kitchen != (batch.First().Meal != null)) throw new InvalidDataException("Wrong recipe station.");
        var slots = new Dictionary<(string, int), ItemStack?>();
        long produced = 0;
        foreach (var flow in batch)
        {
            if (slots.TryGetValue((flow.Change.InventoryId, flow.Change.Slot), out var last) && last != flow.Change.Before)
                throw new InvalidDataException("Discontinuous crafting slot changes.");
            slots[(flow.Change.InventoryId, flow.Change.Slot)] = flow.Change.After;
            var item = flow.Item;
            if (flow.Kind == ItemFlowKind.Grant)
            {
                if (item.DefinitionId != recipe.Output.DefinitionId || item.Quality != recipe.Output.Quality)
                    throw new InvalidDataException("Invalid crafting output.");
                produced += item.Quantity;
            }
            else
            {
                if (produced != 0 || !recipe.Ingredients.Any(i => recipe.Matches(i, item)))
                    throw new InvalidDataException("Invalid crafting ingredient.");
                costs[item.DefinitionId] = costs.GetValueOrDefault(item.DefinitionId) + item.Quantity;
            }
        }
        long count = produced / recipe.Output.Quantity;
        if (count == 0 || (recipe.Kitchen && count != 1) || produced % recipe.Output.Quantity != 0
            || recipe.Ingredients.Any(i => costs.GetValueOrDefault(i.DefinitionId) != count * i.Quantity))
            throw new InvalidDataException("Incomplete crafting transaction.");
    }
}
