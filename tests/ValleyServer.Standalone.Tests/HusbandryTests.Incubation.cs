using ValleyServer.Standalone;
using static FarmFixture;

internal static partial class HusbandryTests
{
    private static async Task EnterCoop(ServerEngine e, Guid p, int x = 2, int y = 4)
    {
        var coop = (await Snapshot(e)).Entities!.Buildings.Single(b => b.Id == Coop);
        await Travel(e, p, "Farm", 6, 9);
        await Travel(e, p, coop.RoomId!, x, y);
    }

    private static async Task<HatchAnimal> PlaceEgg(ServerEngine e, Guid p, int slot = 5)
    {
        var w = await Snapshot(e);
        var a = await Actor(e, p);
        var coop = w.Entities!.Buildings.Single(b => b.Id == Coop);
        return new(p, Coop, coop.Version, a.MovementEpoch, slot, Backpack(w, a.PlayerId).Version);
    }

    public static Task Incubation() => WithDisk(async store =>
    {
        Guid cost;
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: Ready(2)))
        {
            var p = await JoinFarm(e);
            var q = await JoinFarm(e, 2);
            await Grant(e, 5, "cc-182", 2, ItemQuality.Gold);
            await Grant(e, 5, "cc-442", 1, id: 2);
            await EnterCoop(e, p);
            await EnterCoop(e, q);
            var first = await PlaceEgg(e, p);
            var other = await PlaceEgg(e, q);
            await Apply(e, first);
            await RejectWith(e, other, ErrorCode.StaleEntity);
            await RejectWith(e, await PlaceEgg(e, q), ErrorCode.ResourceBusy);
            var w = await Snapshot(e);
            var paid = w.ItemFlows!.Single(f => f.Kind == ItemFlowKind.Consume);
            cost = paid.OperationId;
            Require(w.Entities!.Animals.IsEmpty && paid.Item == new ItemStack("cc-182", 1, ItemQuality.Gold) &&
                Backpack(w).Slots[5] == paid.Item && Backpack(w, 2).Slots[5] == new ItemStack("cc-442", 1),
                "incubator should charge one egg from the winner only");
            await e.CheckpointAsync("incubation");
        }

        await using var next = await ServerEngine.CreateAsync(store);
        var guest = await JoinFarm(next, 2);
        await EnterCoop(next, guest);
        await RejectWith(next, await PlaceEgg(next, guest), ErrorCode.ResourceBusy);
        for (int i = 0; i < 6; i++)
        {
            await next.DrainOutboundAsync(guest);
            await Morning(next);
        }
        // Noon on day 3 to 17:50 on day 9 is 8,990 game minutes.
        for (int i = 0; i < 71; i++) await Apply(next, new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        await EnterCoop(next, guest);
        var before = await Snapshot(next);
        Require(before.Calendar == new Calendar(1, 0, 9, 1750) && before.Entities!.Animals.IsEmpty, "early hatch");
        await Travel(next, guest, "Farm", 6, 9);
        await Apply(next, new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        await EnterCoop(next, guest);
        await EnterCoop(next, guest);
        var result = await Snapshot(next);
        var chick = result.Entities!.Animals.Single();
        Require(chick is { Kind: AnimalKind.BrownChicken, Age: 0, OwnerId: 1, Stall: 0, ParentId: null }
            && chick.HomeId == Coop && result.ItemFlows!.Count == 3, "wrong species, payer or duplicate consumption");
        var hatch = (await next.EventsAsync()).Single(ev => ev.Payload is AnimalHatched).Payload;
        Require(hatch == new AnimalHatched(1, chick, cost), "hatch event linked to wrong egg");
        InitialWorld.Validate(result);
        await next.CheckpointAsync("after hatch");
        await using var reloaded = await ServerEngine.CreateAsync(store);
        var owner = await JoinFarm(reloaded);
        await EnterCoop(reloaded, owner);
        Require((await Snapshot(reloaded)).Entities!.Animals.Single() == chick, "hatched again after reload");
        await Travel(reloaded, owner, result.Entities.Buildings.Single(b => b.Id == Coop).RoomId!, 3, 8);
        await Apply(reloaded, new NameOffspring(owner, chick.Id, chick.Version,
            (await Actor(reloaded, owner)).MovementEpoch, "栗子"));
        Require((await Snapshot(reloaded)).Entities!.Animals.Single().Name == "栗子", "owner could not name hatchling");
    });

    public static async Task IncubationGuards()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Ready(3));
        var p = await JoinFarm(e);
        await Grant(e, 5, "cc-442");
        await Grant(e, 6, "cc-444");
        await Travel(e, p, "Farm", 6, 9);
        await RejectWith(e, await PlaceEgg(e, p), ErrorCode.OutOfReach);
        await EnterCoop(e, p, 10, 7);
        await RejectWith(e, await PlaceEgg(e, p), ErrorCode.OutOfReach);
        await EnterCoop(e, p);
        var egg = await PlaceEgg(e, p);
        await RejectWith(e, egg with { EggSlot = -1 }, ErrorCode.InvalidSlot);
        await RejectWith(e, egg with { EggSlot = 6 }, ErrorCode.InvalidPayload);
        await RejectWith(e, egg with { ExpectedBackpackVersion = 0 }, ErrorCode.StaleInventory);
        await RejectWith(e, egg with { ExpectedMovementEpoch = 0 }, ErrorCode.StaleUpdate);
        await Apply(e, egg);
        await RejectWith(e, egg, ErrorCode.StaleEntity);
        var world = await Snapshot(e);
        Require(Backpack(world).Slots[5] == null && Backpack(world).Slots[6]?.DefinitionId == "cc-444" &&
            world.ItemFlows!.Count == 3, "bad request charged an egg or accepted a feather");

        await using var small = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Ready(1));
        var farmer = await JoinFarm(small);
        await Grant(small, 5, "cc-176");
        await EnterCoop(small, farmer);
        await RejectWith(small, await PlaceEgg(small, farmer), ErrorCode.InvalidObject);
        Require(Backpack(await Snapshot(small)).Slots[5] != null, "basic coop took an egg");
    }

    public static async Task FullCoop()
    {
        var w = Ready(2);
        var occupants = Enumerable.Range(0, 8).Select(i =>
            new AnimalState(Guid.NewGuid(), AnimalKind.WhiteChicken, Coop, 3, 3) { OwnerId = 1, Stall = i });
        var store = new MemoryStore();
        await using var e = await ServerEngine.CreateAsync(store, initialWorld: w with
        {
            Entities = w.Entities! with { Animals = [..occupants] }
        });
        var p = await JoinFarm(e);
        await Grant(e, 5, "cc-442");
        await EnterCoop(e, p);
        await Apply(e, await PlaceEgg(e, p));
        for (int i = 0; i < 7; i++)
        {
            await e.DrainOutboundAsync(p);
            await Morning(e);
        }
        await EnterCoop(e, p);
        var full = await Snapshot(e);
        Require(full.Entities!.Animals.Length == 8 && Backpack(full).Slots[5] == null, "full coop lost its capacity");
        await RejectWith(e, await PlaceEgg(e, p), ErrorCode.ResourceBusy);
        var hen = full.Entities.Animals.Single(a => a.Stall == 3);
        await Visit(e, p, hen);
        await Apply(e, new SellAnimal(p, hen.Id, hen.Version, (await Actor(e, p)).MovementEpoch, full.Wallet.Version));
        await EnterCoop(e, p);
        var result = await Snapshot(e);
        Require(result.Entities!.Animals.Length == 8 && result.Entities.Animals.Single(a => a.Stall == 3) is
            { Kind: AnimalKind.Duck, Age: 0, OwnerId: 1 } && result.ItemFlows!.Count == 2,
            "ready duck lost, charged twice, or wrong stall");
        InitialWorld.Validate(result);
    }

    public static async Task EggSaveRetry()
    {
        foreach (var (egg, expected) in new[] { ("cc-176", AnimalKind.WhiteChicken), ("cc-174", AnimalKind.WhiteChicken),
            ("cc-180", AnimalKind.BrownChicken), ("cc-182", AnimalKind.BrownChicken), ("cc-442", AnimalKind.Duck) })
        {
            var store = new MemoryStore();
            await using var e = await ServerEngine.CreateAsync(store, initialWorld: Ready(3, new(1, 3, 25, 2350)));
            var p = await JoinFarm(e);
            await Grant(e, 5, egg, quality: ItemQuality.Iridium);
            await EnterCoop(e, p);
            await Apply(e, await PlaceEgg(e, p));
            await Travel(e, p, "Farm", 6, 9);
            var w = await Snapshot(e);
            var home = w.Entities!.Buildings.Single(b => b.Id == Coop);
            await RejectWith(e, new DemolishBuilding(p, Coop, home.Version, (await Actor(e, p)).MovementEpoch),
                ErrorCode.ContainerNotEmpty);
            store.Fail = true;
            await Host(e.BeginDayTransitionAsync(new(w.Calendar.DayId)), ErrorCode.StorageFailed);
            Require((await Snapshot(e)).Entities!.Animals.IsEmpty, "failed save leaked a chick");
            store.Fail = false;
            await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
            for (int i = 0; i < 6; i++)
            {
                await e.DrainOutboundAsync(p);
                await Morning(e);
            }
            await EnterCoop(e, p);
            var result = await Snapshot(e);
            Require(result.Calendar.Year == 2 && result.Entities!.Animals.Single().Kind == expected &&
                result.ItemFlows!.Count == 2 && result.ItemFlows.Last().Item.Quality == ItemQuality.Iridium,
                "egg, quality or year rollover lost on retry");
            InitialWorld.Validate(result);
        }
    }

    public static async Task EggHistory()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: Ready(2));
        var p = await JoinFarm(e);
        await Grant(e, 5, "cc-176", quality: ItemQuality.Silver);
        await EnterCoop(e, p);
        await Apply(e, await PlaceEgg(e, p));
        var active = await Snapshot(e);
        InitialWorld.Validate(active);
        var coop = active.Entities!.Buildings.Single(h => h.Id == Coop);
        var job = coop.Incubator!;
        static WorldSnapshot ReplaceHome(WorldSnapshot w, Guid id, IncubatingEgg pending)
        {
            var home = w.Entities!.Buildings.Single(b => b.Id == id);
            return w with { Entities = w.Entities with
            {
                Buildings = w.Entities.Buildings.Replace(home, home with { Incubator = pending })
            } };
        }
        foreach (var bad in new[] { job with { OwnerId = 2 }, job with { StartedStep = job.StartedStep + 1 },
            job with { StartedStep = job.StartedStep - 1 }, job with { ConsumptionId = active.ItemFlows![0].OperationId },
            job with { Egg = new("cc-176", 1) }, job with { Egg = new("cc-442", 1, ItemQuality.Silver) },
            job with { Egg = new("cc-176", 2, ItemQuality.Silver) }, job with { Egg = null! } })
            Invalid(ReplaceHome(active, Coop, bad));
        Invalid(ReplaceHome(active, Barn, job));
        Invalid(active with { ItemFlows = active.ItemFlows!.RemoveAt(1) });

        for (int i = 0; i < 7; i++)
        {
            await e.DrainOutboundAsync(p);
            await Morning(e);
        }
        await EnterCoop(e, p);
        var done = await Snapshot(e);
        var hatched = done.Entities!.Animals.Single();
        InitialWorld.Validate(done);
        Invalid(ReplaceHome(done, Coop, job));
        Invalid(done with { Entities = done.Entities with
        {
            Animals = [hatched, hatched with { Id = Guid.NewGuid(), Stall = 1 }]
        } });
        foreach (var bad in new[] { hatched with { OwnerId = 2 }, hatched with { Kind = AnimalKind.Duck },
            hatched with { HatchedFrom = Guid.NewGuid() }, hatched with { BornDayId = 5, Version = 5 } })
            Invalid(done with { Entities = done.Entities with { Animals = [bad] } });
    }
}
