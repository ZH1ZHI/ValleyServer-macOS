using System.Text.Json;
using ValleyServer.Standalone;

static class CraftingTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static InventoryState Bag(WorldSnapshot world) => world.Entities!.Inventories.Single(i => i.Id == "player:1");
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    public static async Task Learning()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e); var b = await Join(e, 2);
        var learn = new LearnRecipe(1, "sign", "quest:1");
        var craft = new CraftItem(a, "sign", 1, 0);
        var original = (await e.InspectAsync()).World;
        Check((await e.ExecuteAsync(craft)).Error == ErrorCode.RecipeNotLearned, "locked");
        Check((await e.LearnRecipeAsync(learn with { RecipeId = "unknown" })).Error == ErrorCode.InvalidRecipe, "unknown recipe");
        Check((await e.LearnRecipeAsync(learn with { PlayerId = 99 })).Error == ErrorCode.RoleUnavailable, "unknown player");
        Check((await e.LearnRecipeAsync(learn with { Source = "" })).Error == ErrorCode.InvalidPayload, "source required");
        var race = await Task.WhenAll(e.LearnRecipeAsync(learn), e.LearnRecipeAsync(learn));
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Any(r => r.Kind == ResultKind.NoChange), "learn once");
        Check((await e.ExecuteAsync(craft with { SessionId = b })).Error == ErrorCode.RecipeNotLearned, "individual unlock");
        Check((await e.ExecuteAsync(craft with { SessionId = Guid.Empty })).Error == ErrorCode.InvalidSession, "session required");
        Check((await e.ExecuteAsync(craft with { Count = 0 })).Error == ErrorCode.InvalidPayload, "positive count");
        Check((await e.ExecuteAsync(craft with { Count = int.MaxValue })).Error == ErrorCode.InsufficientItems, "safe multiplication");
        var w = (await e.InspectAsync()).World;
        Check(w.Revision == original.Revision + 1 && Bag(w) == Bag(original) && w.ItemFlows!.Count == 0, "only unlock committed");
        Check((await e.EventsAsync()).Select(x => x.Payload).OfType<RecipeLearned>().Single() is
            { PlayerId: 1, RecipeId: "sign", Source: "quest:1" }, "learning fact");
    }

    public static async Task Batch()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.LearnRecipeAsync(new(1, "chest", "level"));
        await e.ExecuteAsync(new TransferItems(a, "player:1", 0, "player:1", 2, 3, 0, 0));
        await e.DrainOutboundAsync(a);
        var before = (await e.InspectAsync()).World;
        var request = new CraftItem(a, "chest", 2, 1);
        var results = await Task.WhenAll(e.ExecuteAsync(request), e.ExecuteAsync(request));
        Check(results.Count(x => x.Kind == ResultKind.Applied) == 1 && results.Any(x => x.Error == ErrorCode.StaleInventory), "only one batch");
        var w = (await e.InspectAsync()).World;
        var bag = Bag(w);
        Check(bag.Slots[0] is null && bag.Slots[2] is null && bag.Slots[1]!.Quantity == 1 && bag.Slots[4]!.Quantity == 4, "split costs and merge");
        Check(Bag(before).Slots[0]!.Quantity == 7 && w.Revision == before.Revision + 1 && bag.Version == 2, "one immutable commit");
        var log = (await e.DrainOutboundAsync(a)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        Check(log.Select(x => x.Payload).ToArray() is [ItemsConsumed, ItemsConsumed, ItemsConsumed, ItemsGranted, ItemCrafted { Count: 2 } summary,
            StatChanged { Stat: PlayerStat.ItemsCrafted, After.Value: 2 }, CollectionEntryRecorded { Category: CollectionKind.Crafted, After.Count: 2 }]
            && summary.FlowIds.SequenceEqual(w.ItemFlows!.Select(x => x.OperationId)), "summary links exact flows");
        Check(log.All(x => x.WorldRevision == w.Revision && x.CausationId == log[0].CausationId), "shared revision and cause");
        InitialWorld.Validate(w);
    }

    public static async Task Capacity()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.LearnRecipeAsync(new(1, "tool", "level"));
        await e.ExecuteAsync(new SortInventory(a, "player:1", 0));
        await e.ResizeInventoryAsync(new(1, 3, 1));
        await e.ExecuteAsync(new SelectActiveItem(a, 2, 2));
        await e.DrainOutboundAsync(a);
        var before = JsonSerializer.Serialize((await e.InspectAsync()).World);
        Check((await e.ExecuteAsync(new CraftItem(a, "tool", 1, 3))).Error == ErrorCode.InventoryFull, "no room");
        Check((await e.ExecuteAsync(new CraftItem(a, "tool", 5, 3))).Error == ErrorCode.InventoryFull, "partial output rollback");
        Check(JsonSerializer.Serialize((await e.InspectAsync()).World) == before && (await e.DrainOutboundAsync(a)).IsEmpty, "no state, ledger or events");
        await e.ChangeItemAttributesAsync(new("player:1", 1, 3, ItemQuality.Gold));
        Check((await e.ExecuteAsync(new CraftItem(a, "tool", 1, 4))).Error == ErrorCode.InsufficientItems, "exact quality");
        Check(Bag((await e.InspectAsync()).World).Slots[2]!.Quantity == 10, "first ingredient restored");
        await e.ChangeItemAttributesAsync(new("player:1", 1, 4, ItemQuality.Normal));
        await e.ConsumeItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("wood", 8), 5, "fixture"));
        Check((await e.ExecuteAsync(new CraftItem(a, "tool", 1, 6))).Kind == ResultKind.Applied, "reuse freed slot");
        var w = (await e.InspectAsync()).World;
        Check(Bag(w).ActiveSlot is null && Bag(w).Slots[2] is { DefinitionId: "tool", Instance: not null }, "clear hand before reuse");
        Check((await e.EventsAsync()).Last().Payload is ActiveItemChanged { AfterSlot: null }, "selection event");
        InitialWorld.Validate(w);
    }

    public static async Task Persistence()
    {
        string path = Path.Combine(Path.GetTempPath(), "craft-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            var old = InitialWorld.Create() with { SchemaVersion = 12 };
            await store.WriteAsync(Guid.NewGuid(), old);
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var w = (await e.InspectAsync()).World;
                Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == 1 && w.Players.All(p => p.KnownRecipes.IsEmpty), "upgrade without free unlocks");
                await e.LearnRecipeAsync(new(1, "tool", "reward"));
                var a = await Join(e);
                await e.ExecuteAsync(new CraftItem(a, "tool", 2, 0));
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var session = await Join(restored);
            var snapshot = (await restored.DrainOutboundAsync(session)).Select(x => x.Payload).OfType<JoinBaseline>().Single().World;
            Check(snapshot.Players.Single(p => p.Id == 1).KnownRecipes.SequenceEqual(["tool"]), "learned recipe restored");
            var tools = Bag(snapshot).Slots.OfType<ItemStack>().Where(s => s.DefinitionId == "tool").ToArray();
            Check(tools.Length == 2 && tools.Select(t => t.Instance!.Id).Distinct().Count() == 2, "individual output identities");
            Check((await restored.ExecuteAsync(new CraftItem(session, "tool", 2, 0))).Error == ErrorCode.StaleInventory, "durable replay guard");
            snapshot = (await restored.InspectAsync()).World;
            InitialWorld.Validate(snapshot);
            var first = snapshot.Players[0];
            foreach (var invalid in new[] {
                snapshot with { Players = snapshot.Players.SetItem(0, first with { KnownRecipes = ["unknown"] }) },
                snapshot with { Players = snapshot.Players.SetItem(0, first with { KnownRecipes = ["tool", "tool"] }) },
                snapshot with { ItemFlows = snapshot.ItemFlows!.RemoveAt(0) } })
            {
                try { InitialWorld.Validate(invalid); }
                catch (InvalidDataException) { continue; }
                throw new Exception("invalid recipe or incomplete ledger accepted");
            }
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
