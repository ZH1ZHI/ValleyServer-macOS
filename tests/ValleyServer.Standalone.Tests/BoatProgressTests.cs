using ValleyServer.Standalone;
using static FarmFixture;

static partial class RestorationTests
{
    public static Task Boat() => WithDisk(async store =>
    {
        var w = Projects(StandardBundles.All.Select(b => b.Id).ToArray());
        await using (var e = await ServerEngine.CreateAsync(store, initialWorld: w))
        {
            var a = await JoinFarm(e);
            await Travel(e, a, "FishShop");
            await RejectWith(e, new ChangePlayerLocation(a, "BoatTunnel", new(6, 12), 0,
                (await Actor(e, a)).MovementEpoch), ErrorCode.MissingPrerequisite);
            await Morning(e);
            w = await Snapshot(e);
            Require(w.Restoration.BoatInvitation && !w.Restoration.FerryReady, "invitation missing after restoration");
            await Travel(e, a, "FishShop");
            await Travel(e, a, "BoatTunnel", 4, 10);
            long epoch = (await Actor(e, a)).MovementEpoch;
            var state = w.Restoration;
            await Host(e.RepairBoatAsync(a, epoch, 709, Backpack(w).Version, state.Version), ErrorCode.OutOfReach);
            await Grant(e, 8, "cc-787", 4);
            w = await Snapshot(e);
            await Host(e.RepairBoatAsync(a, epoch, 787, Backpack(w).Version, state.Version), ErrorCode.InsufficientItems);
            Require((await Snapshot(e)).Revision == w.Revision, "partial repair charged");
            await Grant(e, 8, "cc-787", 1);
            await Host(e.RepairBoatAsync(a, epoch, 787, Backpack(await Snapshot(e)).Version, state.Version));
            await e.ShutdownAsync();
        }
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            var b = await JoinFarm(e, 2);
            w = await Snapshot(e);
            Require(w.Restoration.Repairs.SetEquals([787]) && Backpack(w).Slots[8] == null, "missing partial repair");
            await Host(e.RepairBoatAsync(a, (await Actor(e, a)).MovementEpoch, 787, Backpack(w).Version,
                w.Restoration.Version), ErrorCode.StaleEntity);
            await Travel(e, b, "FishShop");
            await Travel(e, a, "BoatTunnel", 6, 9);
            await Travel(e, b, "BoatTunnel", 6, 9);
            await Grant(e, 8, "cc-709", 120);
            await Grant(e, 9, "cc-709", 81);
            await Grant(e, 8, "cc-709", 200, id: 2);
            w = await Snapshot(e);
            long first = (await Actor(e, a)).MovementEpoch, second = (await Actor(e, b)).MovementEpoch;
            var results = await Task.WhenAll(e.RepairBoatAsync(a, first, 709, Backpack(w).Version, w.Restoration.Version),
                e.RepairBoatAsync(b, second, 709, Backpack(w, 2).Version, w.Restoration.Version));
            Require(results.Count(r => r.Kind == ResultKind.Applied) == 1 &&
                results.Count(r => r.Error == ErrorCode.StaleEntity) == 1, "double repair accepted");
            w = await Snapshot(e);
            Require(w.Entities!.Inventories.Sum(i => i.Slots.Where(x => x?.DefinitionId == "cc-709")
                .Sum(x => x!.Quantity)) == 201, "wrong amount consumed in repair race");
            await Travel(e, a, "BoatTunnel", 8, 11);
            await Grant(e, 10, "cc-337", 5);
            w = await Snapshot(e);
            await Host(e.RepairBoatAsync(a, (await Actor(e, a)).MovementEpoch, 337, Backpack(w).Version, w.Restoration.Version));
            w = await Snapshot(e);
            Require(w.Restoration.Repairs.Count == 3 && !w.Restoration.FerryReady &&
                !w.TeamFlags.ContainsKey(TravelProgress.Ferry), "early ferry launch");
            await Morning(e);
            await e.ShutdownAsync();
        }
        await using var restored = await ServerEngine.CreateAsync(store);
        w = await Snapshot(restored);
        Require(w.Restoration.FerryReady && w.TeamFlags[TravelProgress.Ferry].Value == TravelProgress.Enabled,
            "ferry not available after overnight + reload");
        Invalid(w with { Restoration = w.Restoration with { Repairs = [787, 709] } });
    });
}
