using System.Text.Json;
using ValleyServer.Standalone;

static class DropTests
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static async Task<Guid> Connect(ServerEngine engine, long player = 1, bool drain = true)
    {
        var id = Guid.NewGuid();
        await engine.ExecuteAsync(new OpenSession(id));
        Check((await engine.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        if (drain) await engine.DrainOutboundAsync(id);
        return id;
    }
    private static InventoryState Bag(ServerView v, long player = 1) => v.World.Entities!.Inventories.Single(i => i.Id == InventoryModel.BackpackId(player));
    private static string Snapshot(ServerView v) => JsonSerializer.Serialize(v.World);
    private static int Units(ServerView v, string definition = "wood") => v.World.Entities!.Inventories.SelectMany(i => i.Slots)
        .Where(s => s?.DefinitionId == definition).Sum(s => s!.Quantity)
        + v.World.Entities.Drops.Where(d => d.Item.DefinitionId == definition).Sum(d => d.Item.Quantity);
    private static async Task<WorldDropState> Drop(ServerEngine engine, Guid id, int slot = 0, int quantity = 5)
    {
        var v = await engine.InspectAsync();
        var player = v.OnlinePlayers.Single(p => p.SessionId == id).PlayerId;
        Check((await engine.ExecuteAsync(new DropItems(id, slot, quantity, Bag(v, player).Version))).Kind == ResultKind.Applied, "drop");
        return (await engine.InspectAsync()).World.Entities!.Drops.Single(d => !v.World.Entities!.Drops.Any(old => old.Id == d.Id));
    }
    private static async Task<PickUpDrop> Pickup(ServerEngine engine, Guid id, string dropId, int slot, int quantity)
    {
        var v = await engine.InspectAsync();
        var player = v.OnlinePlayers.Single(p => p.SessionId == id).PlayerId;
        return new(id, dropId, slot, quantity, v.World.Entities!.Drops.Single(d => d.Id == dropId).Version, Bag(v, player).Version);
    }
    private static async Task Reject(ServerEngine engine, ServerCommand command, ErrorCode error)
    {
        var before = Snapshot(await engine.InspectAsync());
        int events = (await engine.EventsAsync()).Length;
        Check((await engine.ExecuteAsync(command)).Error == error, "expected " + error);
        Check(Snapshot(await engine.InspectAsync()) == before, "failure changed world");
        Check((await engine.EventsAsync()).Length == events, "failure emitted event");
    }

    public static async Task StackPickup()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var owner = await Connect(e);
        var other = await Connect(e, 2);
        var drop = await Drop(e, owner, 0, 3);
        var before = await e.InspectAsync();
        Check(!await e.PickUpStackAsync(other, drop.Id, drop.Version, 0), "no visible slot");
        Check(!await e.PickUpStackAsync(other, drop.Id, drop.Version + 1, 1), "stale version");
        Check(Snapshot(before) == Snapshot(await e.InspectAsync()), "failed pickup changed world");
        var results = await Task.WhenAll(e.PickUpStackAsync(other, drop.Id, drop.Version, 1),
            e.PickUpStackAsync(other, drop.Id, drop.Version, 1));
        var after = await e.InspectAsync();
        Check(results.Count(accepted => accepted) == 1 && after.World.Entities!.Drops.IsEmpty, "one pickup");
        Check(Bag(after).Slots[0]!.Quantity == 7 && Bag(after, 2).Slots[0]!.Quantity == 13
            && Units(after) == Units(before), "merge and conserve");
        InitialWorld.Validate(after.World);
    }

    public static async Task Lifecycle()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(e); var before = await e.InspectAsync();
        var d = await Drop(e, a);
        var after = await e.InspectAsync();
        Check(d.Position == new Position(2, 2) && d.LocationId == "Cabin" && d.DroppedByPlayerId == 1 && d.Version == 0, "authoritative spawn metadata");
        Check(Bag(before).Slots[0]!.Quantity == 10 && Bag(after).Slots[0]!.Quantity == 5, "immutable snapshots and deduction");
        Check(Units(before) == Units(after) && after.World.Revision == before.World.Revision + 1, "conserved transaction");
        var events = (await e.EventsAsync()).Where(x => x.Payload is ItemsDiscarded or WorldDropSpawned).ToArray();
        Check(events.Length == 2 && events[0].Payload is ItemsDiscarded discarded && discarded.DropId == d.Id
            && discarded.Change.Before!.Quantity == 10 && discarded.Change.After!.Quantity == 5, "discard event");
        Check(events[0].WorldRevision == events[1].WorldRevision && events[0].CausationId == events[1].CausationId
            && events[0].CorrelationId == events[1].CorrelationId && events[0].Sequence < events[1].Sequence, "ordered transaction facts");
        Check((await e.DrainOutboundAsync(a)).Length == 2, "both events replicated");
        var partial = await Pickup(e, a, d.Id, 2, 2);
        Check((await e.ExecuteAsync(partial)).Kind == ResultKind.Applied, "partial pickup");
        var middle = await e.InspectAsync();
        Check(middle.World.Entities!.Drops.Single() is { Version: 1, Item.Quantity: 3 } && Bag(middle).Slots[2]!.Quantity == 2, "partial state");
        await Reject(e, partial, ErrorCode.StaleEntity);
        Check((await e.ExecuteAsync(await Pickup(e, a, d.Id, 0, 3))).Kind == ResultKind.Applied, "merge pickup");
        var final = await e.InspectAsync();
        Check(final.World.Entities!.Drops.IsEmpty && Bag(final).Slots[0]!.Quantity == 8 && Units(final) == Units(before), "full pickup deletes entity");
        Check((await e.EventsAsync()).Last().Payload is WorldDropPickedUp { After: null, Quantity: 3, Before.Version: 1 }, "deletion event");
        await Reject(e, partial, ErrorCode.InvalidDrop);
        InitialWorld.Validate(final.World);
    }

    public static async Task Rejections()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(e);
        var discard = new DropItems(a, 0, 5, 0);
        foreach (var (c, error) in new (DropItems, ErrorCode)[] {
            (discard with { Quantity = 0 }, ErrorCode.InvalidPayload), (discard with { Quantity = -1 }, ErrorCode.InvalidPayload),
            (discard with { Quantity = int.MaxValue }, ErrorCode.InsufficientItems),
            (discard with { SourceSlot = 2 }, ErrorCode.InsufficientItems),
            (discard with { SourceSlot = -1 }, ErrorCode.InvalidSlot), (discard with { SourceSlot = 12 }, ErrorCode.InvalidSlot),
            (discard with { ExpectedBackpackVersion = -1 }, ErrorCode.StaleInventory),
            (discard with { SessionId = Guid.NewGuid() }, ErrorCode.InvalidSession) }) await Reject(e, c, error);
        var d = await Drop(e, a, quantity: 10);
        Check(Bag(await e.InspectAsync()).Slots[0] is null, "whole stack clears slot");
        await Reject(e, discard, ErrorCode.StaleInventory);
        var pickup = await Pickup(e, a, d.Id, 0, 10);
        foreach (var (c, error) in new (PickUpDrop, ErrorCode)[] {
            (pickup with { Quantity = 0 }, ErrorCode.InvalidPayload), (pickup with { Quantity = -2 }, ErrorCode.InvalidPayload),
            (pickup with { Quantity = int.MaxValue }, ErrorCode.InsufficientItems),
            (pickup with { TargetSlot = 1 }, ErrorCode.IncompatibleStack),
            (pickup with { TargetSlot = -1 }, ErrorCode.InvalidSlot), (pickup with { TargetSlot = 12 }, ErrorCode.InvalidSlot),
            (pickup with { ExpectedDropVersion = -1 }, ErrorCode.StaleEntity),
            (pickup with { ExpectedBackpackVersion = -1 }, ErrorCode.StaleInventory),
            (pickup with { DropId = "missing" }, ErrorCode.InvalidDrop), (pickup with { DropId = "" }, ErrorCode.InvalidDrop),
            (pickup with { SessionId = Guid.NewGuid() }, ErrorCode.InvalidSession) }) await Reject(e, c, error);
    }

    public static async Task Races()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(e); var b = await Connect(e, 2);
        int total = Units(await e.InspectAsync());
        var discard = new DropItems(a, 0, 5, 0);
        var results = await Task.WhenAll(e.ExecuteAsync(discard), e.ExecuteAsync(discard));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1, "one discard");
        var d = (await e.InspectAsync()).World.Entities!.Drops.Single();
        var pa = await Pickup(e, a, d.Id, 0, 5); var pb = await Pickup(e, b, d.Id, 0, 5);
        results = await Task.WhenAll(e.ExecuteAsync(pa), e.ExecuteAsync(pb));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.InvalidDrop), "one full pickup wins");
        d = await Drop(e, a, quantity: 2);
        pa = await Pickup(e, a, d.Id, 0, 1); pb = await Pickup(e, b, d.Id, 0, 1);
        results = await Task.WhenAll(e.ExecuteAsync(pa), e.ExecuteAsync(pb));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.StaleEntity), "one partial pickup wins old version");
        Check((await e.ExecuteAsync(await Pickup(e, b, d.Id, 0, 1))).Kind == ResultKind.Applied, "retry only with fresh state");
        Check(Units(await e.InspectAsync()) == total, "race conservation");
    }

    public static async Task Access()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(e); var d = await Drop(e, a);
        var pickup = await Pickup(e, a, d.Id, 0, 5);
        await e.ExecuteAsync(new ApplyPlayerMovement(a, new(10, 10), 2, 0, 0));
        await Reject(e, pickup, ErrorCode.OutOfReach);
        await e.ExecuteAsync(new ChangePlayerLocation(a, "Farm", new(2, 2), 2, 0));
        await Reject(e, pickup, ErrorCode.OutOfReach);
        await e.ExecuteAsync(new LeavePlayer(a));
        await Reject(e, pickup, ErrorCode.InvalidSession);
        var b = await Connect(e, 2);
        Check((await e.ExecuteAsync(await Pickup(e, b, d.Id, 0, 5))).Kind == ResultKind.Applied, "provenance is not ownership, disconnect retains drop");
        var world = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        world = world with { Entities = world.Entities! with { Drops = [d with { ExpiresAtStep = 130 }] } };
        await using var pending = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: world);
        var c = await Connect(pending);
        await pending.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        await Reject(pending, new DropItems(c, 0, 1, 0), ErrorCode.InvalidPhase);
        await Reject(pending, new PickUpDrop(c, d.Id, 0, 1, 0, 0), ErrorCode.InvalidPhase);
    }

    public static async Task Limits()
    {
        var world = InitialWorld.Create();
        var entities = world.Entities!;
        var bag = entities.Inventories[0];
        world = world with { Entities = entities with { Inventories = entities.Inventories.SetItem(0,
            bag with { Slots = bag.Slots.SetItem(0, new("wood", 99)).SetItem(2, new("wood", 5, ItemQuality.Gold)) }) } };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new() { MaxWorldDrops = 1 }, world);
        var a = await Connect(e); var b = await Connect(e, 2);
        var d = await Drop(e, a, 2, 5);
        await Reject(e, new DropItems(a, 0, 1, 1), ErrorCode.CapacityExceeded);
        await Reject(e, await Pickup(e, a, d.Id, 0, 5), ErrorCode.IncompatibleStack);
        Check((await e.ExecuteAsync(await Pickup(e, a, d.Id, 2, 5))).Kind == ResultKind.Applied, "quality preserved");
        Check(Bag(await e.InspectAsync()).Slots[2] == new ItemStack("wood", 5, ItemQuality.Gold), "gold stack");
        d = await Drop(e, b, quantity: 5);
        await Reject(e, await Pickup(e, a, d.Id, 0, 1), ErrorCode.InventoryFull);
        // The request is all-or-nothing even if some space exists.
        await e.ExecuteAsync(new TransferItems(a, "player:1", 0, "player:1", 3, 1, 2, 2));
        await Reject(e, await Pickup(e, a, d.Id, 0, 2), ErrorCode.InventoryFull);
        Check((await e.ExecuteAsync(await Pickup(e, a, d.Id, 0, 1))).Kind == ResultKind.Applied, "exact available capacity");
        Check((await e.InspectAsync()).World.Entities!.Drops.Single().Item.Quantity == 4, "no excess destroyed");
    }

    public static async Task Persistence()
    {
        string path = Path.Combine(Path.GetTempPath(), "valley-drops-" + Guid.NewGuid().ToString("N"));
        try
        {
            string id;
            await using (var e = await ServerEngine.CreateAsync(new FileSnapshotStore(path)))
            {
                var a = await Connect(e); var d = await Drop(e, a);
                id = d.Id;
                await e.ExecuteAsync(await Pickup(e, a, id, 0, 2));
                await e.SaveAsync();
            }
            await using (var e = await ServerEngine.CreateAsync(new FileSnapshotStore(path)))
            {
                var a = await Connect(e, drain: false);
                var baseline = (await e.DrainOutboundAsync(a)).Select(m => m.Payload).OfType<JoinBaseline>().Single();
                Check(baseline.World.Entities!.Drops.Single() is { Version: 1, Item.Quantity: 3 }, "persistent baseline");
                await e.ExecuteAsync(await Pickup(e, a, id, 0, 3));
                await e.SaveAsync();
            }
            await using (var e = await ServerEngine.CreateAsync(new FileSnapshotStore(path)))
            {
                var a = await Connect(e);
                Check((await e.InspectAsync()).World.Entities!.Drops.IsEmpty && Bag(await e.InspectAsync()).Slots[0]!.Quantity == 10, "no resurrection");
                await Reject(e, new PickUpDrop(a, id, 0, 3, 1, Bag(await e.InspectAsync()).Version), ErrorCode.InvalidDrop);
            }
            var old = InitialWorld.Create() with { SchemaVersion = 3, Revision = 10 };
            old = old with { Entities = old.Entities! with { Drops = default } };
            var store = new FileSnapshotStore(Path.Combine(path, "legacy"));
            await store.WriteAsync(Guid.NewGuid(), old);
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var v = await e.InspectAsync();
                Check(v.World.SchemaVersion == InitialWorld.CurrentSchema && v.World.Revision == 11 && v.Save.Dirty && v.World.Entities!.Drops.IsEmpty, "v3 migration");
                Check(JsonSerializer.Serialize(v.World.Entities!.Inventories) == JsonSerializer.Serialize(old.Entities!.Inventories.OrderBy(i => i.Id, StringComparer.Ordinal)), "migration preserves inventory");
                Check(JsonSerializer.Serialize(v.World.Entities.Chests) == JsonSerializer.Serialize(old.Entities.Chests), "migration preserves chests");
                await e.SaveAsync();
            }
            var saved = (await store.LoadAsync())!;
            Check(InventoryModel.Upgrade(saved).Revision == saved.Revision, "migration once only");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static async Task SaveRace()
    {
        var store = new GateStore();
        var e = await ServerEngine.CreateAsync(store);
        var a = await Connect(e); var d = await Drop(e, a);
        var save = e.SaveAsync(); var job = await store.Next();
        await e.ExecuteAsync(await Pickup(e, a, d.Id, 0, 5));
        Check(job.Snapshot.Entities!.Drops.Single().Item.Quantity == 5, "in-flight snapshot immutable");
        job.Finish.SetResult(); await save;
        Check((await e.InspectAsync()).Save.Dirty, "new state remains dirty");
        var stop = e.ShutdownAsync(); var final = await store.Next();
        Check(final.Snapshot.Entities!.Drops.IsEmpty, "final snapshot deletion");
        final.Finish.SetResult(); await stop; await e.DisposeAsync();
    }

    public static Task Validation()
    {
        var world = InitialWorld.Create();
        var d = new WorldDropState("drop", "Cabin", new(2, 2), new("wood", 1), 1, ExpiresAtStep: 12);
        var valid = world with { Entities = world.Entities! with { Drops = [d] } };
        InitialWorld.Validate(valid);
        foreach (var bad in new[] { d with { Id = "" }, d with { Id = "starter" }, d with { LocationId = "missing" },
            d with { Position = new(double.NaN, 0) }, d with { Position = new(double.PositiveInfinity, 0) },
            d with { Position = new(-1, 0) }, d with { Position = new(16, 0) }, d with { Version = -1 },
            d with { ExpiresAtStep = 0 }, d with { Claim = new(999, 1) },
            d with { Claim = new(1, 0) }, d with { Claim = new(1, 13) }, d with { DroppedByPlayerId = 999 }, d with { Item = null! }, d with { Item = new("bad", 1) },
            d with { Item = new("wood", 0) }, d with { Item = new("wood", 100) }, d with { Item = new("wood", 1, (ItemQuality)99) } })
            Invalid(world with { Entities = world.Entities! with { Drops = [bad] } });
        Invalid(world with { Entities = world.Entities! with { Drops = [d, d] } });
        Invalid(world with { Entities = world.Entities! with { Drops = default } });
        Invalid(valid with { SchemaVersion = 3 });
        return Task.CompletedTask;
    }

    public static async Task Claims()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(e); var b = await Connect(e, 2);
        var drop = await Drop(e, a);
        var claim = new SetDropClaim(a, drop.Id, 0, true);
        await e.ExecuteAsync(new ApplyPlayerMovement(b, new(9, 9), 2, 0, 0));
        await Reject(e, claim with { SessionId = b }, ErrorCode.OutOfReach);
        await e.ExecuteAsync(new ApplyPlayerMovement(b, new(3, 2), 2, 1, 0));
        var results = await Task.WhenAll(e.ExecuteAsync(claim), e.ExecuteAsync(claim with { SessionId = b }));
        Check(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.StaleEntity), "exclusive claim");
        var locked = (await e.InspectAsync()).World.Entities!.Drops.Single();
        Guid owner = locked.Claim!.PlayerId == 1 ? a : b, other = owner == a ? b : a;
        var release = new SetDropClaim(owner, drop.Id, locked.Version, false);
        await Reject(e, release with { SessionId = other }, ErrorCode.AccessDenied);
        await Reject(e, release with { SessionId = other, Claim = true }, ErrorCode.AccessDenied);
        await Reject(e, await Pickup(e, other, drop.Id, 0, 1), ErrorCode.AccessDenied);
        Check((await e.ExecuteAsync(release with { Claim = true })).Kind == ResultKind.NoChange, "repeat claim does not extend");
        await e.ExecuteAsync(await Pickup(e, owner, drop.Id, 0, 1));
        await Reject(e, release, ErrorCode.StaleEntity);
        Check((await e.ExecuteAsync(release with { ExpectedDropVersion = locked.Version + 1 })).Kind == ResultKind.Applied, "release");
        Check((await e.ExecuteAsync(await Pickup(e, other, drop.Id, 0, 4))).Kind == ResultKind.Applied, "public again");
        var changes = (await e.EventsAsync()).Select(x => x.Payload).OfType<WorldDropClaimChanged>().ToArray();
        Check(changes.Length == 2 && changes[0].After.Claim == locked.Claim && changes[1].After.Claim is null
            && changes[1].Reason == DropClaimReason.Released, "claim facts");
    }

    private static Task<CommandResult> Steps(ServerEngine e, int count) =>
        e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7 * count)));

    public static async Task Deadlines()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await Connect(e); var drop = await Drop(e, a);
        await e.ExecuteAsync(new SetDropClaim(a, drop.Id, 0, true));
        await e.ExecuteAsync(new LeavePlayer(a));
        await Steps(e, 4);
        var b = await Connect(e, 2);
        await Steps(e, 1);
        await Reject(e, await Pickup(e, b, drop.Id, 0, 1), ErrorCode.AccessDenied);
        await Steps(e, 1);
        Check((await e.ExecuteAsync(await Pickup(e, b, drop.Id, 0, 1))).Kind == ResultKind.Applied, "public on exact boundary");
        await Steps(e, 4); await Steps(e, 4); await Steps(e, 1);
        var remaining = (await e.InspectAsync()).World.Entities!.Drops.Single();
        await e.ExecuteAsync(new SetDropClaim(b, remaining.Id, remaining.Version, true));
        var before = await e.InspectAsync();
        var latePickup = await Pickup(e, b, drop.Id, 0, 4);
        await Steps(e, 1);
        await Reject(e, latePickup, ErrorCode.InvalidDrop);
        var after = await e.InspectAsync();
        Check(after.World.Entities!.Drops.IsEmpty && Units(before) - Units(after) == 4, "only uncollected items expire");
        var facts = (await e.EventsAsync()).Select(x => x.Payload);
        Check(facts.OfType<WorldDropRemoved>().Single() is { Reason: DropRemovalReason.Expired, Drop.Item.Quantity: 4 }, "exact expiry event");
        Check(facts.OfType<WorldDropClaimChanged>().Count(x => x.Reason == DropClaimReason.TimedOut) == 1, "expiry supersedes simultaneous release");
    }

    public static async Task Cleanup()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), new() { MaxWorldDrops = 1 });
        var a = await Connect(e); var d = await Drop(e, a);
        await e.ExecuteAsync(new SetDropClaim(a, d.Id, 0, true));
        var before = await e.InspectAsync();
        Check((await e.CleanupDropAsync(new(d.Id, 0))).Error == ErrorCode.StaleEntity, "stale host cleanup");
        Check(Snapshot(before) == Snapshot(await e.InspectAsync()), "stale cleanup leaves state intact");
        var pick = await Pickup(e, a, d.Id, 0, 5);
        var cleanup = e.CleanupDropAsync(new(d.Id, 1));
        var pickup = e.ExecuteAsync(pick);
        Check((await cleanup).Kind == ResultKind.Applied && (await pickup).Error == ErrorCode.InvalidDrop, "cleanup before pickup");
        Check((await e.CleanupDropAsync(new(d.Id, 1))).Error == ErrorCode.InvalidDrop, "no second removal");
        var d2 = await Drop(e, a, quantity: 1);
        pick = await Pickup(e, a, d2.Id, 0, 1);
        pickup = e.ExecuteAsync(pick); cleanup = e.CleanupDropAsync(new(d2.Id, 0));
        Check((await pickup).Kind == ResultKind.Applied && (await cleanup).Error == ErrorCode.InvalidDrop, "pickup before cleanup");
        Check((await e.EventsAsync()).Select(x => x.Payload).OfType<WorldDropRemoved>().Single() is
            { Reason: DropRemovalReason.Cleanup, Drop.Item.Quantity: 5 }, "only host cleanup emitted removal");
    }

    public static async Task ClaimPersistence()
    {
        string path = Path.Combine(Path.GetTempPath(), "valley-claims-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            var old = InitialWorld.Create();
            var legacy = new WorldDropState("old", "Cabin", new(2, 2), new("stone", 3, ItemQuality.Gold), 2, 7);
            await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 4, Entities = old.Entities! with { Drops = [legacy] } });
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var d = (await e.InspectAsync()).World.Entities!.Drops.Single();
                Check(d == (legacy with { ExpiresAtStep = 12 }), "migration preserves drop and gives a fresh lifetime");
                var a = await Connect(e);
                await e.ExecuteAsync(new SetDropClaim(a, d.Id, d.Version, true));
                await Steps(e, 1);
            }
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await Connect(e, drain: false); var b = await Connect(e, 2);
                var baseline = (await e.DrainOutboundAsync(a)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
                Check(baseline.World.Entities!.Drops.Single() is { Version: 8, ExpiresAtStep: 12, Claim.PlayerId: 1, Claim.UntilStep: 2 }, "persisted absolute deadlines");
                await Reject(e, await Pickup(e, b, legacy.Id, 2, 1), ErrorCode.AccessDenied);
                await Steps(e, 1);
                Check((await e.ExecuteAsync(await Pickup(e, b, legacy.Id, 2, 1))).Kind == ResultKind.Applied, "persisted claim times out on schedule");
                await Steps(e, 4); await Steps(e, 4); await Steps(e, 2);
            }
            Check((await store.LoadAsync())!.Entities!.Drops.IsEmpty, "expired drop not resurrected");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    private static void Invalid(WorldSnapshot world)
    {
        try { InitialWorld.Validate(world); throw new Exception("invalid drop accepted"); }
        catch (InvalidDataException) { }
    }
}
