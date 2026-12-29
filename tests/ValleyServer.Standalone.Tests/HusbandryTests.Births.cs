using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

internal static partial class HusbandryTests
{
    // Stable fixture. The draw for barn 172 on day 62 succeeds, day 63 misses.
    private static WorldSnapshot BreedingHerd(int level = 2, int count = 1, int today = 61)
    {
        Guid world = Guid.Parse("00000000-0000-0000-0000-000000000140");
        var initial = Ready(level, new(1, 2, today - 56, 1200));
        var animals = Enumerable.Range(0, count).Select(i =>
            new AnimalState(Guid.Parse($"{i + 220:D8}-0000-0000-0000-000000000220"), AnimalKind.WhiteCow,
                Barn, 1, today, today, Fed: true) { OwnerId = 1, Stall = i }).ToImmutableArray();
        return initial with { WorldId = world, Conditions = DailyConditions.Create(world, today),
            Entities = initial.Entities! with { Animals = animals } };
    }

    public static async Task Reproduction()
    {
        var start = BreedingHerd();
        var cow = start.Entities!.Animals.Single();
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: start);
        var p = await JoinFarm(e);
        var q = await JoinFarm(e, 2);
        async Task<SetAnimalReproduction> Toggle(Guid who, AnimalState animal, bool allow) =>
            new(who, animal.Id, animal.Version, (await Actor(e, who)).MovementEpoch, allow);
        await RejectWith(e, await Toggle(p, cow, true), ErrorCode.OutOfReach);
        await Visit(e, p, cow);
        await Visit(e, q, cow);
        await RejectWith(e, await Toggle(q, cow, true), ErrorCode.AccessDenied);
        var on = await Toggle(p, cow, true);
        await Apply(e, on);
        await RejectWith(e, on, ErrorCode.StaleEntity);
        var mother = (await Snapshot(e)).Entities!.Animals.Single();
        Require(mother.AllowReproduction && mother.Fed && !mother.Petted && mother.OwnerId == 1, "owner toggle changed care");
        Require((await e.ExecuteAsync(await Toggle(p, mother, true))).Kind == ResultKind.NoChange, "same setting");
        store.Fail = true;
        await Host(e.BeginDayTransitionAsync(new(61)), ErrorCode.StorageFailed);
        Require((await Snapshot(e)).Entities!.Animals.Single() == mother &&
            !(await e.EventsAsync()).Any(ev => ev.Payload is AnimalBorn), "unsaved birth leaked");
        store.Fail = false;
        var retry = new RetryDayTransition((await e.InspectAsync()).Transition!.TransitionId);
        await Host(e.RetryDayTransitionAsync(retry));
        Require((await e.RetryDayTransitionAsync(retry)).Kind == ResultKind.Rejected, "transition replay");
        var day = await Snapshot(e);
        var calf = day.Entities!.Animals.Single(a => a.Id != mother.Id);
        var parent = day.Entities.Animals.Single(a => a.Id == mother.Id);
        Require(calf is { Stall: 1, Age: 0, AllowReproduction: false, OwnerId: 1, Produce: null } &&
            calf.HomeId == Barn && calf.Kind == mother.Kind && calf.ParentId == mother.Id &&
            parent.AllowReproduction && !parent.Fed && parent.Produce != null &&
            day.Wallet == start.Wallet && day.ItemFlows!.Count == 0, "invalid calf, milk or charge");
        Require((await e.EventsAsync()).Single(ev => ev.Payload is AnimalBorn).Payload == new AnimalBorn(mother.Id, calf) &&
            (await e.InspectAsync()).AnimalPositions.Any(pos => pos.AnimalId == calf.Id && pos.LocationId ==
            day.Entities.Buildings.Single(h => h.Id == Barn).RoomId && pos.Position == Ranch.StallPosition(BuildingKind.LivestockBarn, 1)),
            "birth event or live position");
        InitialWorld.Validate(day);
        await using var resumed = await ServerEngine.CreateAsync(store);
        Require((await Snapshot(resumed)).Entities!.Animals.Single(a => a.ParentId == mother.Id) == calf, "restart");
        var remote = new NameOffspring(p, calf.Id, calf.Version, (await Actor(e, p)).MovementEpoch, "Blue");
        await RejectWith(e, remote, ErrorCode.OutOfReach);
        await Visit(e, p, calf);
        var naming = remote with { ExpectedMovementEpoch = (await Actor(e, p)).MovementEpoch };
        await RejectWith(e, naming with { Name = new string('x', 25) }, ErrorCode.InvalidPayload);
        await RejectWith(e, await Toggle(p, calf, true), ErrorCode.InvalidPhase);
        await Apply(e, naming);
        await RejectWith(e, naming, ErrorCode.StaleEntity);
        var named = (await Snapshot(e)).Entities!.Animals.Single(a => a.Id == calf.Id);
        Require(named == (calf with { Version = calf.Version + 1, Name = "Blue" }), "unexpected calf mutation");
        await Visit(e, p, parent);
        await RejectWith(e, new NameOffspring(p, parent.Id, parent.Version,
            (await Actor(e, p)).MovementEpoch, "Mama"), ErrorCode.InvalidPhase);
        await Apply(e, await Toggle(p, parent, false));
        await Morning(e);
        Require((await Snapshot(e)).Entities!.Animals.Length == 2, "duplicate offspring");
    }

    public static async Task BirthLimits()
    {
        async Task<WorldSnapshot> Advance(WorldSnapshot w, Func<AnimalState, AnimalState> change)
        {
            var seed = w with { Entities = w.Entities! with { Animals = w.Entities.Animals.Select(change).ToImmutableArray() } };
            await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
            await JoinFarm(e);
            await Morning(e);
            var result = await Snapshot(e);
            InitialWorld.Validate(result);
            return result;
        }
        static AnimalState On(AnimalState animal) => animal with { AllowReproduction = true };
        var ready = BreedingHerd();
        var first = ready.Entities!.Animals.Single();
        var basic = BreedingHerd(1);
        var small = BreedingHerd(count: 3);
        var full = BreedingHerd(count: 8);
        Require((await Advance(ready, a => a)).Entities!.Animals.Length == 1 &&
            (await Advance(ready, a => On(a) with { Fed = false })).Entities!.Animals.Length == 1 &&
            (await Advance(BreedingHerd(today: 62), On)).Entities!.Animals.Length == 1 &&
            (await Advance(full, On)).Entities!.Animals.Length == 8, "disabled, hungry, missed day or full barn");
        var barn = (await Advance(small, On)).Entities!.Animals;
        var backwards = small with { Entities = small.Entities! with { Animals = small.Entities.Animals.Reverse().ToImmutableArray() } };
        var reversed = (await Advance(backwards, On)).Entities!.Animals;
        Require(barn.Length == 4 && barn.Single(a => a.Age == 0) is { Stall: 3 } child &&
            small.Entities.Animals.Any(a => a.Id == child.ParentId) && reversed.Single(a => a.Age == 0) == child,
            "one deterministic child, independent of collection order");
        foreach (var species in Ranch.Species.Where(s => s.House == BuildingKind.LivestockBarn))
        {
            var family = (await Advance(BreedingHerd(3), a => On(a) with { Kind = species.Kind })).Entities!.Animals;
            Require(family.Length == 2 && family.All(a => a.Kind == species.Kind), "wrong breed");
        }
        Invalid(basic with { Entities = basic.Entities! with { Animals = [On(first)] } });
        Invalid(ready with { Entities = ready.Entities with { Animals = [On(first) with { BornDayId = 61 }] } });
        Invalid(ready with { Entities = ready.Entities with { Animals = [first with { ParentId = first.Id }] } });
        Invalid(ready with { Entities = ready.Entities with { Animals = [On(first) with { Kind = AnimalKind.Duck, HomeId = Coop }] } });
    }
}
