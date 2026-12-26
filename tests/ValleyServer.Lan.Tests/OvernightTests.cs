using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class OvernightTests
{
    private static readonly string[] Steps =
    [
        "start", "date", "sleep", "dishOfTheDay", "handleMiniShippingBins", "player.dayupdate",
        "player.divorce", "player.finishDivorce", "updateFarmLayout", "player.wallets", "clearShipping",
        "sendFarmhands", "saveFarmhands", "specialOrders", "processOrders", "questOfTheDay",
        "updateWeather", "buildingUpgrades", "removeItemsFromWorld", "mail", "checkcompletion"
    ];

    private static byte[] Ready(long player, byte action = 0, int? id = null, string key = "sleep") =>
        LobbyProtocol.Frame(31, w =>
        {
            w.Write(key);
            w.Write(action);
            if (id.HasValue) w.Write(id.Value);
        }, player);

    private static byte[] Move(long player, uint tick, float x, float y, bool bed) =>
        LobbyProtocol.Frame(0, w =>
        {
            w.Write(player);
            w.Root(new(tick, 1), b =>
            {
                b.Fields(158, 1, 52);
                b.Fields(3, 0);
                b.Write(x * 64); b.Write(y * 64); b.Write(bed);
            });
        }, player);

    private static int CheckLock(byte[] frame, string name)
    {
        var r = NetReader.Frame(frame, 31, -2, out _);
        Check(r.String(24) == name && r.Byte() == 2, "expected ready lock");
        int id = r.Int32();
        Check(r.End && id > 0, "expected active lock id");
        return id;
    }

    private static byte[] SaveFrame(NetVersion clock, NetVersion version, long id = 1) => LobbyProtocol.Frame(0, w =>
    {
        w.Write(id);
        clock.Write(w, root: true);
        w.Write(true);
        w.Block(fields =>
        {
            version.Write(fields);
            fields.Block(xml => xml.Write("opaque"));
            fields.Write(0);
        });
    }, id);

    private static void CheckWakeVersion(byte[] frame)
    {
        var r = NetReader.Frame(frame, 0, -2, out _);
        Check(r.Int64() == 1 && r.Root(NetSchema.Farmer, out var version).Has(101) && version.Host == 77,
            "wake corrections didn't acknowledge the new farmer reference");
    }

    private static void ValidateProtocol()
    {
        var accept = Convert.FromHexString("1F01000000000000000B00000005736C6565700417000000");
        Check(ReadyInput.Read(accept, 1) == new ReadyInput("sleep", ReadyOperation.AcceptLock, 23), "accept format");
        for (int i = 0; i < accept.Length; i++) Check(ReadyInput.Read(accept.AsSpan(0, i), 1) == null, "truncated ack");
        foreach (var invalid in new[] { Ready(2), Ready(1, 2, 1), Ready(1, 8), Ready(1, 4, -1),
            Ready(1, 0, 1), Ready(1, key: "other"), Ready(1, key: "Sleep") })
            Check(ReadyInput.Read(invalid, 1) == null, "invalid vote frame");
        Check(LobbyProtocol.ReadBarrier(LobbyProtocol.DayFinished(), -2) == null, "client variable injection");
        var barrier = LobbyProtocol.Barrier("start", 1);
        Check(LobbyProtocol.ReadBarrier(barrier, 1) == "start" && LobbyProtocol.ReadBarrier(barrier, 2) == null &&
            LobbyProtocol.ReadBarrier(barrier[..^1], 1) == null, "barrier binding");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var round = new OvernightRound(Guid.NewGuid(), new(1, 0, 2, 600), [a, b]);
        Check(!round.Arrive(a, "date") && !round.Arrive(Guid.Empty, "start") && round.Arrive(a, "start") &&
            !round.Arrive(a, "start") && !round.All, "unexpected barrier advancement");
        round.Remove(b);
        Check(round.All, "disconnected member still blocks the night");
        round.Advance();
        Check(round.Barrier == "date" && !round.Arrive(a, "start"), "barrier replay");
        Console.WriteLine("PASS overnight packet types, session binding, barrier ordering and replay");
        var clock = new NetVersion(77, 1);
        var save = SaveFrame(clock, clock);
        Check(FarmerDelta.ReadSaveVersion(save, 1) == clock && FarmerDelta.ReadFrame(save, 1, 1) == null &&
              FarmerDelta.ReadSaveVersion(save, 2) == null &&
              FarmerDelta.ReadSaveVersion(SaveFrame(clock, new(78, 1)), 1) == null, "save version or owner");
        for (int i = 0; i < save.Length; i++)
            Check(FarmerDelta.ReadSaveVersion(save.AsSpan(0, i), 1) == null, "short save");
        Console.WriteLine("PASS version-only save acknowledgement without importing client save data");
    }

    private static async Task CheckStageDeadlines()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var round = new OvernightRound(Guid.NewGuid(), new(1, 0, 2, 600), [a, b]);
        Check(round.Arrive(a, "start"), "first player's overnight confirmation");
        await Until(() => Task.FromResult(Environment.TickCount64 > round.LastProgress));
        var beforeAdvance = Environment.TickCount64;
        round.Remove(b);
        round.Advance();
        Check(round.LastProgress >= beforeAdvance && round.Missing.Single() == a,
            "survivor inherited the missing player's timeout");
        foreach (var step in Steps.Skip(1))
        {
            Check(round.Arrive(a, step), "barrier " + step);
            round.Advance();
        }
        Check(round.Arrive(a, "ready_for_save", new("ready_for_save", ReadyOperation.Ready)), "save vote");
        await Until(() => Task.FromResult(Environment.TickCount64 > round.LastProgress));
        var beforeLock = Environment.TickCount64;
        round.RequestLock(1);
        Check(round.LastProgress >= beforeLock && round.Missing.Single() == a,
            "lock acknowledgement inherited the vote timeout");
        Console.WriteLine("PASS overnight barriers and lock acknowledgements each get a fresh deadline");
    }

    private static async Task GoToBed(LanFixture lan, long id)
    {
        lan.Send(id, WorldProtocolTests.Warp(id, "Cabin", 3, 8, 33));
        lan.Send(id, Move(id, 11, 6, 8, false));
        lan.Send(id, Move(id, 12, id == 1 ? 5 : 9, 7.25f, true));
        await Until(async () => (await lan.Engine.InspectAsync()).OnlinePlayers
            .Any(a => a.PlayerId == id && a.Position.Y == 7.25 && a.LocationId == "Cabin"));
    }

    private static async Task<int> StartVote(LanFixture lan)
    {
        lan.Send(1, Ready(1));
        lan.Send(1, Ready(1));
        Check((await lan.Expect(1, 31, -2, true)).SequenceEqual(LobbyProtocol.ReadyAmounts("sleep", 1, 2)),
            "readiness count");
        lan.Send(2, Ready(2));
        Check((await lan.Expect(1, 31, -2)).SequenceEqual(LobbyProtocol.ReadyAmounts("sleep", 2, 2)),
            "duplicate readiness counted");
        int token = CheckLock(await lan.Expect(1, 31, -2), "sleep");
        await lan.Expect(2, 31, -2, true);
        await lan.Expect(2, 31, -2);
        Check(CheckLock(await lan.Expect(2, 31, -2), "sleep") == token, "mismatched lock");
        return token;
    }

    public static async Task Run()
    {
        ValidateProtocol();
        await CheckStageDeadlines();
        await FullRoster(4);
        await RetrySettlement(sleep: true);
        await RetrySettlement(sleep: false);
        await ForcedChest();
        var initial = LobbySnapshot.NewFarm(playerCount: 2);
        initial = initial with { Entities = initial.Entities! with { Soil = [new("Farm", new(60, 18), 1, false, 0)] } };
        await using var engine = await ServerEngine.CreateAsync(new Store(), initialWorld: initial);
        await engine.SetWeatherForecastAsync(new(WeatherRegion.Farm, WeatherKind.Rain, 1, 0));
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        await lan.Join(2);
        lan.Send(1, Ready(1));
        Check((await lan.Expect(1, 31)).SequenceEqual(LobbyProtocol.ReadyAmounts("sleep", 0, 2)) &&
            (await engine.GetSleepRosterAsync()).Check == null, "remote ready");
        await GoToBed(lan, 1);
        await GoToBed(lan, 2);
        Check((await engine.GetSleepRosterAsync()).Check == null, "rest is not a sleep request");

        int old = await StartVote(lan);
        lan.Send(1, Ready(1, 4, old));
        await Until(async () => (await engine.GetSleepRosterAsync()).Check?.ReadyPlayers.Count == 1);
        lan.Send(2, Ready(2, 5, old));
        foreach (int player in new[] { 1, 2 })
        {
            Check((await lan.Expect(player, 31)).SequenceEqual(LobbyProtocol.ReadyLock("sleep", old, true)), "release");
            Check((await lan.Expect(player, 31)).SequenceEqual(LobbyProtocol.ReadyAmounts("sleep", 0, 2)), "clear count");
        }
        var roster = await engine.GetSleepRosterAsync();
        Check(roster.Check == null && roster.DayId == 1 && roster.Players.All(p => p.Sleep == SleepState.Awake),
            "cancel did not wake all");
        Console.WriteLine("PASS sleeping requires the assigned bed, explicit intent and unanimous acceptance");

        int token = await StartVote(lan);
        Check(token != old, "retired lock id reused");
        lan.Send(1, Ready(1, 4, old));
        lan.Send(2, Ready(2, 4, token));
        lan.Send(2, Ready(2, 4, token));
        await Until(async () => (await engine.GetSleepRosterAsync()).Check?.ReadyPlayers.SetEquals([2L]) == true);
        var session = (await engine.GetSleepRosterAsync()).Players.Single(p => p.PlayerId == 1).SessionId;
        await engine.ExecuteAsync(new RequestResync(session, 0));
        Check((await lan.Expect(1, 31, -2, true)).SequenceEqual(LobbyProtocol.ReadyAmounts("sleep", 2, 2)),
            "lost waiting roster on resync");
        lan.Send(1, Ready(1, 4, token));
        foreach (int id in new[] { 1, 2 })
        {
            Check((await lan.Expect(id, 31, -2, true)).SequenceEqual(LobbyProtocol.ReadyFinish("sleep")), "vote finish");
            await lan.Expect(id, 30, -2);
            Check((await lan.Expect(id, 14, -2)).SequenceEqual(LobbyProtocol.Barrier("start")), "start barrier");
        }
        var world = (await engine.InspectAsync()).World;
        Check(world.Calendar is { DayId: 2, TimeOfDay: 600 } && world.LastSettlement?.DayId == 1 &&
            (await engine.EventsAsync()).Count(e => e.Payload is DayTransitionSaveCompleted) == 1, "one committed night");
        lan.Send(1, LobbyProtocol.Barrier("date", 1));
        lan.Send(1, LobbyProtocol.Barrier("start", 1));
        lan.Send(1, LobbyProtocol.Barrier("start", 1));
        await lan.Drop(2);
        await lan.Expect(1, 19, 2);
        WorldProtocolTests.CheckWeather(await lan.Expect(1, 12), 2, world.Conditions.Regions[WeatherRegion.Farm], world.Calendar);
        WorldProtocolTests.CheckLuck(await lan.Expect(1, 13), 2, world.Conditions.Luck.Value);
        await lan.Expect(1, 0, -2);
        Console.WriteLine("PASS stale votes, duplicate ACKs, sleep resync and peer loss during the committed night");
        await FinishAlone(lan);
        Check(LocationDelta.Read(await lan.Expect(1, 6, -2), -2) is { Wet: true, Add: false, Tile: { X: 60, Y: 18 } },
            "expected overnight rain on the existing farm reference");
        CheckWakeVersion(await lan.Expect(1, 0, -2));
        lan.Send(1, WorldProtocolTests.Warp(1, "Farm", 60, 17, 32));
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Single().LocationId == "Farm");
        var morning = await engine.InspectAsync();
        Check(morning.ReadyCheck == null && morning.OnlinePlayers.Single().MovementEpoch >= 3 &&
            (await engine.EventsAsync()).Count(e => e.Payload is DayStarted) == 1, "lost connection or settled twice");
        Console.WriteLine("PASS all night barriers, save and wake votes, farmer refresh and subsequent warp");
    }

    internal static async Task FullRoster(int count)
    {
        var world = LobbySnapshot.NewFarm(playerCount: count);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        foreach (var player in world.Players) await lan.Join(player.Id);
        foreach (var player in world.Players)
        {
            var bed = player.BedPosition!.Value;
            lan.Send(player.Id, WorldProtocolTests.Warp(player.Id, "Cabin", 3, 8, 33));
            lan.Send(player.Id, Move(player.Id, 11, 6, 8, false));
            lan.Send(player.Id, Move(player.Id, 12, (float)bed.X, (float)bed.Y + 0.25f, true));
            lan.Send(player.Id, Ready(player.Id));
            await Until(async () => (await engine.GetSleepRosterAsync()).Players.Single(p => p.PlayerId == player.Id)
                .Sleep == SleepState.InBed);
        }
        int token = 0;
        foreach (var player in world.Players)
        {
            for (int ready = 1; ready <= count; ready++)
                Check((await lan.Expect(player.Id, 31, -2, true)).SequenceEqual(LobbyProtocol.ReadyAmounts("sleep", ready, count)),
                    "incorrect ready count");
            int received = CheckLock(await lan.Expect(player.Id, 31, -2), "sleep");
            if (token == 0) token = received;
            Check(token == received, "vote lock mismatch");
            lan.Send(player.Id, Ready(player.Id, 4, token));
        }
        foreach (var player in world.Players)
        {
            Check((await lan.Expect(player.Id, 31)).SequenceEqual(LobbyProtocol.ReadyFinish("sleep")), "full roster vote");
            await lan.Expect(player.Id, 30);
            await lan.Expect(player.Id, 14);
        }
        // Keep the player sleeping at the west wall. No animation packet is
        // sent, so this exercises the host's default landing on a busy night.
        long survivor = count >= 5 ? 5 : 1;
        for (long id = count; id >= 1; id--)
        {
            if (id == survivor) continue;
            await lan.Drop(id);
            await lan.Expect(survivor, 19, id);
        }
        lan.Send(survivor, LobbyProtocol.Barrier("start", survivor));
        await lan.Expect(survivor, 12);
        await lan.Expect(survivor, 13);
        await lan.Expect(survivor, 0, -2);
        await FinishAlone(lan, survivor);
        await lan.Expect(survivor, 0, -2);
        if (survivor == 5)
            Check((await engine.InspectAsync()).OnlinePlayers.Single().Position == new Position(2, 5.5),
                "west-wall landing differs from the 1.6.15 graphical client");
        Check((await engine.GetSleepRosterAsync()) is { DayId: 2, Players.Length: 1 } &&
            (await engine.EventsAsync()).Count(e => e.Payload is DaySettlementCompleted) == 1, "full roster settlement");
        Console.WriteLine($"PASS {count} farmhands in separate beds, unanimous lock, one settlement and {count - 1} departures");
    }

    private static async Task ForcedChest()
    {
        var world = LobbySnapshot.NewFarm(playerCount: 1);
        world = world with
        {
            Players = [world.Players[0] with { ResumeLocationId = "Cabin", ResumePosition = new(3, 4) }],
            Calendar = world.Calendar with { TimeOfDay = 2550 }
        };
        var options = new ServerOptions { TimePerTenMinutes = TimeSpan.FromSeconds(2) };
        await using var engine = await ServerEngine.CreateAsync(new Store(), options, world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        var session = (await engine.InspectAsync()).OnlinePlayers.Single().SessionId;
        Check((await engine.ExecuteAsync(new OpenChest(session, "starter"))).Kind == ResultKind.Applied, "open chest");
        CheckChest(await lan.Expect(1, 6, -2), 2);
        await engine.ExecuteAsync(new RequestResync(session, 0));
        CheckChest(await lan.Expect(1, 6, -2), 2);
        await lan.Expect(1, 12, -2);
        await lan.Expect(1, 13, -2);
        await lan.Expect(1, 0, -2);

        await lan.Expect(1, 12, -2);
        await lan.Expect(1, 29, -2);
        await lan.Expect(1, 30, -2);
        await lan.Expect(1, 14, -2);
        lan.Send(1, LobbyProtocol.Barrier("start", 1));
        await lan.Expect(1, 12, -2);
        await lan.Expect(1, 13, -2);
        await lan.Expect(1, 0, -2);
        await FinishAlone(lan);
        CheckChest(await lan.Expect(1, 6, -2), 0);
        await lan.Expect(1, 0, -2);
        Check(await engine.GetOpenChestAsync(session) == null &&
            (await engine.InspectAsync()).World.Calendar.DayId == 2, "lease survived forced night");
        Console.WriteLine("PASS held cabin inventory restored on resync and cleared at forced wake without replacing the parent");

        static void CheckChest(byte[] frame, int size)
        {
            var name = "StardewValley.Inventories.Inventory"u8;
            int index = frame.AsSpan().IndexOf(name);
            Check(index > 0 && BitConverter.ToInt32(frame, index + name.Length) == size &&
                (frame.AsSpan().IndexOf("StardewValley.Tools.Hoe"u8) >= 0) == (size > 0), "private chest length");
        }
    }

    private sealed class InterruptedSave : ISnapshotStore
    {
        public TaskCompletionSource<WorldSnapshot> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Writes;
        public WorldSnapshot? Saved;
        public Task<WorldSnapshot?> LoadAsync() => Task.FromResult(Saved);
        public async Task WriteAsync(Guid id, WorldSnapshot snapshot)
        {
            if (Interlocked.Increment(ref Writes) == 1)
            {
                Started.TrySetResult(snapshot);
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                throw new IOException("simulated overnight storage failure");
            }
            Saved = snapshot;
        }
    }

    internal static Task ReturnToTitleDuringSave() => RetrySettlement(sleep: true, returnToTitle: true);

    private static async Task RetrySettlement(bool sleep, bool returnToTitle = false)
    {
        var store = new InterruptedSave();
        var world = LobbySnapshot.NewFarm(playerCount: 2);
        if (!sleep) world = world with { Calendar = world.Calendar with { TimeOfDay = 2550 } };
        var options = sleep ? new ServerOptions() : new ServerOptions { TimePerTenMinutes = TimeSpan.FromMilliseconds(400) };
        await using var engine = await ServerEngine.CreateAsync(store, options, world);
        await using var lan = new LanFixture(engine);
        await lan.Join(1);
        if (sleep)
        {
            await lan.Join(2);
            await GoToBed(lan, 1);
            await GoToBed(lan, 2);
            int token = await StartVote(lan);
            lan.Send(1, Ready(1, 4, token));
            lan.Send(2, Ready(2, 4, token));
        }
        var draft = await store.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            if (sleep)
            {
                // A blocked disk must not block the connection pump or send
                // a premature completion message to the surviving player.
                if (returnToTitle) lan.Send(2, LobbyProtocol.PeerLeft(2));
                else await lan.Drop(2);
                await lan.Expect(1, 19, 2);
            }
            Check((await engine.InspectAsync()).Phase == WorldPhase.TransitionPending &&
                !(await engine.EventsAsync()).Any(e => e.Payload is DayStarted), "published before save");
        }
        finally { store.Release.TrySetResult(); }
        await Until(async () => (await engine.InspectAsync()).Transition is { Failure: not null });
        Check(store.Writes == 1 && store.Saved == null, "spin retry or partial save");
        if (sleep) Check((await lan.Expect(1, 31)).SequenceEqual(LobbyProtocol.ReadyFinish("sleep")), "vote after retry");
        else
        {
            await lan.Expect(1, 12, -2);
            await lan.Expect(1, 29, -2);
        }
        await lan.Expect(1, 30, -2);
        await lan.Expect(1, 14, -2);
        lan.Send(1, LobbyProtocol.Barrier("start", 1));
        await lan.Expect(1, 12, -2);
        await lan.Expect(1, 13, -2);
        await lan.Expect(1, 0, -2);
        await FinishAlone(lan);
        await lan.Expect(1, 0, -2);
        var events = await engine.EventsAsync();
        Check(store.Writes == 2 && store.Saved?.LastSettlement == draft.LastSettlement &&
            store.Saved!.Calendar.DayId == 2 && events.Count(e => e.Payload is DayTransitionFailed) == 1 &&
            events.Count(e => e.Payload is DaySettlementCompleted) == 1 &&
            events.Count(e => e.Payload is DayTransitionSaveCompleted) == 1 &&
            events.Count(e => e.Payload is DayStarted) == 1, "repeated settlement after write failure");
        Console.WriteLine(returnToTitle ? "PASS return to title during blocked sleep save, retry once and wake survivor" :
            sleep ? "PASS disconnect during blocked sleep save, retry same draft and wake surviving player" :
            "PASS forced boundary retries failed storage without early wake, duplicate settlement or lost session");
    }

    public static async Task FinishAlone(LanFixture lan, long id = 1)
    {
        foreach (string key in Steps.Skip(1))
        {
            lan.Send(id, LobbyProtocol.Barrier(key, id));
            Check((await lan.Expect(id, 14, -2)).SequenceEqual(LobbyProtocol.Barrier(key)), "wrong barrier " + key);
            if (key == "date") await lan.Expect(id, 14);
            if (key == "dishOfTheDay") { await lan.Expect(id, 14); await lan.Expect(id, 14); }
            if (key == "removeItemsFromWorld") await lan.Expect(id, 14);
        }
        Check((await lan.Expect(id, 14)).SequenceEqual(LobbyProtocol.DayFinished()) &&
            (await lan.Expect(id, 14)).SequenceEqual(LobbyProtocol.DaySaved()), "missing confirmation");
        lan.Send(id, SaveFrame(new(77, 1), new(77, 1), id));
        foreach (string key in new[] { "ready_for_save", "wakeup" })
        {
            lan.Send(id, Ready(id, key: key));
            Check((await lan.Expect(id, 31)).SequenceEqual(LobbyProtocol.ReadyAmounts(key, 1, 1)), "wrong survivor count");
            int check = CheckLock(await lan.Expect(id, 31), key);
            lan.Send(id, Ready(id, 4, check, key));
            Check((await lan.Expect(id, 31)).SequenceEqual(LobbyProtocol.ReadyFinish(key)), "missing " + key);
        }
    }
}
