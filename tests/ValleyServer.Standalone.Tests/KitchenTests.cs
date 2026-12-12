using ValleyServer.Standalone;
using static FarmFixture;

static class KitchenTests
{
    public static Task Shared() => WithDisk(async store =>
    {
        string alias;
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 38 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            await Apply(e, new PlaceChest(a, 4, new(2, 3), 0));
            var w = await Snapshot(e);
            var chest = w.Entities!.Chests.Single(c => c.Id != "starter");
            alias = chest.Id;
            await Host(e.LinkGlobalInventoryAsync(new("starter", "starter", SharedContainerKind.Storage, w.Revision)));
            var link = new LinkGlobalInventory(alias, "starter", SharedContainerKind.Storage, w.Revision + 1);
            await Host(e.LinkGlobalInventoryAsync(link));
            await Host(e.LinkGlobalInventoryAsync(link), ErrorCode.StaleEntity);
            await Apply(e, new OpenChest(a, alias));
            await RejectWith(e, new OpenChest(b, "starter"), ErrorCode.ContainerBusy);
            await Host(e.ResizeContainerAsync(new("starter", 10, 1, 0)), ErrorCode.ContainerBusy);
            await RejectWith(e, new RemoveChest(b, "starter", 4, 1, 0, 0), ErrorCode.ContainerBusy);
            var access = (await e.InspectAsync()).ChestAccess.Single();
            await Apply(e, new TransferItems(a, "chest:starter", 0, "player:1", 0, 3, 0, 1, access.LeaseId));
            await Apply(e, new LeavePlayer(a));
            await Apply(e, new OpenChest(b, "starter"));
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var w2 = await Snapshot(r);
        var entities = w2.Entities!;
        Require(entities.Inventories.Length == 3 && entities.Chests.All(c => c.InventoryId == "chest:starter")
            && entities.Inventories.Single(i => i.Id == "chest:starter").Slots[0]!.Quantity == 2, "one backing store");
        var bad = entities.Chests.SetItem(0, entities.Chests[0] with { SharedKind = SharedContainerKind.Fridge });
        Invalid(w2 with { Entities = entities with { Chests = bad } });
        var owner = await JoinFarm(r);
        await Apply(r, new RemoveChest(owner, "starter", 4, 1, 1, 2));
        await RejectWith(r, new RemoveChest(owner, alias, 4, 1, 1, 3), ErrorCode.ContainerNotEmpty);
        Require((await r.EventsAsync()).Any(x => x.Payload is ChestRemoved { InventoryRetained: true }), "alias removal retained contents");
        InitialWorld.Validate(await Snapshot(r));
    });

    public static async Task Cooking()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Host(e.LinkGlobalInventoryAsync(new("starter", "starter", SharedContainerKind.Fridge, 1)));
        await Grant(e, 2, "turnip");
        await Grant(e, 3, "bean");
        await Apply(e, new SelectActiveItem(a, 3, 2));
        await Apply(e, new OpenChest(a, "starter"));
        var lease = (await e.InspectAsync()).ChestAccess.Single();
        await Apply(e, new TransferItems(a, "player:1", 2, "chest:starter", 2, 1, 3, 0, lease.LeaseId));
        var cook = new CookMeal(a, "stew", "starter", lease.LeaseId, 3, 4, 1, 0);
        await RejectWith(e, cook, ErrorCode.RecipeNotLearned);
        await Host(e.LearnRecipeAsync(new(1, "stew", "fixture")));
        await RejectWith(e, new CraftItem(a, "stew", 1, 4), ErrorCode.InvalidRecipe);
        await RejectWith(e, cook with { LeaseId = Guid.Empty }, ErrorCode.AccessDenied);
        await RejectWith(e, cook with { TargetSlot = 0 }, ErrorCode.IncompatibleStack);
        await RejectWith(e, cook with { ExpectedFridgeVersion = 0 }, ErrorCode.StaleInventory);
        await Apply(e, cook);
        await RejectWith(e, cook, ErrorCode.StaleInventory);
        var w = await Snapshot(e);
        var fridge = w.Entities!.Inventories.Single(i => i.Id == "chest:starter");
        Require(fridge.Version == 2 && fridge.Slots[2] == null && Backpack(w).Slots[3] == new ItemStack("stew", 1)
            && Backpack(w).ActiveSlot == null && Backpack(w).Version == 5, "mixed ingredients, one version per inventory");
        var events = (await e.EventsAsync()).Select(x => x.Payload);
        Require(events.OfType<MealCooked>().Single().FlowIds.Length == 3
            && events.OfType<FridgeContentsChanged>().Select(f => f.Reason).SequenceEqual(["transfer", "cooking"]), "one meal");
        Invalid(w with { ItemFlows = w.ItemFlows!.RemoveAt(w.ItemFlows.Count - 2) });
        InitialWorld.Validate(w);
        await Apply(e, new ConsumeFood(a, 3, 5, 0, 0));
        Require((await Actor(e, a)).Buffs.ContainsKey("focus"), "meal to buff");
    }

    public static async Task InvalidLinks()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Apply(e, new PlaceChest(a, 4, new(2, 3), 0));
        var c = (await Snapshot(e)).Entities!.Chests.Single(x => x.Id != "starter");
        await Host(e.LinkGlobalInventoryAsync(new(c.Id, c.Id, SharedContainerKind.Fridge, 2)));
        await Host(e.LinkGlobalInventoryAsync(new("starter", c.Id, SharedContainerKind.Fridge, 3)), ErrorCode.ContainerNotEmpty);
        await Travel(e, a, "Farm");
        await Apply(e, new PlaceChest(a, 4, new(1, 1), 1));
        var farm = (await Snapshot(e)).Entities!.Chests.Single(x => x.LocationId == "Farm");
        await Host(e.LinkGlobalInventoryAsync(new(farm.Id, c.Id, SharedContainerKind.Fridge, 5)), ErrorCode.InvalidLocation);
        InitialWorld.Validate(await Snapshot(e));
    }
}
