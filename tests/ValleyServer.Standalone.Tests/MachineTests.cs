using System.Collections.Immutable;
using ValleyServer.Standalone;
using static FarmFixture;

static class MachineTests
{
    private static async Task<(Guid, string)> Setup(ServerEngine e, string item = "turnip", int count = 1)
    {
        var a = await JoinFarm(e);
        await Grant(e, 2, "preserver");
        await Grant(e, 3, item, count, ItemQuality.Gold);
        await Apply(e, new PlaceObject(a, 2, new(2, 1), 2));
        return (a, (await Machine(e)).Id);
    }
    private static async Task<WorldObjectState> Machine(ServerEngine e) => (await Snapshot(e)).Entities!.Objects.Single();

    public static async Task Cycle()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var (a, id) = await Setup(e);
        var b = await JoinFarm(e, 2);
        await Apply(e, new InsertMachineInput(a, id, 3, 3, 0));
        var started = await Machine(e);
        var batch = started.Machine!.Batch!;
        Require(Backpack(await Snapshot(e)).Slots[3] == null && batch.Id == (await Snapshot(e)).ItemFlows!.Last().OperationId,
            "exact input consumption");
        await RejectWith(e, new CollectMachineOutput(a, id, 3, 4, 1, batch.Id), ErrorCode.InvalidPhase);
        await RejectWith(e, new RemoveObject(a, id, 2, 1, 4), ErrorCode.ResourceBusy);
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(14));
        Require((await Machine(e)).Machine!.Batch is { CompletedSteps: 2, Ready: false }, "progress");
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(14));
        var done = await Machine(e);
        Require(done is { Version: 4, Machine.Batch.Ready: true }, "finished exactly once");
        await RejectWith(e, new CancelProcessing(a, id, 3, 4, 4, batch.Id), ErrorCode.InvalidPhase);
        await RejectWith(e, new CollectMachineOutput(b, id, 0, 0, 4, batch.Id), ErrorCode.IncompatibleStack);
        var results = await Task.WhenAll(e.ExecuteAsync(new CollectMachineOutput(a, id, 3, 4, 4, batch.Id)),
            e.ExecuteAsync(new CollectMachineOutput(b, id, 3, 0, 4, batch.Id)));
        var w = await Snapshot(e);
        Require(results.Count(r => r.Kind == ResultKind.Applied) == 1 && results.Any(r => r.Error == ErrorCode.StaleEntity)
            && w.Entities!.Inventories.SelectMany(i => i.Slots).Count(i => i == new ItemStack("pickled-turnip", 1, ItemQuality.Gold)) == 1,
            "one winner");
        var events = (await e.EventsAsync()).Select(x => x.Payload).ToArray();
        Require(events.OfType<MachineInputAccepted>().Single().ConsumptionId == batch.Id
            && events.OfType<MachineProcessingStarted>().Single().Change.After == started
            && events.OfType<MachineProgressChanged>().Count() == 3 && events.OfType<MachineOutputReady>().Count() == 1
            && events.OfType<MachineOutputCollected>().Single().GrantId == w.ItemFlows!.Last().OperationId, "facts");
        Invalid(w with { Entities = w.Entities! with { Objects = [done] } });
        InitialWorld.Validate(w);
    }

    public static async Task Cancel()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var (a, id) = await Setup(e, "apple");
        var b = await JoinFarm(e, 2);
        await Apply(e, new SetMachineEnabled(a, id, false, 0));
        await RejectWith(e, new InsertMachineInput(a, id, 3, 3, 1), ErrorCode.InvalidPhase);
        await Apply(e, new SetMachineEnabled(a, id, true, 1));
        await RejectWith(e, new InsertMachineInput(a, id, 0, 3, 2), ErrorCode.InvalidRecipe);
        await RejectWith(e, new InsertMachineInput(a, id, 3, 3, 2), ErrorCode.InsufficientItems);
        await Grant(e, 3, "apple", 1, ItemQuality.Gold);
        var key = new ResourceKey(ResourceKind.Object, id);
        var lease = (await e.AcquireResourceLockAsync(new(b, key))).Lease!;
        await RejectWith(e, new InsertMachineInput(a, id, 3, 4, 2), ErrorCode.ResourceBusy);
        await e.ReleaseResourceLockAsync(new(b, key, lease.LeaseId));
        await Apply(e, new InsertMachineInput(a, id, 3, 4, 2));
        var batch = (await Machine(e)).Machine!.Batch!;
        await RejectWith(e, new CancelProcessing(b, id, 3, 0, 3, batch.Id), ErrorCode.AccessDenied);
        await Apply(e, new LeavePlayer(a));
        a = await JoinFarm(e);
        await RejectWith(e, new CancelProcessing(a, id, 3, 5, 3, Guid.NewGuid()), ErrorCode.StaleEntity);
        await Apply(e, new CancelProcessing(a, id, 3, 5, 3, batch.Id));
        await RejectWith(e, new CancelProcessing(a, id, 3, 5, 3, batch.Id), ErrorCode.StaleEntity);
        await Apply(e, new RemoveObject(a, id, 2, 4, 6));
        Require(Backpack(await Snapshot(e)).Slots[3] == new ItemStack("apple", 2, ItemQuality.Gold)
            && (await e.EventsAsync()).Count(x => x.Payload is MachineProcessingCancelled) == 1, "exact refund");
    }

    public static Task Persistence() => WithDisk(async store =>
    {
        var old = InitialWorld.Create(new(1, 0, 1, 2550));
        await store.WriteAsync(Guid.NewGuid(), old with { SchemaVersion = 30, Entities = old.Entities! with
            { ItemDefinitions = old.Entities.ItemDefinitions.Where(d => d.Machine == null && d.Id != "pickled-turnip").ToImmutableArray() } });
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var (a, id) = await Setup(e);
            await Apply(e, new InsertMachineInput(a, id, 3, 3, 0));
            await Morning(e);
            Require((await Machine(e)).Machine!.Batch!.CompletedSteps == 1, "26:00 and 06:00 are one instant");
        }
        await using var loaded = await ServerEngine.CreateAsync(store);
        var w = await Snapshot(loaded);
        var obj = await Machine(loaded);
        var batch = obj.Machine!.Batch!;
        foreach (var bad in new[] { batch with { CompletedSteps = 3 }, batch with { Id = Guid.NewGuid() },
            batch with { Output = new("wood", 1) }, batch with { FinishStep = 0 } })
            Invalid(w with { Entities = w.Entities! with { Objects = [obj with { Machine = new(true, bad) }] } });
        await JoinFarm(loaded);
        await loaded.AdvanceClockAsync(TimeSpan.FromSeconds(14));
        Require((await Machine(loaded)).Machine!.Batch!.Ready, "resume saved batch");
    });
}
