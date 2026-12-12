using ValleyServer.Standalone;
using static FarmFixture;

static class ResidentTests
{
    public static Task Schedule() => WithDisk(async store =>
    {
        await store.WriteAsync(Guid.NewGuid(), InitialWorld.Create() with { SchemaVersion = 45 });
        Guid id;
        await using (var e = await ServerEngine.CreateAsync(store))
        {
            var a = await JoinFarm(e);
            await Host(e.SpawnNpcAsync(new("Fern", "Cabin", new(1, 1), (await Snapshot(e)).Revision)));
            var n = (await Snapshot(e)).Entities!.Npcs.Single();
            id = n.Id;
            var stop = new NpcStop(610, "Town", new(3, 4), NpcActivity.Working);
            await Host(e.AssignNpcScheduleAsync(new(id, [stop, stop], 0)), ErrorCode.InvalidPayload);
            await Host(e.AssignNpcScheduleAsync(new(id, [stop], 0)));
            await Apply(e, new TalkToNpc(a, id, 1, 0));
            var dialogue = (await Actor(e, a)).Dialogue!;
            await e.AdvanceClockAsync(TimeSpan.FromSeconds(7));
            await RejectWith(e, new ChooseDialogueOutcome(a, dialogue.Id, DialogueChoice.Advice), ErrorCode.StaleEntity);
            var w = await Snapshot(e);
            Require(w.Entities!.Npcs.Single() is { LocationId: "Town", Version: 2, Activity: NpcActivity.Working }, "scheduled scene change");
            Invalid(w with { Entities = w.Entities with { Npcs = [n with { Home = "missing" }] } });
            await e.SaveAsync();
        }
        await using var r = await ServerEngine.CreateAsync(store);
        await JoinFarm(r);
        await Morning(r);
        var npc = (await Snapshot(r)).Entities!.Npcs.Single();
        Require(npc.LocationId == "Cabin" && npc.Activity == NpcActivity.Home && npc.Version == 3, "return home when next day committed");
        await Host(r.ChangeNpcHomeAsync(new(id, "Town", new(5, 5), 3)));
        await Host(r.MoveNpcAsync(new(id, "Town", new(4, 6), NpcActivity.Visiting, 4)));
        await Host(r.RemoveNpcAsync(new(id, 5)));
        await Host(r.MoveNpcAsync(new(id, "Cabin", new(2, 2), NpcActivity.Home, 5)), ErrorCode.StaleEntity);
    });

    public static async Task Dialogue()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var a = await JoinFarm(e);
        var b = await JoinFarm(e, 2);
        await Host(e.SpawnNpcAsync(new("Gale", "Cabin", new(3, 2), 2)));
        var id = (await Snapshot(e)).Entities!.Npcs.Single().Id;
        await Apply(e, new TalkToNpc(a, id, 0, 0));
        var answer = new ChooseDialogueOutcome(a, (await Actor(e, a)).Dialogue!.Id, DialogueChoice.Advice);
        await RejectWith(e, answer with { SessionId = b }, ErrorCode.StaleEntity);
        await Apply(e, answer);
        await RejectWith(e, answer, ErrorCode.StaleEntity);
        await Apply(e, new TalkToNpc(a, id, 0, 0));
        await RejectWith(e, answer with { DialogueId = (await Actor(e, a)).Dialogue!.Id }, ErrorCode.InvalidPhase);
        Require((await Snapshot(e)).Players[0].PersonalFlags.Single().Value.Value == "1/Advice"
            && !(await e.DrainOutboundAsync(b)).Any(m => m.Payload is EventUpdate { Event.Payload: NpcDialogueOutcomeApplied }), "private result");
        await Apply(e, new TalkToNpc(b, id, 0, 0));
        var late = (await Actor(e, b)).Dialogue!;
        await e.AdvanceClockAsync(TimeSpan.FromSeconds(21));
        await RejectWith(e, new ChooseDialogueOutcome(b, late.Id, DialogueChoice.Advice), ErrorCode.StaleEntity);
    }
}
