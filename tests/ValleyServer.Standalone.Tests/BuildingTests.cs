using ValleyServer.Standalone;
using static FarmFixture;

static class BuildingTests
{
    public static async Task Construction()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        await Travel(e, a, "Farm", 9, 10);
        var request = new StartBuildingConstruction(a, BuildingKind.House, new(10, 10), 1, 0);
        await RejectWith(e, request, ErrorCode.InsufficientFunds);
        await Credit(e, 200);
        request = request with { ExpectedWalletVersion = 1 };
        await RejectWith(e, request with { Origin = new(9, 10) }, ErrorCode.PositionBlocked);
        await RejectWith(e, request with { Origin = new(20, 10) }, ErrorCode.OutOfReach);
        await Apply(e, request);
        var w = await Snapshot(e);
        var b = w.Entities!.Buildings.Single();
        Require(b.Project!.DaysLeft == 2 && b.RoomId == null && w.Wallet.Balance(1) == 0, "in progress and paid");
        await RejectWith(e, request with { ExpectedWalletVersion = 2 }, ErrorCode.PositionBlocked);
        await RejectWith(e, new PlaceChest(a, 4, new(10, 11), 0), ErrorCode.PositionBlocked);
        await RejectWith(e, new ApplyPlayerMovement(a, new(10, 10), 2, 1, 1), ErrorCode.PositionBlocked);
        await RejectWith(e, new DemolishBuilding(a, b.Id, 0, 1), ErrorCode.ResourceBusy);
        await Host(e.SpreadGrassAsync(new("Farm", new(11, 12), w.Revision)), ErrorCode.PositionBlocked);
        await Host(e.CreateLocationAsync(new($"room-{b.Id:N}", 4, 4)), ErrorCode.LocationBusy);
        Invalid(w with { Entities = w.Entities with { Buildings = [b, b with { Id = Guid.NewGuid() }] } });
        Invalid(w with { Entities = w.Entities with { Buildings = [b with { Project = b.Project with { DaysLeft = 0 } }] } });
        await Morning(e);
        store.Fail = true;
        Require((await e.BeginDayTransitionAsync(new(2))).Error == ErrorCode.StorageFailed, "failure");
        w = await Snapshot(e);
        Require(w.Entities!.Buildings.Single().Project!.DaysLeft == 1 && w.Locations.All(l => !l.BuildingId.HasValue), "no leaked room");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        var events = (await e.EventsAsync()).Where(x => x.Payload is BuildingConstructionAdvanced or BuildingConstructionCompleted
            or LocationCreated).Select(x => x.Payload).ToArray();
        Require(events is [BuildingConstructionAdvanced, LocationCreated, BuildingConstructionCompleted], "durable completion once");
    }

    public static Task Persistence() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 36 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Travel(e, a, "Farm", 9, 10);
            await Credit(e, 180);
            await Apply(e, new StartBuildingConstruction(a, BuildingKind.Barn, new(10, 10), 1, 1));
            await Morning(e);
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var farmer = await JoinFarm(r);
        await Morning(r);
        var w = await Snapshot(r);
        var b = w.Entities!.Buildings.Single();
        var room = w.Locations.Single(l => l.BuildingId == b.Id);
        Require(room.Id == b.RoomId && b.Level == 1 && b.Version == 2, "finished after reload");
        Invalid(w with { Locations = w.Locations.Remove(room) });
        await Travel(r, farmer, "Farm", 11, 12);
        long epoch = (await Actor(r, farmer)).MovementEpoch;
        await Credit(r, 360);
        await Apply(r, new UpgradeBuilding(farmer, b.Id, 2, epoch, (await Snapshot(r)).Wallet.Version));
        await Morning(r);
        var ready = await Snapshot(r);
        Require(ready.Entities!.Buildings.Single() is { Level: 2, Version: 4, Project: null }
            && ready.Locations.Single(l => l.BuildingId == b.Id) == room
            && (await r.EventsAsync()).Count(x => x.Payload is BuildingUpgradeCompleted) == 1, "stable room through upgrade");
        InitialWorld.Validate(ready);
    });

    public static async Task Interior()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await Construct(e, a, BuildingKind.House);
        var guest = await JoinFarm(e, 2);
        var epoch = (await Actor(e, a)).MovementEpoch;
        var remove = new DemolishBuilding(a, b.Id, 2, epoch);
        await Host(e.RetireLocationAsync(new(b.RoomId!, b.Id)), ErrorCode.LocationBusy);
        await RejectWith(e, new ChangePlayerLocation(guest, b.RoomId!, new(2, 2), 2, 0), ErrorCode.OutOfReach);
        await Travel(e, guest, "Farm", 11, 12);
        var lease = (await e.AcquireResourceLockAsync(new(guest, new(ResourceKind.Building, b.Id.ToString("N"))))).Lease!;
        await RejectWith(e, remove, ErrorCode.ResourceBusy);
        await Travel(e, guest, b.RoomId!);
        Require(lease != null && (await e.InspectAsync()).ResourceLocks.IsEmpty, "release on entry");
        await RejectWith(e, remove, ErrorCode.LocationBusy);
        await Apply(e, new PlaceChest(guest, 4, new(2, 3), 0));
        var chest = (await Snapshot(e)).Entities!.Chests.Single(c => c.LocationId == b.RoomId);
        await Travel(e, guest, "Cabin");
        await RejectWith(e, remove, ErrorCode.LocationBusy);
        await Apply(e, new MoveBuilding(a, b.Id, 2, epoch, new(14, 10)));
        await Travel(e, a, "Farm", 15, 12);
        epoch = (await Actor(e, a)).MovementEpoch;
        await Apply(e, new ChangeBuildingAppearance(a, b.Id, 3, epoch, 0x012345));
        await Host(e.AssignCabinAsync(new(2, b.RoomId!, new(3, 2), 0)));
        await Host(e.AssignCabinAsync(new(1, b.RoomId!, new(1, 1), 0)), ErrorCode.LocationBusy);
        await Travel(e, guest, "Farm", 15, 12);
        await Travel(e, guest, b.RoomId!);
        await Apply(e, new RemoveChest(guest, chest.Id, 4, 0, 0, 1));
        await Apply(e, new LeavePlayer(guest));
        remove = remove with { ExpectedVersion = 4, ExpectedMovementEpoch = epoch };
        await RejectWith(e, remove, ErrorCode.LocationBusy);
        await Host(e.AssignCabinAsync(new(2, "Cabin", new(3, 2), 1)));
        await Apply(e, remove);
        await RejectWith(e, remove, ErrorCode.StaleEntity);
        await Apply(e, new PlaceChest(a, 4, new(15, 11), 0));
        var w = await Snapshot(e);
        Require(w.Entities!.Buildings.IsEmpty && w.Locations.All(l => l.Id != b.RoomId)
            && w.Entities.Inventories.All(i => i.Id != chest.InventoryId), "reusable site and no orphan room or bag");
        InitialWorld.Validate(w);
    }
}
