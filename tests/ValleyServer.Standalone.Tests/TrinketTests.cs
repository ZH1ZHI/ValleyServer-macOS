using ValleyServer.Standalone;
using static FarmFixture;

static class TrinketTests
{
    public static async Task Ring()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        await Travel(e, a, "Town");
        await Grant(e, 2, "ring");
        await Grant(e, 3, "ore");
        var ring = Backpack(await Snapshot(e)).Slots[2]!;
        await RejectWith(e, new ForgeItem(a, 2, 3, 2, 1), ErrorCode.InsufficientItems);
        await Grant(e, 3, "ore");
        await Apply(e, new ForgeItem(a, 2, 3, 3, 1));
        await RejectWith(e, new ForgeItem(a, 2, 3, 4, 1), ErrorCode.InvalidPhase);
        await Apply(e, new EquipItem(a, 2, EquipmentSlot.LeftRing, 4));
        var w = await Snapshot(e);
        Require(w.Players[0].TrinketPower == 1 && Backpack(w).Slots[3] == null, "ring power");
        InitialWorld.Validate(w);
        await Apply(e, new UnequipItem(a, EquipmentSlot.LeftRing, 2, 5));
        await RejectWith(e, new UnforgeItem(a, 2, 0, 6, 1), ErrorCode.IncompatibleStack);
        await Apply(e, new UnforgeItem(a, 2, 3, 6, 1));
        var after = await Snapshot(e);
        Require(Backpack(after).Slots[2] == ring && Backpack(after).Slots[3] == new ItemStack("ore", 1)
            && (await e.EventsAsync()).Count(x => x.Payload is TrinketEffectChanged) == 2, "same instance, refund and deactivation");
        InitialWorld.Validate(after);
    }

    public static Task Recovery() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 44 });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await EnterMine(e, a);
            await Host(e.ApplyDamageAsync(new(1, 100, 0, "fall")));
            var fallen = await Snapshot(e);
            Require(fallen.Players[0].Lost!.IncidentId == fallen.Players[0].Passout!.Id
                && Backpack(fallen).Slots[0]!.Quantity == 9 && fallen.Players[0].ResumeLocationId == "Town", "one lost unit");
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        var b = await JoinFarm(r, 2);
        var previous = (await Snapshot(r)).Players[0];
        var lost = previous.Lost!;
        await Travel(r, b, "Town");
        await RejectWith(r, new RecoverLostItems(b, lost.CostId, 0, 0, 1), ErrorCode.StaleEntity);
        await Host(r.RescuePlayerAsync(new(1, previous.Passout!.Id)));
        var owner = await JoinFarm(r);
        await Travel(r, owner, "Town");
        var recover = new RecoverLostItems(owner, lost.CostId, 0, 1, 1);
        await RejectWith(r, recover with { TargetSlot = 1 }, ErrorCode.IncompatibleStack);
        await Apply(r, recover);
        await RejectWith(r, recover with { ExpectedBackpackVersion = 2 }, ErrorCode.StaleEntity);
        var w = await Snapshot(r);
        Require(Backpack(w).Slots[0]!.Quantity == 10 && w.Players[0].Lost == null, "one recovery");
        Invalid(w with { Players = w.Players.SetItem(0, w.Players[0] with { Lost = lost }) });
        InitialWorld.Validate(w);
    });
}
