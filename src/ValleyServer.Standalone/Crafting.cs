using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed record RecipeDefinition(string Id, ImmutableArray<ItemStack> Ingredients, ItemStack Output, bool Kitchen = false)
{
    public SkillKind? Skill { get; init; }
    public int Level { get; init; }
    public string? Station { get; init; }
    public bool AnyQuality { get; init; }
    internal bool Matches(ItemStack material, ItemStack stack) =>
        material.DefinitionId == stack.DefinitionId && (AnyQuality || material.Quality == stack.Quality);
}

public static class CraftingRecipes
{
    private static RecipeDefinition Wild(int season, string id, string output, int level) =>
        new(id, StandardBundles.Find(13 + season)!.Items.Select(i => new ItemStack(StandardBundles.ItemId(i.ObjectId), 1))
            .ToImmutableArray(), new(output, 10)) { Skill = SkillKind.Foraging, Level = level, AnyQuality = true };

    // Instance items are never used as raw materials.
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
        new("wood-gate", [new("wood", 10)], new("gate", 1)),
        .. Workshop.Schematics,
        new("tapper", [new("wood", 40), new("cc-334", 2)], new("tapper", 1))
            { Skill = SkillKind.Foraging, Level = 4 },
        Wild(0, "spring-seeds", "seed-495", 1), Wild(1, "summer-seeds", "seed-496", 4),
        Wild(2, "fall-seeds", "seed-497", 6), Wild(3, "winter-seeds", "seed-498", 7),
        new("fiber-seeds", [new("cc-770", 1), new("cc-92", 5), new("cc-330", 1)], new("seed-885", 4))
            { Skill = SkillKind.Foraging, Level = 1 },
        new("trade-69", [new("cc-852", 5)], new("sapling-69", 1)) { Station = "IslandSouth" },
        new("trade-835", [new("cc-719", 75)], new("sapling-835", 1)) { Station = "IslandSouth" },
        new("trade-831", [new("cc-881", 2)], new("seed-831", 1)) { Station = "IslandSouth" },
        new("trade-833", [new("cc-851", 1)], new("seed-833", 1)) { Station = "IslandSouth" }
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
            _ when (recipe.Skill.HasValue || recipe.Station != null) && !output.IsInstance &&
                output.MaxStack >= recipe.Output.Quantity => recipe,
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
