using ValleyServer.Standalone;

static class LocationTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var session = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(session));
        Check((await e.ExecuteAsync(new JoinPlayer(session, player))).Kind == ResultKind.Applied, "join");
        return session;
    }
    private static async Task<LocationView> Room(ServerEngine e) =>
        (await e.InspectAsync()).Locations.Single(x => x.Definition.Id == "Room");
    private static async Task<Guid> Create(ServerEngine e)
    {
        Check((await e.CreateLocationAsync(new("Room", 8, 8))).Kind == ResultKind.Applied, "create");
        return (await Room(e)).Definition.InstanceId!.Value;
    }
    private static async Task Warp(ServerEngine e, Guid session, string location, long epoch)
    {
        Check((await e.ExecuteAsync(new ChangePlayerLocation(session, location, new(2, 2), 2, epoch))).Kind == ResultKind.Applied, "warp");
    }

    public static async Task Host()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        await e.DrainOutboundAsync(a);
        var before = (await e.InspectAsync()).World.Revision;
        foreach (var invalid in new CreateLocation[] { new("", 1, 2), new("bad name", 2, 2), new("Room", 0, 8), new("Room", 8, -1) })
            Check((await e.CreateLocationAsync(invalid)).Error == ErrorCode.InvalidPayload, "invalid definition");
        Check((await e.DeactivateLocationAsync(new("Farm", null))).Error == ErrorCode.LocationBusy, "always active");
        Check((await e.RetireLocationAsync(new("Town", Guid.Empty))).Kind == ResultKind.Rejected, "static protected");
        var results = await Task.WhenAll(e.CreateLocationAsync(new("Room", 8, 8)), e.CreateLocationAsync(new("Room", 4, 4)));
        Check(results.Count(x => x.Kind == ResultKind.Applied) == 1 && results.Any(x => x.Error == ErrorCode.LocationBusy), "unique name");
        var room = await Room(e);
        var id = room.Definition.InstanceId!.Value;
        Check(!room.IsActive && room.Players.IsEmpty, "created inactive");
        await e.SaveAsync();
        Check((await e.ActivateLocationAsync(new("Room", id))).Kind == ResultKind.Applied, "activate");
        Check((await e.ActivateLocationAsync(new("Room", id))).Kind == ResultKind.NoChange, "duplicate activation");
        Check((await e.RetireLocationAsync(new("Room", id))).Error == ErrorCode.LocationBusy, "active protected");
        Check((await e.DeactivateLocationAsync(new("Room", id))).Kind == ResultKind.Applied, "deactivate");
        Check((await e.DeactivateLocationAsync(new("Room", id))).Kind == ResultKind.NoChange, "duplicate deactivation");
        Check(!(await e.InspectAsync()).Save.Dirty, "runtime changes only");
        Check((await e.RetireLocationAsync(new("Room", id))).Kind == ResultKind.Applied, "retire");
        var facts = (await e.DrainOutboundAsync(a)).Select(x => ((EventUpdate)x.Payload).Event.Payload).ToArray();
        Check(facts is [LocationCreated, LocationActivated, LocationDeactivated, LocationRemoved], "ordered lifecycle replication");
        Check((await e.InspectAsync()).World.Revision == before + 2, "only create and removal persisted");
        Check((await e.ExecuteAsync(new ChangePlayerLocation(a, "Room", new(1, 1), 2, 0))).Error == ErrorCode.InvalidLocation, "removed destination");
        var fresh = await Create(e);
        Check(fresh != id && (await e.RetireLocationAsync(new("Room", id))).Error == ErrorCode.StaleEntity, "stale removal");
        Check((await e.ActivateLocationAsync(new("Room", id))).Error == ErrorCode.StaleEntity, "stale activation");
    }

    public static async Task Players()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Create(e);
        var a = await Join(e); var b = await Join(e, 2);
        await e.DrainOutboundAsync(a); await e.DrainOutboundAsync(b);
        Check((await e.ExecuteAsync(new ChangePlayerLocation(a, "Room", new(8, 0), 2, 0))).Error == ErrorCode.InvalidPayload, "bounds");
        Check(!(await Room(e)).IsActive, "failed warp cannot activate");
        await Warp(e, a, "Room", 0);
        var arrival = await e.DrainOutboundAsync(a);
        Check(arrival[0].Payload is LocationBaseline baseline && baseline.ActiveLocations.Contains("Room")
            && arrival[1].Payload is EventUpdate { Event.Payload: PlayerLocationChanged }, "arrival baseline first");
        Check((await e.DrainOutboundAsync(b))[0].Payload is EventUpdate { Event.Payload: LocationActivated }, "observer activation");
        await Warp(e, b, "Room", 0);
        Check((await Room(e)).Players.Length == 2, "two members");
        Check((await e.DeactivateLocationAsync(new("Room", id))).Error == ErrorCode.LocationBusy, "occupied");
        await Warp(e, a, "Cabin", 1);
        Check((await Room(e)).IsActive, "one remains");
        await e.ExecuteAsync(new LeavePlayer(b));
        Check(!(await Room(e)).IsActive, "last left");
        var log = await e.EventsAsync();
        Check(log.Count(x => x.Payload is LocationActivated) == 1 && log.Count(x => x.Payload is LocationDeactivated) == 1, "one transition per edge");
        Check((await e.RetireLocationAsync(new("Room", id))).Error == ErrorCode.LocationBusy, "offline resume point");
        var rejoined = await Join(e, 2);
        var join = (await e.DrainOutboundAsync(rejoined)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
        Check(join.ActiveLocations.Contains("Room") && join.Subscriptions.Contains("Room"), "resume activates and subscribes");
        await Warp(e, rejoined, "Farm", 0);
        Check((await e.RetireLocationAsync(new("Room", id))).Kind == ResultKind.Applied, "online projection overrides earlier resume point");
        InitialWorld.Validate((await e.InspectAsync()).World);
    }

    public static async Task References()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var id = await Create(e);
        var a = await Join(e);
        await Warp(e, a, "Room", 0);
        await e.ExecuteAsync(new PlaceChest(a, 4, new(1, 2), 0));
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("sign", 1), 1, "fixture"));
        await e.ExecuteAsync(new PlaceObject(a, 2, new(2, 3), 2));
        await e.ExecuteAsync(new DropItems(a, 0, 1, 3));
        await Warp(e, a, "Cabin", 1);
        var w = (await e.InspectAsync()).World;
        var entities = w.Entities!;
        var chest = entities.Chests.Single(c => c.LocationId == "Room");
        var obj = entities.Objects.Single();
        var drop = entities.Drops.Single();
        var original = InitialWorld.Create();
        var empty = original.Entities!;
        foreach (var state in new[] {
            empty with { Chests = empty.Chests.Add(chest), Inventories = empty.Inventories.Add(entities.Inventories.Single(i => i.Id == chest.InventoryId)) },
            empty with { Objects = [obj] }, empty with { Drops = [drop] } })
        {
            await using var test = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: w with { Entities = state, ItemFlows = [] });
            Check((await test.RetireLocationAsync(new("Room", id))).Error == ErrorCode.LocationBusy, "entity protects location");
            Check((await test.InspectAsync()).World.Revision == w.Revision && (await test.EventsAsync()) is [{ Payload: WorldCreated }], "rejection atomic");
        }
        await using var home = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: w with {
            Entities = empty, ItemFlows = [], Players = w.Players.SetItem(0, w.Players[0] with { HomeLocationId = "Room" }) });
        Check((await home.RetireLocationAsync(new("Room", id))).Error == ErrorCode.LocationBusy, "home reference");
    }

    public static async Task Persistence()
    {
        string path = Path.Combine(Path.GetTempPath(), "locations-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            var old = InitialWorld.Create();
            var sign = new WorldObjectState("old-sign", "Cabin", new(1, 2), new("sign", 1));
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 9, Entities = old.Entities! with { Objects = [sign] } });
            Guid id;
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var w = (await e.InspectAsync()).World;
                Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == 1 && w.Entities!.Objects.Single() == sign, "v9 object retained");
                id = await Create(e);
                await e.ActivateLocationAsync(new("Room", id));
                var a = await Join(e);
                await Warp(e, a, "Room", 0);
                await Warp(e, a, "Farm", 1);
                Check((await Room(e)) is { IsActive: true, ManuallyActivated: true }, "manual activation spans visits");
            }
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var room = await Room(e);
                Check(room.Definition.InstanceId == id && !room.IsActive && room.Players.IsEmpty, "definition persists, runtime resets");
                Check((await e.RetireLocationAsync(new("Room", id))).Kind == ResultKind.Applied, "remove after restart");
            }
            Check(!(await store.LoadAsync())!.Locations.Any(l => l.Id == "Room"), "removal persisted");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
