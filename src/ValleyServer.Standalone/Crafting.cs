using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record RecipeDefinition(string Id, ImmutableArray<ItemStack> Ingredients, ItemStack Output, bool Kitchen = false);

public static class CraftingRecipes
{
    // Synthetic rules. Ingredients specify an exact quality; instance items are never used as raw materials.
    public static ImmutableArray<RecipeDefinition> All { get; } =
    [
        new("stew", [new("turnip", 1), new("bean", 1)], new("stew", 1), Kitchen: true),
        new("sign", [new("wood", 2)], new("sign", 1)),
        new("chest", [new("wood", 5), new("stone", 2)], new("chest", 1)),
        new("tool", [new("wood", 2), new("stone", 1)], new("tool", 1)),
        // Explicit alternate costs keep existing recipe IDs and their item ledgers stable.
        new("wood-chest", [new("wood", 50)], new("chest", 1)),
        new("wood-sign", [new("wood", 25)], new("sign", 1)),
        new("wood-fence", [new("wood", 2)], new("fence", 1)),
        new("wood-gate", [new("wood", 10)], new("gate", 1))
    ];

    internal static RecipeDefinition? Find(string id, Dictionary<string, ItemDefinition> items)
    {
        var recipe = All.FirstOrDefault(r => r.Id == id);
        if (recipe is null || !items.TryGetValue(recipe.Output.DefinitionId, out var output)) return null;
        if (recipe.Ingredients.Any(i => !items.TryGetValue(i.DefinitionId, out var material)
            || material.IsInstance || material.PlaceableObject || material.ChestCapacity.HasValue)) return null;
        return id switch
        {
            "stew" when output.Food != null && !output.IsInstance => recipe,
            "wood-fence" when output.Fixture == FixtureKind.Fence => recipe,
            "wood-gate" when output.Fixture == FixtureKind.Gate => recipe,
            "sign" or "wood-sign" when output.PlaceableObject => recipe,
            "chest" or "wood-chest" when output.ChestCapacity.HasValue && output.BaseChestId is null => recipe,
            "tool" when output.IsInstance && output.Equipment is null => recipe,
            _ => null
        };
    }
}

public sealed record LearnRecipe(long PlayerId, string RecipeId, string Source);
public sealed record CraftItem(Guid SessionId, string RecipeId, int Count, long ExpectedBackpackVersion) : AwakePlayerCommand(SessionId)
{
    public int VisibleSlots { get; init; } = int.MaxValue;
}

public sealed record RecipeLearned(long PlayerId, string RecipeId, string Source) : ServerEvent;
// Slot deltas are published by ItemsConsumed and ItemsGranted; this summary links those ledger entries.
public sealed record ItemCrafted(long PlayerId, string RecipeId, int Count, InventoryVersion BackpackVersion,
    ImmutableArray<Guid> FlowIds) : ServerEvent;
