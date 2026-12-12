using ValleyServer.Standalone;

static class ResourceLockTests
{
    private static readonly ResourceKey Board = new(ResourceKind.Rule, "board");
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1, bool drain = true)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        if (drain) await e.DrainOutboundAsync(id);
        return id;
    }

    public static async Task Race()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var b = await Join(e, 2);
        await e.DrainOutboundAsync(a);
        await e.SaveAsync();
        var before = await e.InspectAsync();
        var results = await Task.WhenAll(e.AcquireResourceLockAsync(new(a, Board)), e.AcquireResourceLockAsync(new(b, Board)));
        var held = results.Single(x => x.Result.Kind == ResultKind.Applied).Lease!;
        Check(results.Single(x => x.Result.Error == ErrorCode.ResourceBusy).Lease is null, "one owner");
        var other = held.SessionId == a ? b : a;
        var duplicate = await e.AcquireResourceLockAsync(new(held.SessionId, Board));
        Check(duplicate.Result.Kind == ResultKind.NoChange && duplicate.Lease == held, "stable token");
        var release = new ReleaseResourceLock(held.SessionId, Board, held.LeaseId);
        Check((await e.ReleaseResourceLockAsync(release with { SessionId = other })).Error == ErrorCode.AccessDenied, "foreign release");
        Check((await e.ReleaseResourceLockAsync(release with { LeaseId = Guid.Empty })).Error == ErrorCode.AccessDenied, "wrong token");
        Check((await e.ReleaseResourceLockAsync(release)).Kind == ResultKind.Applied, "release");
        Check((await e.ReleaseResourceLockAsync(release)).Kind == ResultKind.NoChange, "duplicate release");
        var updates = (await e.DrainOutboundAsync(other)).Select(x => ((EventUpdate)x.Payload).Event.Payload).ToArray();
        Check(updates is [ResourceLockGranted grant, ResourceLockReleased end] && grant.Lease == held && end.Lease == held, "only two changes");
        var next = (await e.AcquireResourceLockAsync(new(held.SessionId, Board))).Lease!;
        Check(next.LeaseId != held.LeaseId && (await e.ReleaseResourceLockAsync(release)).Error == ErrorCode.AccessDenied, "old token");
        var after = await e.InspectAsync();
        Check(after.ResourceLocks.Single() == next && after.World.Revision == before.World.Revision && !after.Save.Dirty, "runtime only");
    }

    public static async Task Containers()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e);
        var key = new ResourceKey(ResourceKind.Chest, "starter");
        var chest = (await e.AcquireResourceLockAsync(new(a, key))).Lease!;
        Check((await e.ExecuteAsync(new OpenChest(a, "starter"))).Kind == ResultKind.NoChange, "same chest lock");
        var rule = (await e.AcquireResourceLockAsync(new(a, new(ResourceKind.Rule, key.Id)))).Lease!;
        var b = await Join(e, 2, false);
        var baseline = (await e.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
        Check(baseline.ResourceLocks.Length == 2 && baseline.ResourceLocks.Contains(rule)
            && baseline.ChestAccess.Single().LeaseId == chest.LeaseId, "typed independent keys in baseline");
        Check((await e.ExecuteAsync(new OpenChest(b, key.Id))).Error == ErrorCode.ContainerBusy, "chest path respects host lock");
        await e.ExecuteAsync(new CloseChest(a, key.Id, chest.LeaseId));
        Check((await e.InspectAsync()).ResourceLocks.Single() == rule, "chest close releases only chest");
        await e.ExecuteAsync(new OpenChest(b, key.Id));
        var token = (await e.InspectAsync()).ChestAccess.Single().LeaseId;
        Check((await e.ReleaseResourceLockAsync(new(b, key, token))).Kind == ResultKind.Applied, "host closes chest");
        Check((await e.InspectAsync()).ChestAccess.IsEmpty, "lease projection cleared");
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Town", new(2, 2), 2, 0));
        Check((await e.InspectAsync()).ResourceLocks.IsEmpty, "warp cleanup");
        Check((await e.AcquireResourceLockAsync(new(a, key))).Result.Error == ErrorCode.OutOfReach, "no cross-scene chest lock");
    }

    public static async Task Objects()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Join(e); var b = await Join(e, 2);
        await e.GrantItemsAsync(new(Guid.NewGuid(), "player:1", 2, new("sign", 1), 0, "fixture"));
        await e.ExecuteAsync(new PlaceObject(a, 2, new(2, 3), 1));
        var obj = (await e.InspectAsync()).World.Entities!.Objects.Single();
        var key = new ResourceKey(ResourceKind.Object, obj.Id);
        await e.AcquireResourceLockAsync(new(a, key));
        await e.AcquireResourceLockAsync(new(a, Board));
        var remove = new RemoveObject(b, obj.Id, 2, 0, 0);
        Check((await e.ExecuteAsync(remove)).Error == ErrorCode.ResourceBusy, "locked object protected");
        await e.ExecuteAsync(new ApplyPlayerMovement(a, new(8, 8), 2, 0, 0));
        Check((await e.InspectAsync()).ResourceLocks.Single().Resource == Board, "distance releases physical lock only");
        Check((await e.AcquireResourceLockAsync(new(a, key))).Result.Error == ErrorCode.OutOfReach, "distant owner");
        Check((await e.ExecuteAsync(remove)).Kind == ResultKind.Applied, "unlocked object removable");
        Check((await e.AcquireResourceLockAsync(new(b, key))).Result.Error == ErrorCode.InvalidObject, "removed object");
    }

    public static async Task Cleanup()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await Join(e);
        foreach (var bad in new ResourceKey[] { default, new(ResourceKind.Rule, " "), new((ResourceKind)99, "x") })
            Check((await e.AcquireResourceLockAsync(new(a, bad))).Result.Error == ErrorCode.InvalidPayload, "invalid resource");
        var held = (await e.AcquireResourceLockAsync(new(a, Board))).Lease!;
        await e.SaveAsync();
        await using (var fresh = await ServerEngine.CreateAsync(new MemoryStore { Snapshot = store.Snapshot }))
            Check((await fresh.InspectAsync()).ResourceLocks.IsEmpty, "no lock restored");
        await e.ExecuteAsync(new LeavePlayer(a));
        var b = await Join(e);
        var next = (await e.AcquireResourceLockAsync(new(b, Board))).Lease!;
        Check((await e.ReleaseResourceLockAsync(new(a, Board, held.LeaseId))).Error == ErrorCode.InvalidSession, "expired session");
        await e.ExecuteAsync(new LeavePlayer(a));
        Check((await e.InspectAsync()).ResourceLocks.Single() == next, "stale disconnect");
        await e.ShutdownAsync();
        Check((await e.InspectAsync()).ResourceLocks.IsEmpty && (await e.EventsAsync()).Count(x => x.Payload is ResourceLockReleased) == 2, "shutdown release once");
        Check((await e.AcquireResourceLockAsync(new(b, Board))).Result.Error == ErrorCode.ServerStopping, "shutdown guard");
    }

    public static async Task Boundaries()
    {
        var world = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var a = await Join(e);
        await e.AcquireResourceLockAsync(new(a, Board));
        await e.ExecuteAsync(new OpenChest(a, "starter"));
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        Check((await e.InspectAsync()).ResourceLocks.IsEmpty && (await e.EventsAsync()).Count(x =>
            x.Payload is ResourceLockReleased { Reason: "day boundary" }) == 2, "day boundary clears all types");
        Check((await e.AcquireResourceLockAsync(new(a, Board))).Result.Error == ErrorCode.InvalidPhase, "day boundary guard");
        await using var slow = await ServerEngine.CreateAsync(new MemoryStore(), new() { OutboundCapacity = 2 });
        var s = await Join(slow);
        await slow.AcquireResourceLockAsync(new(s, Board));
        await slow.AcquireResourceLockAsync(new(s, new(ResourceKind.Rule, "other")));
        Check((await slow.AcquireResourceLockAsync(new(s, new(ResourceKind.Rule, "third")))).Result.Error == ErrorCode.CapacityExceeded, "preflight");
        await slow.ExecuteAsync(new ApplyPlayerMovement(s, new(3, 2), 2, 0, 0));
        var view = await slow.InspectAsync();
        Check(view.OnlinePlayers.IsEmpty && view.ResourceLocks.IsEmpty, "overflow frees all locks");
    }
}
