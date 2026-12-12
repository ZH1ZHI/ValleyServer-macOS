using ValleyServer.Standalone;
using static FarmFixture;

static class DungeonTests
{
    public static async Task Progress()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Travel(e, a, "Town", 4, 4);
        await RejectWith(e, new EnterDungeonLevel(a, 4, 1, 1), ErrorCode.MissingPrerequisite);
        var floor = await EnterMine(e, a);
        await RejectWith(e, new ApplyPlayerMovement(a, DungeonLevel.Exit, 2, 1, 2), ErrorCode.PositionBlocked);
        await RejectWith(e, new UseLadder(a, floor.Id, 0, 2), ErrorCode.MissingPrerequisite);
        await RejectWith(e, new DropItems(a, 0, 1, 0), ErrorCode.InvalidLocation);
        await RejectWith(e, new PlaceChest(a, 4, new(3, 3), 0), ErrorCode.InvalidLocation);
        floor = await Unlock(e, a, floor);
        var claim = new ClaimDungeonReward(a, floor.Id, 2, 2, 2, 0, 1);
        await RejectWith(e, claim with { TargetSlot = 0 }, ErrorCode.IncompatibleStack);
        await Apply(e, claim);
        await RejectWith(e, claim with { ExpectedProgressVersion = 2, ExpectedBackpackVersion = 1 }, ErrorCode.StaleEntity);
        await Apply(e, new UseShaft(a, floor.Id, 2, 2));
        var three = (await e.InspectAsync()).DungeonLevels.Single(l => l.Number == 3);
        three = await Unlock(e, a, three);
        await RejectWith(e, new UseLadder(a, three.Id, 2, 3), ErrorCode.MissingPrerequisite);
        await Apply(e, new RestoreVolcanoBridge(a, three.Id, 2, 3, 0, 1, 0));
        await Apply(e, new UseLadder(a, three.Id, 2, 3));
        var w = await Snapshot(e);
        Require(w.Dungeon.Bridge && w.Players[0].Mine.Deepest == 4 && w.Players[0].Vitals!.Health == 95
            && Backpack(w).Slots[0]!.Quantity == 7 && Backpack(w).Slots[2] == new ItemStack("ore", 1), "persistent reward and shaft");
        Invalid(w with { Dungeon = new() });
        Invalid(w with { ItemFlows = w.ItemFlows!.RemoveAt(0) });
        var fourth = await EnterMine(e, a, 4);
        Require(fourth.Number == 4 && (await e.EventsAsync()).Count(x => x.Payload is DungeonRewardClaimed) == 1, "reentry");
    }

    public static async Task Instances()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Host(e.ChangeDungeonDifficultyAsync(new(DungeonDifficulty.Challenge, 0)));
        await Host(e.GenerateDungeonLevelAsync(new(1, 1)));
        var first = await EnterMine(e, a);
        await RejectWith(e, new ChangePlayerLocation(b, first.Room.Id, new(2, 2), 2, 0), ErrorCode.AccessDenied);
        await EnterMine(e, b);
        await Host(e.RetireLocationAsync(new(first.Room.Id, first.Id)), ErrorCode.LocationBusy);
        await Host(e.ChangeDungeonDifficultyAsync(new(DungeonDifficulty.Standard, 1)), ErrorCode.ResourceBusy);
        await Apply(e, new LeavePlayer(a));
        await Host(e.RetireDungeonLevelAsync(new(first.Id, 0)), ErrorCode.LocationBusy);
        await Travel(e, b, "Town", 4, 4);
        await Host(e.RetireDungeonLevelAsync(new(first.Id, 0)));
        var second = await EnterMine(e, b);
        Require(first.Id != second.Id && first.Seed == second.Seed, "repeatable generation, unique instance");
        await RejectWith(e, new ActivateDungeonSwitch(b, first.Id, 0, (await Actor(e, b)).MovementEpoch, 0), ErrorCode.StaleEntity);
        await Morning(e);
        var view = await e.InspectAsync();
        Require(view.DungeonLevels.IsEmpty && view.OnlinePlayers.Single().LocationId == "Cabin"
            && view.Locations.All(l => !l.Definition.Id.StartsWith("cave-")), "safe after evacuation");
        InitialWorld.Validate(view.World);
    }

    public static Task Persistence() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 43 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var first = await Unlock(e, a, await EnterMine(e, a));
            await Apply(e, new ClaimDungeonReward(a, first.Id, 2, 2, 2, 0, 1));
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var owner = await JoinFarm(r);
        var view = await r.InspectAsync();
        Require(view.DungeonLevels.IsEmpty && view.OnlinePlayers.Single().Position == DungeonLevel.Entrance
            && view.World.Players[0].Mine.Rewards.ContainsKey(1), "fallback and progress");
        var regenerated = await Unlock(r, owner, await EnterMine(r, owner));
        await RejectWith(r, new ClaimDungeonReward(owner, regenerated.Id, 2, 1, 3, 1, 2), ErrorCode.StaleEntity);
    });
}
