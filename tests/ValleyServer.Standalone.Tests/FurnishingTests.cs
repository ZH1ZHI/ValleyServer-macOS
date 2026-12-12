using ValleyServer.Standalone;
using static FarmFixture;

static class FurnishingTests
{
    public static Task Room() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 37 });
        string objectId;
        string room;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var house = await Construct(e, a, BuildingKind.House);
            room = house.RoomId!;
            await Grant(e, 2, "chair");
            await RejectWith(e, new PlaceObject(a, 2, new(10, 12), 1), ErrorCode.InvalidLocation);
            await Travel(e, a, room);
            var epoch = (await Actor(e, a)).MovementEpoch;
            var paint = new ChangeDecoration(a, 5, 2, 0, epoch);
            await RejectWith(e, paint, ErrorCode.AccessDenied);
            await Host(e.AssignCabinAsync(new(1, room, new(3, 3), 0)));
            await Apply(e, paint);
            await RejectWith(e, paint, ErrorCode.StaleEntity);
            await Credit(e, 80);
            await Apply(e, new RenovateHouse(a, 1, epoch, (await Snapshot(e)).Wallet.Version));
            await RejectWith(e, new PlaceObject(a, 2, new(3, 3), 1), ErrorCode.PositionBlocked);
            await Apply(e, new PlaceObject(a, 2, new(2, 3), 1));
            objectId = (await Snapshot(e)).Entities!.Objects.Single().Id;
            var move = new MoveFurniture(a, objectId, 0, epoch, new(1, 2), 3);
            await RejectWith(e, move with { Rotation = 4 }, ErrorCode.InvalidPayload);
            await RejectWith(e, move with { Position = new(3, 3) }, ErrorCode.PositionBlocked);
            await Apply(e, move);
            await RejectWith(e, move, ErrorCode.StaleEntity);
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var restored = await Snapshot(r);
        var interior = restored.Locations.Single(l => l.Id == room);
        Require(interior is { Width: 12, Style: { Renovated: true, Wallpaper: 5, Floor: 2, Version: 2 } }
            && restored.Entities!.Objects.Single().Fixture!.Rotation == 3, "decor and rotation retained");
        Invalid(restored with { Locations = restored.Locations.Replace(interior, interior with { Width = 11 }) });
        var owner = await JoinFarm(r);
        await Apply(r, new RemoveObject(owner, objectId, 2, 1, 2));
        Require(Backpack(await Snapshot(r)).Slots[2]!.DefinitionId == "chair"
            && (await r.EventsAsync()).Count(x => x.Payload is FurnitureRemoved) == 1, "one returned chair");
    });

    public static async Task Crossings()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var player = await JoinFarm(e);
        await Grant(e, 2, "gate");
        await Grant(e, 3, "fence");
        await Travel(e, player, "Farm", 10, 10);
        await Apply(e, new PlaceObject(player, 2, new(10, 11), 2));
        await Apply(e, new PlaceObject(player, 3, new(11, 11), 3));
        var gate = (await Snapshot(e)).Entities!.Objects.Single(o => o.Fixture?.Kind == FixtureKind.Gate);
        var step = new ApplyPlayerMovement(player, new(10, 13), 2, 1, 1);
        await RejectWith(e, step, ErrorCode.PositionBlocked);
        await RejectWith(e, step with { Position = new(12, 12) }, ErrorCode.PositionBlocked);
        await Apply(e, new ToggleGate(player, gate.Id, 0, 1, true));
        await Apply(e, step);
        await Apply(e, step with { Position = new(10, 10), Sequence = 2 });
        await Apply(e, new ToggleGate(player, gate.Id, 1, 1, false));
        // Walking along the west side of the gate must remain possible.
        await RejectWith(e, step with { Position = new(10.25, 12.25), Sequence = 3 }, ErrorCode.PositionBlocked);
        await Apply(e, step with { Position = new(9, 11), Sequence = 3 });
        await Apply(e, step with { Position = new(9, 13), Sequence = 4 });
        await RejectWith(e, step with { Position = new(12, 10), Sequence = 5 }, ErrorCode.PositionBlocked);
        Require((await Actor(e, player)).Position == new Position(9, 13), "rejected step published");
    }

    public static async Task Gate()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Grant(e, 2, "gate");
        await Grant(e, 3, "fence");
        await Travel(e, a, "Farm", 10, 10);
        await Apply(e, new PlaceObject(a, 2, new(10, 11), 2));
        await Apply(e, new PlaceObject(a, 3, new(11, 11), 3));
        var gate = (await Snapshot(e)).Entities!.Objects.Single(o => o.Fixture?.Kind == FixtureKind.Gate);
        await RejectWith(e, new ChangePlayerLocation(b, "Farm", gate.Position, 2, 0), ErrorCode.PositionBlocked);
        await Apply(e, new ToggleGate(a, gate.Id, 0, 1, true));
        await Travel(e, b, "Farm", 10, 11);
        await RejectWith(e, new ToggleGate(a, gate.Id, 1, 1, false), ErrorCode.PositionBlocked);
        await Travel(e, b, "Cabin");
        store.Fail = true;
        await e.BeginDayTransitionAsync(new(1));
        Require((await Snapshot(e)).Entities!.Objects.All(o => o.Fixture!.Durability == 7), "weathering hidden");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        await Travel(e, a, "Farm", 10, 10);
        long epoch = (await Actor(e, a)).MovementEpoch;
        await Apply(e, new RepairFence(a, gate.Id, 2, epoch, 0, 4));
        await RejectWith(e, new RepairFence(a, gate.Id, 2, epoch, 0, 4), ErrorCode.StaleEntity);
        for (int i = 0; i < 7; i++) await Morning(e);
        var w = await Snapshot(e);
        Require(Backpack(w).Slots[0]!.Quantity == 9 && w.Entities!.Objects.All(o => o.Fixture is { Durability: 0, Open: false })
            && (await e.EventsAsync()).Count(x => x.Payload is GateStateChanged) == 2, "wear and repair");
        await Travel(e, a, "Farm", 10, 11);
        await RejectWith(e, new RepairFence(a, gate.Id, 10, (await Actor(e, a)).MovementEpoch, 0, 5), ErrorCode.PositionBlocked);
        InitialWorld.Validate(await Snapshot(e));
    }
}
