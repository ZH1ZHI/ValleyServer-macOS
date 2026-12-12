using ValleyServer.Standalone;
using static FarmFixture;

static class CompanionTests
{
    public static async Task Pet()
    {
        var store = new MemoryStore { Fail = true };
        await using var e = await ServerEngine.CreateAsync(store);
        var a = await JoinFarm(e);
        await Apply(e, new AdoptPet(a, PetKind.Dog, "Pepper", 0));
        await RejectWith(e, new AdoptPet(a, PetKind.Cat, "Dawn", 0), ErrorCode.ResourceBusy);
        var pet = (await Snapshot(e)).Players[0].Pet!;
        var water = new FillPetBowl(a, pet.Id, 0, 0, 0, 0);
        await RejectWith(e, water, ErrorCode.InvalidTool);
        await Grant(e, 2, "watering-can");
        await Apply(e, new SelectActiveItem(a, 2, 1));
        await Apply(e, water with { ExpectedBackpackVersion = 2 });
        await RejectWith(e, water, ErrorCode.StaleEntity);
        await JoinFarm(e, 2);
        await Apply(e, new LeavePlayer(a));
        await e.BeginDayTransitionAsync(new(1));
        Require((await Snapshot(e)).Players[0].Pet!.BowlFull, "bowl still filled on save failure");
        store.Fail = false;
        await Host(e.RetryDayTransitionAsync(new((await e.InspectAsync()).Transition!.TransitionId)));
        await Morning(e);
        var w = await Snapshot(e);
        Require(Backpack(w).Slots[2]!.Instance!.Charge == 5 && w.Players[0].Pet is { Friendship: 5, BowlFull: false, Version: 2 }
            && (await e.EventsAsync()).Count(x => x.Payload is PetFriendshipChanged) == 1, "one charge and one offline gain");
        Invalid(w with { Players = w.Players.SetItem(0, w.Players[0] with { Pet = pet with { Friendship = 55 } }) });
    }

    public static Task Horse() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 40 });
        Guid stable;
        HorseState saved;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var barn = await Construct(e, a, BuildingKind.Stable);
            stable = barn.Id;
            await Host(e.AssignHorseAsync(new(stable, 1, (await Snapshot(e)).Revision)));
            var horse = (await Snapshot(e)).Players[0].Horse!;
            var epoch = (await Actor(e, a)).MovementEpoch;
            var mount = new MountHorse(a, horse.Id, 0, 0, epoch);
            var b = await JoinFarm(e, 2);
            await Travel(e, b, "Farm", 11, 12);
            await RejectWith(e, mount with { SessionId = b, ExpectedMovementEpoch = 1 }, ErrorCode.AccessDenied);
            await RejectWith(e, new DemolishBuilding(a, stable, 2, epoch), ErrorCode.ResourceBusy);
            await Apply(e, mount);
            await Host(e.AssignHorseAsync(new(stable, 2, (await Snapshot(e)).Revision)), ErrorCode.ResourceBusy);
            await RejectWith(e, new DropItems(a, 0, 1, 0), ErrorCode.InvalidPhase);
            await Apply(e, new ApplyPlayerMovement(a, new(13, 12), 2, 1, epoch));
            await Apply(e, new DismountHorse(a, horse.Id, 1));
            await RejectWith(e, mount, ErrorCode.StaleEntity);
            await Apply(e, new MountHorse(a, horse.Id, 1, 2, epoch));
            await Travel(e, a, "Town");
            Require((await Actor(e, a)).MountId == null, "dismount when leaving farm");
            await Host(e.AssignHorseAsync(new(stable, 2, (await Snapshot(e)).Revision)));
            await Travel(e, b, "Farm", 13, 12);
            await Apply(e, new MountHorse(b, horse.Id, 1, 0, (await Actor(e, b)).MovementEpoch));
            await e.ApplyDamageAsync(new(2, 100, 0, "fall"));
            Require((await Actor(e, b)).MountId == null, "dismount when unconscious");
            saved = (await Snapshot(e)).Players[1].Horse!;
            Require(saved.Position == new Position(13, 12) && saved.Id == horse.Id, "horse followed rider");
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var w = await Snapshot(r);
        Require(w.Players[1].Horse == saved, "persisted position");
        Invalid(w with { Players = w.Players.SetItem(0, w.Players[0] with { Horse = saved }) });
        await Host(r.AssignHorseAsync(new(stable, null, w.Revision)));
        Require((await Snapshot(r)).Players.All(p => p.Horse == null), "released stable");
    });
}
