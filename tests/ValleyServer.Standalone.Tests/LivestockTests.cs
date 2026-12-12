using ValleyServer.Standalone;
using static FarmFixture;

static class LivestockTests
{
    private static async Task<AnimalState> Purchase(ServerEngine e, Guid a, BuildingState barn, AnimalKind kind)
    {
        await Credit(e, AnimalState.Price(kind));
        await Apply(e, new BuyAnimal(a, barn.Id, barn.Version, (await Actor(e, a)).MovementEpoch, kind, (await Snapshot(e)).Wallet.Version));
        return (await Snapshot(e)).Entities!.Animals.Single(n => n.HomeId == barn.Id);
    }

    private static async Task<long> EnterBarn(ServerEngine e, Guid a, BuildingState barn)
    {
        await Travel(e, a, "Farm", (int)barn.Entrance.X, (int)barn.Entrance.Y);
        await Travel(e, a, barn.RoomId!);
        return (await Actor(e, a)).MovementEpoch;
    }

    public static async Task Farm()
    {
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        var barn = await Construct(e, a, BuildingKind.Barn);
        var hen = await Purchase(e, a, barn, AnimalKind.Hen);
        await RejectWith(e, new DemolishBuilding(a, barn.Id, 2, (await Actor(e, a)).MovementEpoch), ErrorCode.ResourceBusy);
        await Grant(e, 2, "fiber", 3);
        for (int day = 0; day < 2; day++)
        {
            long epoch = await EnterBarn(e, a, barn);
            await Apply(e, new FeedAnimal(a, hen.Id, day * 3, epoch, 2, day + 1));
            await RejectWith(e, new FeedAnimal(a, hen.Id, day * 3 + 1, epoch, 2, day + 2), ErrorCode.InvalidPhase);
            await Apply(e, new PetAnimal(a, hen.Id, day * 3 + 1, epoch));
            await Morning(e);
        }
        var ready = (await Snapshot(e)).Entities!.Animals.Single();
        Require(ready is { Age: 2, Mood: 74, Friendship: 10, Produce.Item.DefinitionId: "egg", Version: 6 }, "one mature hen");
        long inside = await EnterBarn(e, a, barn);
        var collect = new CollectAnimalProduce(a, hen.Id, 6, inside, 3, 3);
        await RejectWith(e, collect with { TargetSlot = 0 }, ErrorCode.IncompatibleStack);
        await RejectWith(e, new SellAnimal(a, hen.Id, 6, inside, 0), ErrorCode.StaleEntity);
        await Host(e.RemoveAnimalAsync(new(hen.Id, 6, "host")), ErrorCode.ContainerNotEmpty);
        await Apply(e, collect);
        await RejectWith(e, collect, ErrorCode.StaleEntity);
        await Travel(e, a, "Farm", 11, 12);
        long field = (await Actor(e, a)).MovementEpoch;
        await Apply(e, new HatchAnimal(a, barn.Id, 2, field, 3, 4));
        await RejectWith(e, new HatchAnimal(a, barn.Id, 2, field, 3, 5), ErrorCode.CapacityExceeded);
        inside = await EnterBarn(e, a, barn);
        var sale = new SellAnimal(a, hen.Id, 7, inside, (await Snapshot(e)).Wallet.Version);
        await Apply(e, sale);
        await RejectWith(e, sale, ErrorCode.StaleEntity);
        var w = await Snapshot(e);
        Require(w.Entities!.Animals.Single().Age == 0 && w.Wallet.Balance(1) == 40 && Backpack(w).Slots[3] == null,
            "sale and hatch without duplicate egg");
        var events = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Require(events.OfType<AnimalProduceCreated>().Count() == 1 && events.OfType<AnimalHatched>().Count() == 1
            && events.OfType<AnimalSold>().Count() == 1, "one receipt per action");
        InitialWorld.Validate(w);
    }

    public static async Task Housing()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var first = await Construct(e, a, BuildingKind.Barn);
        var cow = await Purchase(e, a, first, AnimalKind.Cow);
        var second = await Construct(e, a, BuildingKind.Barn, 20);
        await Travel(e, a, "Farm", 11, 12);
        long epoch = (await Actor(e, a)).MovementEpoch;
        var p = (await e.InspectAsync()).AnimalPositions.Single();
        var outside = new MoveAnimal(cow.Id, p.Token, "Farm", new(10, 12));
        await Host(e.MoveAnimalAsync(outside), ErrorCode.InvalidPhase);
        await Apply(e, new SetAnimalDoor(a, first.Id, 2, epoch, true));
        await Host(e.MoveAnimalAsync(outside));
        await Host(e.MoveAnimalAsync(outside), ErrorCode.StaleEntity);
        await RejectWith(e, new SetAnimalDoor(a, first.Id, 3, epoch, false), ErrorCode.ResourceBusy);
        await Grant(e, 2, "fiber");
        await Apply(e, new FeedAnimal(a, cow.Id, 2, epoch, 2, 1));
        await Host(e.RegisterAnimalBirthAsync(new(cow.Id, 3, 5)));
        await Host(e.RegisterAnimalBirthAsync(new(cow.Id, 4, 5)), ErrorCode.InvalidPhase);
        await Apply(e, new ChangeAnimalHome(a, cow.Id, 4, epoch, second.Id, 2));
        await Apply(e, new SetAnimalDoor(a, first.Id, 3, epoch, false));
        var view = await e.InspectAsync();
        var calf = view.World.Entities!.Animals.Single(n => n.Id != cow.Id);
        Require(view.AnimalPositions.Single(n => n.AnimalId == cow.Id).LocationId == second.RoomId
            && calf.Age == 0 && calf.HomeId == first.Id, "home transfer and birth");
        await Host(e.RemoveAnimalAsync(new(calf.Id, 0, "relocation")));
        await Apply(e, new DemolishBuilding(a, first.Id, 4, epoch));
        var w = await Snapshot(e);
        var parent = w.Entities!.Animals.Single();
        Invalid(w with { Entities = w.Entities with { Animals = [parent with { HomeId = first.Id }] } });
        InitialWorld.Validate(w);
    }

    public static Task Recovery() => WithDisk(async store =>
    {
        var m = new MemoryStore { Snapshot = InitialWorld.Create() with { SchemaVersion = 39 } };
        Guid token;
        await using (var e = await ServerEngine.CreateAsync(m))
        {
            var a = await JoinFarm(e);
            var barn = await Construct(e, a, BuildingKind.Barn);
            var hen = await Purchase(e, a, barn, AnimalKind.Hen);
            await Morning(e);
            long epoch = await EnterBarn(e, a, barn);
            await Grant(e, 2, "fiber");
            await Apply(e, new FeedAnimal(a, hen.Id, 1, epoch, 2, 1));
            m.Fail = true;
            await e.BeginDayTransitionAsync(new(4));
            Require((await Snapshot(e)).Entities!.Animals.Single().Produce == null, "hidden on failure");
            m.Fail = false;
            await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
            token = (await e.InspectAsync()).AnimalPositions.Single().Token;
            await store.WriteAsync(Guid.NewGuid(), await Snapshot(e));
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        var guest = await JoinFarm(restored, 2);
        var baseline = (await restored.DrainOutboundAsync(guest)).Select(x => x.Payload).OfType<JoinBaseline>().Single();
        Require(baseline.AnimalPositions.Single().Token != token && baseline.World.Entities!.Animals.Single().Age == 2, "fresh runtime state");
        await Morning(restored);
        var after = await Snapshot(restored);
        Require(after.Entities!.Animals.Single().Produce?.DayId == 5
            && !(await restored.EventsAsync()).Any(x => x.Payload is AnimalProduceCreated), "uncollected output retained");
    });
}
