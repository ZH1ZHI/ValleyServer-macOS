using ValleyServer.Standalone;

static class FarmFixture
{
    public static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static async Task Host(Task<CommandResult> task, ErrorCode error = ErrorCode.None)
    {
        var result = await task;
        Require(result.Error == error && result.Kind == (error == ErrorCode.None ? ResultKind.Applied : ResultKind.Rejected),
            $"host request expected {error}, got {result}");
    }

    public static async Task Credit(ServerEngine e, long amount, long id = 1, CurrencyKind currency = CurrencyKind.Gold)
    {
        await Host(e.AdjustCurrencyAsync(new(id, currency, amount, (await Snapshot(e)).Wallet.Version, "fixture")));
    }

    public static void Invalid(WorldSnapshot w)
    {
        try { InitialWorld.Validate(w); }
        catch (InvalidDataException) { return; }
        throw new Exception("Malformed snapshot accepted.");
    }

    public static async Task<Guid> JoinFarm(ServerEngine e, long id = 1)
    {
        var session = Guid.NewGuid();
        await Apply(e, new OpenSession(session));
        await Apply(e, new JoinPlayer(session, id));
        return session;
    }

    public static async Task Apply(ServerEngine e, ServerCommand c)
    {
        var result = await e.ExecuteAsync(c);
        Require(result.Kind == ResultKind.Applied, $"{c.GetType().Name} returned {result}");
    }

    public static async Task RejectWith(ServerEngine e, ServerCommand c, ErrorCode error)
    {
        var revision = (await Snapshot(e)).Revision;
        var result = await e.ExecuteAsync(c);
        Require(result.Error == error && result.Kind == ResultKind.Rejected && revision == (await Snapshot(e)).Revision,
            $"{c.GetType().Name} expected {error}, got {result}");
    }

    public static async Task<WorldSnapshot> Snapshot(ServerEngine e) => (await e.InspectAsync()).World;
    public static InventoryState Backpack(WorldSnapshot w, long id = 1) =>
        w.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(id));
    public static async Task<OnlinePlayer> Actor(ServerEngine e, Guid session) =>
        (await e.InspectAsync()).OnlinePlayers.Single(p => p.SessionId == session);

    public static async Task Travel(ServerEngine e, Guid session, string location, int x = 2, int y = 2)
    {
        var actor = await Actor(e, session);
        if (actor.LocationId == location && actor.Position == new Position(x, y)) return;
        await Apply(e, new ChangePlayerLocation(session, location, new(x, y), 2, actor.MovementEpoch));
    }

    public static async Task Grant(ServerEngine e, int slot, string item, int amount = 1,
        ItemQuality quality = ItemQuality.Normal, long id = 1)
    {
        var bag = Backpack(await Snapshot(e), id);
        var result = await e.GrantItemsAsync(new(Guid.NewGuid(), bag.Id, slot, new(item, amount, quality), bag.Version, "fixture"));
        Require(result.Kind == ResultKind.Applied, $"Grant {item} returned {result}");
    }

    public static async Task<DungeonLevel> EnterMine(ServerEngine e, Guid a, int floor = 1)
    {
        await Travel(e, a, "Town", 4, 4);
        await Apply(e, new EnterDungeonLevel(a, floor, (await Snapshot(e)).Calendar.DayId, (await Actor(e, a)).MovementEpoch));
        return (await e.InspectAsync()).DungeonLevels.Single(l => l.Number == floor);
    }

    public static async Task Walk(ServerEngine e, Guid a, Position position)
    {
        var actor = await Actor(e, a);
        await Apply(e, new ApplyPlayerMovement(a, position, 2, actor.LastMovementSequence + 1, actor.MovementEpoch));
    }

    public static async Task<DungeonLevel> Unlock(ServerEngine e, Guid a, DungeonLevel level)
    {
        long epoch = (await Actor(e, a)).MovementEpoch;
        await Apply(e, new ActivateDungeonSwitch(a, level.Id, level.Version, epoch, 0));
        await Apply(e, new ActivateDungeonSwitch(a, level.Id, level.Version + 1, epoch, 1));
        await Walk(e, a, DungeonLevel.Exit);
        return (await e.InspectAsync()).DungeonLevels.Single(l => l.Id == level.Id);
    }

    public static async Task<BuildingState> Construct(ServerEngine e, Guid a, BuildingKind kind, int x = 10, int y = 10)
    {
        await Travel(e, a, "Farm", x - 1, y);
        await Credit(e, BuildingPlan.For(kind).Price, (await Actor(e, a)).PlayerId);
        await Apply(e, new StartBuildingConstruction(a, kind, new(x, y), (await Actor(e, a)).MovementEpoch,
            (await Snapshot(e)).Wallet.Version));
        await Morning(e);
        await Morning(e);
        await Travel(e, a, "Farm", x + 1, y + BuildingPlan.For(kind).Height);
        return (await Snapshot(e)).Entities!.Buildings.Single(b => b.Origin == new Position(x, y));
    }

    public static async Task<string> UnlockIsland(ServerEngine e, Guid a)
    {
        await Travel(e, a, "Town");
        await Credit(e, 400);
        await Apply(e, new BuyJojaMembership(a, 0, 0, 1, 1));
        await Apply(e, new PurchaseCommunityUpgrade(a, 1, 0, 1, 2));
        string island = (await Snapshot(e)).Community.IslandId!;
        await Travel(e, a, island);
        return island;
    }

    public static async Task Morning(ServerEngine e)
    {
        var result = await e.BeginDayTransitionAsync(new((await Snapshot(e)).Calendar.DayId));
        Require(result.Kind == ResultKind.Applied, $"Day transition returned {result}");
    }

    public static async Task WithDisk(Func<FileSnapshotStore, Task> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "valley-fixture-" + Guid.NewGuid().ToString("N"));
        try { await test(new FileSnapshotStore(dir)); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
