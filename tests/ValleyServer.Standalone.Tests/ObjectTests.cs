using ValleyServer.Standalone;

static class ObjectTests
{
    private static void Check(bool condition, string reason) { if (!condition) throw new Exception(reason); }
    private static readonly Position Tile = new(2, 3);
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var session = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(session));
        Check((await e.ExecuteAsync(new JoinPlayer(session, player))).Kind == ResultKind.Applied, "join");
        return session;
    }
    private static async Task Supply(ServerEngine e, int count = 1)
    {
        var grant = new GrantItems(Guid.NewGuid(), "player:1", 2, new("sign", count, ItemQuality.Gold), 0, "test");
        Check((await e.GrantItemsAsync(grant)).Kind == ResultKind.Applied, "supply");
    }
    private static InventoryState Bag(WorldSnapshot w) => w.Entities!.Inventories.Single(i => i.Id == "player:1");

    public static async Task Lifecycle()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await Supply(e, 2);
        var before = (await e.InspectAsync()).World;
        await e.DrainOutboundAsync(a);
        var place = new PlaceObject(a, 2, Tile, 1);
        Check((await e.ExecuteAsync(place)).Kind == ResultKind.Applied, "place");
        var w = (await e.InspectAsync()).World;
        var obj = w.Entities!.Objects.Single();
        Check(obj.ReturnItem == new ItemStack("sign", 1, ItemQuality.Gold) && obj.Position == Tile && obj.LocationId == "Cabin", "entity");
        Check(Bag(before).Slots[2]!.Quantity == 2 && Bag(w).Slots[2] == obj.ReturnItem && w.Revision == before.Revision + 1, "one deduction");
        Check((await e.ExecuteAsync(place)).Error == ErrorCode.StaleInventory, "replay");
        var remove = new RemoveObject(a, obj.Id, 2, 0, 2);
        Check((await e.ExecuteAsync(remove)).Kind == ResultKind.Applied, "merge return");
        var after = (await e.InspectAsync()).World;
        Check(Bag(after).Slots[2] == Bag(before).Slots[2] && after.Entities!.Objects.IsEmpty && after.Revision == w.Revision + 1, "conservation");
        var events = (await e.DrainOutboundAsync(a)).Select(m => ((EventUpdate)m.Payload).Event.Payload).ToArray();
        Check(events is [ObjectPlaced { ConsumedItem.After.Quantity: 1, BackpackVersion.After: 2 },
            ObjectRemoved { ReturnedItem.After.Quantity: 2, BackpackVersion.After: 3, RemovalVersion: 1 }], "two facts");
        await e.ExecuteAsync(place with { ExpectedBackpackVersion = 3 });
        Check((await e.InspectAsync()).World.Entities!.Objects.Single().Id != obj.Id, "new identity");
        Check((await e.ExecuteAsync(remove)).Error == ErrorCode.InvalidObject, "old identity rejected");
    }

    public static async Task Rejections()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await Supply(e);
        var place = new PlaceObject(a, 2, Tile, 1);
        foreach (var (request, error) in new (PlaceObject, ErrorCode)[] {
            (place with { SessionId = Guid.Empty }, ErrorCode.InvalidSession),
            (place with { SourceSlot = -1 }, ErrorCode.InvalidSlot),
            (place with { SourceSlot = 4 }, ErrorCode.NotPlaceable),
            (place with { SourceSlot = 0 }, ErrorCode.NotPlaceable),
            (place with { Position = new(3, 3) }, ErrorCode.PositionBlocked),
            (place with { Position = new(2, 2) }, ErrorCode.PositionBlocked),
            (place with { Position = new(1.5, 2) }, ErrorCode.InvalidPayload),
            (place with { Position = new(double.NaN, 2) }, ErrorCode.InvalidPayload),
            (place with { Position = new(8, 8) }, ErrorCode.OutOfReach) })
            Check((await e.ExecuteAsync(request)).Error == error, "placement " + error);
        await e.ExecuteAsync(place);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("sign", 99, ItemQuality.Gold), 2, "test"));
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 3, new("sign", 1), 3, "test"));
        var before = (await e.InspectAsync()).World;
        var remove = new RemoveObject(a, before.Entities!.Objects.Single().Id, 2, 0, 4);
        foreach (var (request, error) in new (RemoveObject, ErrorCode)[] {
            (remove, ErrorCode.InventoryFull), (remove with { TargetSlot = 3 }, ErrorCode.IncompatibleStack),
            (remove with { TargetSlot = 12 }, ErrorCode.InvalidSlot),
            (remove with { ExpectedObjectVersion = 1 }, ErrorCode.StaleEntity),
            (remove with { ExpectedBackpackVersion = 3 }, ErrorCode.StaleInventory) })
            Check((await e.ExecuteAsync(request)).Error == error, "removal " + error);
        var after = (await e.InspectAsync()).World;
        Check(before.Revision == after.Revision && Bag(before) == Bag(after) && !(await e.EventsAsync()).Any(x => x.Payload is ObjectRemoved), "failed refund atomic");
        Check((await e.ExecuteAsync(new MoveChest(a, "starter", Tile, 0))).Error == ErrorCode.PositionBlocked, "tile retained");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", Tile, 2, 0));
        Check((await e.ExecuteAsync(remove)).Error == ErrorCode.OutOfReach, "cross scene");
    }

    public static async Task Races()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e); var b = await Join(e, 2);
        await Supply(e);
        var results = await Task.WhenAll(e.ExecuteAsync(new PlaceObject(a, 2, Tile, 1)), e.ExecuteAsync(new PlaceChest(b, 4, Tile, 0)));
        Check(results[0].Kind == ResultKind.Applied && results[1].Error == ErrorCode.PositionBlocked, "shared tile");
        var w = (await e.InspectAsync()).World;
        Check(Bag(w).Slots[2] is null, "last sign removed");
        var id = w.Entities!.Objects.Single().Id;
        results = await Task.WhenAll(e.ExecuteAsync(new RemoveObject(b, id, 2, 0, 0)), e.ExecuteAsync(new RemoveObject(a, id, 2, 0, 2)));
        Check(results[0].Kind == ResultKind.Applied && results[1].Error == ErrorCode.InvalidObject, "one refund");
        w = (await e.InspectAsync()).World;
        Check(w.Entities!.Inventories.Single(i => i.Id == "player:2").Slots[2] == new ItemStack("sign", 1, ItemQuality.Gold)
            && Bag(w).Slots[2] is null, "only remover credited");
        Check((await e.ExecuteAsync(new PlaceChest(a, 4, Tile, 2))).Kind == ResultKind.Applied, "tile released");
    }

    public static async Task Signs()
    {
        var store = new MemoryStore();
        await using (var engine = await ServerEngine.CreateAsync(store))
        {
            var a = await Join(engine);
            var b = await Join(engine, 2);
            await Supply(engine);
            await engine.ExecuteAsync(new PlaceObject(a, 2, Tile, 1));
            await engine.ExecuteAsync(new SelectActiveItem(a, 0, 2));
            await engine.ExecuteAsync(new SelectActiveItem(b, 1, 0));
            var view = await engine.InspectAsync();
            var sign = view.World.Entities!.Objects.Single();
            var bag = Bag(view.World);
            var epoch = view.OnlinePlayers.Single(p => p.SessionId == a).MovementEpoch;
            var request = new SetSignDisplay(a, sign.Id, sign.Version, epoch, bag.Version, 0);
            foreach (var (input, expected) in new (SetSignDisplay, ErrorCode)[]
            {
                (request with { SourceSlot = 1 }, ErrorCode.InvalidSlot),
                (request with { ExpectedBackpackVersion = bag.Version - 1 }, ErrorCode.StaleInventory),
                (request with { ObjectId = "missing" }, ErrorCode.InvalidObject),
                (request with { ExpectedMovementEpoch = epoch + 1 }, ErrorCode.StaleUpdate)
            })
                Check((await engine.ExecuteAsync(input)).Error == expected, "accepted stale or unheld sign input");
            await engine.DrainOutboundAsync(b);
            Check((await engine.ExecuteAsync(request)).Kind == ResultKind.Applied, "set display");
            var second = view.World.Entities.Inventories.Single(i => i.Id == "player:2");
            var other = request with { SessionId = b, SourceSlot = 1, ExpectedBackpackVersion = second.Version,
                ExpectedMovementEpoch = view.OnlinePlayers.Single(p => p.SessionId == b).MovementEpoch };
            Check((await engine.ExecuteAsync(other)).Error == ErrorCode.StaleEntity, "competing overwrite");
            Check((await engine.ExecuteAsync(request with { ExpectedObjectVersion = 1 })).Kind == ResultKind.NoChange, "repeat");
            var after = (await engine.InspectAsync()).World;
            Check(Bag(after) == bag && after.Revision == view.World.Revision + 1 &&
                after.ItemFlows!.Count == view.World.ItemFlows!.Count && after.Entities!.Objects.Single().Display ==
                    new SignDisplay("wood", ItemQuality.Normal, 0), "icon mutated inventory or ledger");
            var sent = (await engine.DrainOutboundAsync(b)).Select(m => m.Payload).OfType<EventUpdate>()
                .Select(u => u.Event.Payload).OfType<SignDisplayChanged>().Single();
            Check(sent.Before == sign && sent.After.Version == 1 && sent.After.Display?.DefinitionId == "wood",
                "missing sign update");
            await engine.SetPlayerPermissionAsync(new(2, PlayerPermissions.Emote, 0));
            Check((await engine.ExecuteAsync(other with { ExpectedObjectVersion = 1 })).Error == ErrorCode.AccessDenied,
                "sign permission");
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var session = await Join(restored);
        var active = await restored.InspectAsync();
        var obj = active.World.Entities!.Objects.Single();
        Check(obj.Display?.DefinitionId == "wood", "sign persistence");
        foreach (var bad in new[] { new SignDisplay("absent", ItemQuality.Normal, 0),
            new SignDisplay("wood", (ItemQuality)9, 0), new SignDisplay("stone", ItemQuality.Normal, 3) })
        {
            var corrupt = active.World.Entities with { Objects = [obj with { Display = bad }] };
            try { InitialWorld.Validate(active.World with { Entities = corrupt }); throw new Exception("bad sign accepted"); }
            catch (InvalidDataException) { }
        }
        var clear = new SetSignDisplay(session, obj.Id, obj.Version, active.OnlinePlayers.Single().MovementEpoch,
            Bag(active.World).Version, null);
        Check((await restored.ExecuteAsync(clear)).Kind == ResultKind.Applied &&
            (await restored.InspectAsync()).World.Entities!.Objects.Single().Display == null, "clear display");
    }

    public static async Task Persistence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "objects-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(dir);
            var old = InitialWorld.Create();
            var entities = old.Entities!;
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 8, Entities = entities with {
                Objects = default, ItemDefinitions = entities.ItemDefinitions.RemoveAll(d => d.PlaceableObject) } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var w = (await e.InspectAsync()).World;
                Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == 1 && w.Entities!.Objects.IsEmpty && Bag(w).Slots[2] is null, "migration");
                var a = await Join(e);
                await Supply(e);
                await e.ExecuteAsync(new PlaceObject(a, 2, Tile, 1));
            }
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await Join(e);
                var w = (await e.DrainOutboundAsync(a)).Select(m => m.Payload).OfType<JoinBaseline>().Single().World;
                var obj = w.Entities!.Objects.Single();
                Check((await e.ExecuteAsync(new PlaceChest(a, 4, Tile, 2))).Error == ErrorCode.PositionBlocked, "occupancy restored");
                w = (await e.InspectAsync()).World;
                InitialWorld.Validate(w);
                foreach (var bad in new[] { obj with { Position = new(3, 3) }, obj with { Id = "starter" },
                    obj with { ReturnItem = new("chest", 1) }, obj with { ReturnItem = new("sign", 2) }, obj with { Version = -1 } })
                {
                    try { InitialWorld.Validate(w with { Entities = w.Entities! with { Objects = [bad] } }); throw new Exception("bad object accepted"); }
                    catch (InvalidDataException) { }
                }
                await e.ExecuteAsync(new RemoveObject(a, obj.Id, 2, 0, 2));
            }
            var saved = (await store.LoadAsync())!;
            Check(saved.Entities!.Objects.IsEmpty && Bag(saved).Slots[2] == new ItemStack("sign", 1, ItemQuality.Gold), "persistent removal");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
