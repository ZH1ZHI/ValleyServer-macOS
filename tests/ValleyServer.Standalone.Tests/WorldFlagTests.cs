using System.Text.Json;
using System.Text.Json.Nodes;
using ValleyServer.Standalone;

static class WorldFlagTests
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task<Guid> Join(ServerEngine e, long player = 1)
    {
        var id = Guid.NewGuid();
        await e.ExecuteAsync(new OpenSession(id));
        Check((await e.ExecuteAsync(new JoinPlayer(id, player))).Kind == ResultKind.Applied, "join");
        return id;
    }

    private const string Key = "story.bridge";
    private static SetWorldFlag Start(FlagTarget target) => new(target, Key, "started", 0, "quest");

    public static async Task Lifecycle()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var target = FlagTarget.Personal(1);
        var set = Start(target);
        var clear = new ClearWorldFlag(target, Key, 0, "reset");
        Check((await e.ClearWorldFlagAsync(clear)).Kind == ResultKind.NoChange, "clear missing");
        Check((await e.SetWorldFlagAsync(set)).Kind == ResultKind.Applied, "first set");
        var first = (await e.InspectAsync()).World;
        Check((await e.SetWorldFlagAsync(set with { ExpectedVersion = 1, Source = "other" })).Kind == ResultKind.NoChange, "same value");
        Check((await e.SetWorldFlagAsync(set with { ExpectedVersion = 1, Value = "done" })).Kind == ResultKind.Applied, "change");
        Check((await e.ClearWorldFlagAsync(clear with { ExpectedVersion = 1 })).Error == ErrorCode.StaleEntity, "old clear");
        Check((await e.ClearWorldFlagAsync(clear with { ExpectedVersion = 2 })).Kind == ResultKind.Applied, "clear");
        Check((await e.ClearWorldFlagAsync(clear with { ExpectedVersion = 3 })).Kind == ResultKind.NoChange, "clear twice");
        Check((await e.SetWorldFlagAsync(set)).Error == ErrorCode.StaleEntity, "old create after clear");
        Check((await e.SetWorldFlagAsync(set with { ExpectedVersion = 3 })).Kind == ResultKind.Applied, "recreate");
        var last = (await e.InspectAsync()).World;
        Check(first.Players[0].PersonalFlags[Key] == new WorldFlagState("started", 1, "quest")
            && last.Players[0].PersonalFlags[Key] == new WorldFlagState("started", 4, "quest")
            && last.Revision == first.Revision + 3, "immutable snapshots and one commit per change");
        var events = (await e.EventsAsync()).Select(x => x.Payload).OfType<WorldFlagChanged>().ToArray();
        Check(events.All(x => x.Target == target && x.Key == Key) && events is [
            { Change: FlagChange.Set, Before: null, After.Version: 1 },
            { Change: FlagChange.Changed, Before.Value: "started", After.Value: "done" },
            { Change: FlagChange.Cleared, Before.Value: "done", After.IsSet: false, After.Source: "reset" },
            { Change: FlagChange.Set, Before.Version: 3, After.Version: 4 }], "ordered facts");
    }

    public static async Task Visibility()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var one = FlagTarget.Personal(1);
        var two = FlagTarget.Personal(2);
        await e.SetWorldFlagAsync(Start(one) with { Value = "first" });
        await e.SetWorldFlagAsync(Start(two) with { Value = "second" });
        await e.SetWorldFlagAsync(Start(FlagTarget.Team) with { Value = "shared" });
        var a = await Join(e);
        var messages = (await e.DrainOutboundAsync(a)).Select(x => x.Payload).ToArray();
        Check(messages.OfType<AvailablePlayers>().Single().Players.All(p => p.PersonalFlags.IsEmpty), "lobby redaction");
        var first = messages.OfType<JoinBaseline>().Single().World;
        Check(first.TeamFlags[Key].Value == "shared" && first.Players[0].PersonalFlags[Key].Value == "first"
            && first.Players[1].PersonalFlags.IsEmpty, "first baseline");
        var b = await Join(e, 2);
        var second = (await e.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single().World;
        Check(second.TeamFlags[Key].Value == "shared" && second.Players[0].PersonalFlags.IsEmpty
            && second.Players[1].PersonalFlags[Key].Value == "second", "second baseline");
        await e.DrainOutboundAsync(a);
        await e.ClearWorldFlagAsync(new(one, Key, 1, "reset"));
        Check((await e.DrainOutboundAsync(b)).IsEmpty, "no private update for observer");
        await e.SetWorldFlagAsync(Start(FlagTarget.Team) with { Value = "open", ExpectedVersion = 1 });
        var mine = (await e.DrainOutboundAsync(a)).Select(x => ((EventUpdate)x.Payload).Event).ToArray();
        var theirs = ((EventUpdate)(await e.DrainOutboundAsync(b)).Single().Payload).Event;
        Check(mine.Length == 2 && mine[0].Payload is WorldFlagChanged { Target.PlayerId: 1, Change: FlagChange.Cleared }
            && mine[1] == theirs && theirs.Payload is WorldFlagChanged { Target.Scope: FlagScope.Team, After.Value: "open" },
            "owner and shared events");
        var full = (await e.InspectAsync()).World;
        Check(full.Players[0].PersonalFlags[Key].Value is null && full.Players[1].PersonalFlags[Key].Value == "second"
            && full.TeamFlags[Key].Value == "open", "host sees all scopes");
    }

    public static async Task Races()
    {
        await using var e = await ServerEngine.CreateAsync(new MemoryStore());
        var set = Start(FlagTarget.Team);
        var race = await Task.WhenAll(e.SetWorldFlagAsync(set), e.SetWorldFlagAsync(set with { Value = "other" }));
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Count(r => r.Error == ErrorCode.StaleEntity) == 1, "single writer");
        Check((await e.SetWorldFlagAsync(set with { Key = "story.gate" })).Kind == ResultKind.Applied, "independent key");
        race = await Task.WhenAll(e.ClearWorldFlagAsync(new(FlagTarget.Team, Key, 1, "reset")),
            e.SetWorldFlagAsync(set with { Value = "done", ExpectedVersion = 1 }));
        var w = (await e.InspectAsync()).World;
        Check(race.Count(r => r.Kind == ResultKind.Applied) == 1 && race.Count(r => r.Error == ErrorCode.StaleEntity) == 1
            && w.Revision == 3 && w.TeamFlags[Key].Version == 2 && w.TeamFlags["story.gate"].Version == 1, "clear versus update");
    }

    public static async Task Guards()
    {
        var seed = InitialWorld.Create() with { Calendar = new(1, 0, 1, 2550) };
        await using var e = await ServerEngine.CreateAsync(new MemoryStore(), initialWorld: seed);
        var a = await Join(e);
        var set = Start(FlagTarget.Team);
        await e.DrainOutboundAsync(a);
        var before = (await e.InspectAsync()).World;
        foreach (var bad in new[] { set with { Target = default }, set with { Target = new(FlagScope.Personal) },
            set with { Target = new(FlagScope.Team, 1) }, set with { Key = "bad key" }, set with { Key = new string('x', 257) },
            set with { Value = null! }, set with { Value = "" }, set with { ExpectedVersion = -1 }, set with { Source = "bad\nsource" } })
            Check((await e.SetWorldFlagAsync(bad)).Error == ErrorCode.InvalidPayload, "invalid input");
        Check((await e.SetWorldFlagAsync(Start(FlagTarget.Personal(99)))).Error == ErrorCode.RoleUnavailable, "unknown owner");
        Check((await e.ClearWorldFlagAsync(new(FlagTarget.Team, Key, 0, ""))).Error == ErrorCode.InvalidPayload, "missing source");
        Check((await e.InspectAsync()).World.Revision == before.Revision && (await e.DrainOutboundAsync(a)).IsEmpty, "no side effects");
        await e.ExecuteAsync(new AdvanceSimulation(TimeSpan.FromSeconds(7)));
        Check((await e.SetWorldFlagAsync(set)).Error == ErrorCode.InvalidPhase
            && (await e.ClearWorldFlagAsync(new(FlagTarget.Team, Key, 0, "reset"))).Error == ErrorCode.InvalidPhase, "day transition");
    }

    public static async Task Persistence()
    {
        var path = Path.Combine(Path.GetTempPath(), "flags-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSnapshotStore(path);
            await using (var e = await ServerEngine.CreateAsync(store))
            {
                var a = await Join(e);
                await e.SetWorldFlagAsync(Start(FlagTarget.Personal(1)));
                await e.ExecuteAsync(new LeavePlayer(a));
                await e.SetWorldFlagAsync(Start(FlagTarget.Personal(2)));
                await e.ClearWorldFlagAsync(new(FlagTarget.Personal(2), Key, 1, "reset"));
                await e.SetWorldFlagAsync(Start(FlagTarget.Team));
                await e.ClearWorldFlagAsync(new(FlagTarget.Team, Key, 1, "reset"));
                await e.SaveAsync();
            }
            await using var restored = await ServerEngine.CreateAsync(store);
            var b = await Join(restored, 2);
            var w = (await restored.DrainOutboundAsync(b)).Select(x => x.Payload).OfType<JoinBaseline>().Single().World;
            Check(w.TeamFlags[Key] is { IsSet: false, Version: 2 } && w.Players[1].PersonalFlags[Key] is { IsSet: false, Version: 2 }
                && w.Players[0].PersonalFlags.IsEmpty, "restored owner baseline");
            Check((await restored.InspectAsync()).World.Players[0].PersonalFlags[Key].Value == "started", "full save");
            foreach (var target in new[] { FlagTarget.Team, FlagTarget.Personal(2) })
            {
                Check((await restored.SetWorldFlagAsync(Start(target))).Error == ErrorCode.StaleEntity, "restart replay guard");
                Check((await restored.SetWorldFlagAsync(Start(target) with { ExpectedVersion = 2 })).Kind == ResultKind.Applied, "restart recreate");
            }
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    public static Task Migration()
    {
        var json = JsonSerializer.SerializeToNode(InitialWorld.Create())!;
        json["SchemaVersion"] = 18;
        json.AsObject().Remove("TeamFlags");
        foreach (var p in json["Players"]!.AsArray()) p!.AsObject().Remove("PersonalFlags");
        var old = json.Deserialize<WorldSnapshot>()!;
        var w = InventoryModel.Upgrade(old);
        Check(w.SchemaVersion == InitialWorld.CurrentSchema && w.Revision == old.Revision + 1 && w.TeamFlags.IsEmpty
            && w.Players.All(p => p.PersonalFlags.IsEmpty) && InventoryModel.Upgrade(w) == w, "migrate once");
        var player = w.Players[0];
        foreach (var invalid in new[] {
            old with { SchemaVersion = InitialWorld.CurrentSchema },
            w with { TeamFlags = w.TeamFlags.Add(Key, new(null, 1, "bad")) },
            w with { TeamFlags = w.TeamFlags.Add(Key, new("set", 2, "future")) },
            w with { TeamFlags = w.TeamFlags.Add(" ", new("set", 1, "bad")) },
            w with { Players = w.Players.SetItem(0, player with { PersonalFlags = player.PersonalFlags.Add(Key, new("set", 1, "")) }) } })
        {
            try { InitialWorld.Validate(invalid); }
            catch (InvalidDataException) { continue; }
            throw new Exception("invalid flags accepted");
        }
        return Task.CompletedTask;
    }
}
