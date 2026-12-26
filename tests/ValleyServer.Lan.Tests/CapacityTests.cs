using System.Net;
using System.Net.Sockets;
using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class CapacityTests
{
    public static async Task Run()
    {
        foreach (int count in Enumerable.Range(1, 8))
        {
            var world = LobbySnapshot.NewFarm(playerCount: count);
            await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
            var session = Guid.NewGuid();
            await engine.ExecuteAsync(new OpenSession(session));
            await engine.ExecuteAsync(new ReservePlayer(session, 1, 0));
            var entry = await engine.GetEntryMapsAsync(session, 1) ?? throw new Exception("missing entry");
            Check(entry.State.PlayerLimit == count && entry.Members.Length == count, $"wrong capacity for {count}");
            Check(LobbyProtocol.VisibleBeds(entry).SequenceEqual(world.Players.Select(p => p.BedPosition!.Value)),
                $"not all {count} beds are usable");
            Check(world.Players.Select(p => p.ResumePosition).Distinct().Count() == count, "overlapping landing");
            var mattresses = LobbyProtocol.VisibleBeds(entry).SelectMany(FarmScene.BedTiles).ToHashSet();
            foreach (var player in world.Players)
            {
                var spot = player.BedPosition!.Value;
                Check(new[] { spot.X - 2, spot.X + 1 }.Any(x =>
                    x is >= 1 and <= 10 && !mattresses.Contains(new(x, spot.Y))),
                    $"no free bedside tile for player {player.Id} on {count}-slot farm");
            }
            var reserved = FarmScene.Reserved(entry).Where(t => t.Location == "Cabin").Select(t => t.Tile).ToHashSet();
            Check(mattresses.Count == 6 * count && reserved.IsSupersetOf(mattresses) && reserved.Contains(FarmScene.Landing),
                "bed footprint or exit not reserved");
            if (count > 4)
            {
                var walkway = Enumerable.Range(5, 7).Select(y => new Position(3, y))
                    .Concat(Enumerable.Range(3, 6).Select(x => new Position(x, 7)))
                    .Concat(Enumerable.Range(5, 5).Select(y => new Position(8, y))).ToHashSet();
                Check(reserved.IsSupersetOf(walkway) && !mattresses.Overlaps(walkway),
                    "no clear path from the door to each row of beds");
            }
        }
        foreach (int count in new[] { 0, 9 })
        {
            try { LobbySnapshot.NewFarm(playerCount: count); throw new Exception("unsupported player count"); }
            catch (ArgumentOutOfRangeException) { }
        }
        Console.WriteLine("PASS actual capacity and all bed footprints for one to eight players");
        foreach (int count in new[] { 4, 8 }) await FullFarm(count);
        await ReturnToTitle();
        await OvernightTests.ReturnToTitleDuringSave();
        await LostClaimNotice();
        await OvernightTests.FullRoster(8);
    }

    private static async Task ReturnToTitle()
    {
        var world = LobbySnapshot.NewFarm(playerCount: 8);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        for (int id = 1; id <= 8; id++) await lan.Join(id);
        var before = (await engine.InspectAsync()).OnlinePlayers;
        var original = before.Single(p => p.PlayerId == 8);
        var leave = LobbyProtocol.Frame(19, _ => { }, 8);
        // A chat message on the same ordered channel proves the host consumed
        // these invalid departures before we inspect the roster.
        lan.Send(8, LobbyProtocol.Frame(19, _ => { }, 7));
        lan.Send(8, LobbyProtocol.Frame(19, w => w.Write((byte)1), 8));
        lan.Send(8, leave[..^1]);
        lan.Send(8, [.. leave, 0]);
        var chat = LobbyProtocol.Frame(10, w => { w.Write(1L); w.Write((short)0); w.Write("still here"); }, 8);
        lan.Send(8, chat);
        Check((await lan.Expect(1, 10, 8, skipOthers: true)).SequenceEqual(chat), "lost session after invalid leave");
        Check((await engine.InspectAsync()).OnlinePlayers.Length == 8, "invalid leave freed a role");

        // Vanilla sends an empty type 19 frame before tearing down the socket.
        // Do not send a transport disconnect until all seven peers saw the exit.
        lan.Send(8, leave);
        await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Length == 7);
        for (int id = 1; id <= 7; id++)
            Check((await lan.Expect(id, 19, 8, skipOthers: true)).SequenceEqual(leave), "missing peer departure");
        await lan.Drop(8);
        await lan.Join(8);
        var after = (await engine.InspectAsync()).OnlinePlayers;
        Check(after.Length == 8 && !after.Any(p => p.SessionId == original.SessionId) &&
            before.Where(p => p.PlayerId != 8).All(p => after.Any(a => a.SessionId == p.SessionId)),
            "rejoin replaced the wrong session");
        Check((await engine.EventsAsync()).Count(e => e.Payload is PlayerLeft) == 1,
            "duplicate departure on transport close");
        Console.WriteLine("PASS vanilla return to title releases only its own slot before transport disconnect");
    }

    private static async Task LostClaimNotice()
    {
        // Both clients have a valid offer for slot eight. Drop the first
        // refusal on the losing client's private loopback path.
        const string reason = "Invalid or unavailable farmhand";
        var bytes = System.Text.Encoding.UTF8.GetBytes(reason);
        var world = LobbySnapshot.NewFarm(playerCount: 8);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await using var lan = new LanFixture(engine);
        for (int i = 1; i < 8; i++) await lan.Join(i);

        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var stop = new CancellationTokenSource();
        int notices = 0;
        var pipe = Relay();
        var late = Client();
        try
        {
            var roster = await Connect(late, ((IPEndPoint)relay.Client.LocalEndPoint!).Port);
            Check(roster[25] == 1, "expected only the final role");
            await lan.Join(8);
            var winner = (await engine.InspectAsync()).OnlinePlayers.Single(p => p.PlayerId == 8);
            var p = world.Players[7];
            var claim = late.CreateMessage();
            claim.Write(SelectionTests.Request(new(p.Id, p.Name, p.HomeLocationId, p.Facing,
                Resume: LobbySnapshot.Resume(p.ResumeLocationId, p.ResumePosition, world.Calendar))));
            late.SendMessage(claim, NetDeliveryMethod.ReliableOrdered);
            var refusal = await Receive(late, NetIncomingMessageType.StatusChanged);
            Check(refusal.ReadByte() == (byte)NetConnectionStatus.Disconnected && refusal.ReadString() == reason,
                "missing explicit refusal after dropping first notice");
            var online = (await engine.InspectAsync()).OnlinePlayers;
            Check(Volatile.Read(ref notices) == 2 && online.Length == 8 &&
                online.Single(x => x.PlayerId == 8).SessionId == winner.SessionId, "winner displaced or missing refusal");
        }
        finally
        {
            late.Shutdown("done");
            stop.Cancel();
            try { await pipe; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Console.WriteLine("PASS stale eighth-slot claim refused despite losing first UDP notice, winner remains online");

        async Task Relay()
        {
            var host = new IPEndPoint(IPAddress.Loopback, lan.Port);
            IPEndPoint? client = null;
            while (true)
            {
                var packet = await relay.ReceiveAsync(stop.Token);
                if (packet.RemoteEndPoint.Equals(host))
                {
                    if (client == null) continue;
                    if (packet.Buffer.AsSpan().EndsWith(bytes) &&
                        Interlocked.Increment(ref notices) == 1) continue;
                    await relay.SendAsync(packet.Buffer, client, stop.Token);
                }
                else
                {
                    client ??= packet.RemoteEndPoint;
                    if (client.Equals(packet.RemoteEndPoint)) await relay.SendAsync(packet.Buffer, host, stop.Token);
                }
            }
        }
    }

    private static async Task FullFarm(int count)
    {
        var world = LobbySnapshot.NewFarm(playerCount: count);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
        await FillAndRejoin(engine, count);
    }

    public static async Task Ninth()
    {
        var root = Directory.CreateTempSubdirectory("LAN ninth ");
        try
        {
            var store = new FileSnapshotStore(root.FullName);
            Guid worldId;
            await using (var engine = await NinthHost.OpenAsync(store, null))
            {
                var world = (await engine.InspectAsync()).World;
                worldId = world.WorldId;
                InitialWorld.Validate(world);
                Check(engine.PlayerLimit == 9 && world.Players.Length == 9 &&
                    world.Players.Select(p => p.ResumePosition).Distinct().Count() == 9, "nine distinct spawns");
                await FillAndRejoin(engine, 9);
                await engine.ShutdownAsync();
            }
            await Refuse(null);
            await Refuse(Guid.NewGuid());
            try
            {
                await using var normal = await LobbySnapshot.OpenAsync(store, LobbySnapshot.NewFarm());
                throw new Exception("production host accepted the probe save");
            }
            catch (InvalidDataException) { }
            await using (var reopened = await NinthHost.OpenAsync(store, worldId))
                Check(reopened.PlayerLimit == 9 && (await reopened.InspectAsync()).World.WorldId == worldId,
                    "ninth slot missing on resume");
            await using (var replay = await NinthHost.OpenAsync(store, worldId))
                await SingleVisitor(replay, root.FullName);
            var ordinary = LobbySnapshot.NewFarm(playerCount: 8);
            await store.WriteAsync(Guid.NewGuid(), ordinary);
            await Refuse(ordinary.WorldId);
            Console.WriteLine("PASS ninth probe restart, world identity and stable capacity guards");

            async Task Refuse(Guid? expected)
            {
                try
                {
                    await using var unexpected = await NinthHost.OpenAsync(store, expected);
                    throw new Exception("probe accepted an unrelated or existing farm");
                }
                catch (InvalidDataException) { }
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task SingleVisitor(ServerEngine engine, string path)
    {
        using var stop = new CancellationTokenSource();
        var lobby = new LobbyServer(engine, 0);
        var host = NinthHost.HoldEightAsync(engine, lobby, LanBinding.Local, path, stop.Token);
        try
        {
            await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Length == 8);
            var residents = (await engine.InspectAsync()).OnlinePlayers.Select(p => p.SessionId).ToHashSet();
            await using var visitor = new LanFixture(engine, lobby);
            for (int i = 0; i < 2; i++)
            {
                await visitor.Join(9);
                for (int id = 1; id < 9; id++) await visitor.Expect(9, 2, id);
                await visitor.Drop(9);
                Check(residents.SetEquals((await engine.InspectAsync()).OnlinePlayers.Select(p => p.SessionId)),
                    "observer displaced by ninth visit");
            }
        }
        finally { stop.Cancel(); await host; }
        Check((await engine.InspectAsync()).OnlinePlayers.IsEmpty, "observer left a slot occupied");
        Console.WriteLine("PASS eight UDP observers held their sessions across two independent ninth visits");

        using var early = new CancellationTokenSource();
        var restart = NinthHost.HoldEightAsync(engine, new LobbyServer(engine, 0), LanBinding.Local, path, early.Token);
        try { await Until(async () => (await engine.InspectAsync()).OnlinePlayers.Length > 0); }
        finally { early.Cancel(); await restart; }
        Check((await engine.InspectAsync()).OnlinePlayers.IsEmpty, "observer leaked after cancelling setup");
        await engine.ShutdownAsync();
        Console.WriteLine("PASS shutdown during observer setup drains clients and saves");
    }

    private static async Task FillAndRejoin(ServerEngine engine, int count)
    {
        await using var lan = new LanFixture(engine);
        for (long id = 1; id <= count; id++) await lan.Join(id);
        var before = await engine.InspectAsync();
        Check(before.OnlinePlayers.Length == count, "roster not full");
        var extra = Client();
        try
        {
            extra.Start();
            extra.Connect(new IPEndPoint(IPAddress.Loopback, lan.Port));
            bool denied = false;
            await Until(() =>
            {
                while (extra.ReadMessage(out var msg))
                {
                    Check(msg.MessageType != NetIncomingMessageType.Data, "extra player received a roster");
                    if (msg.MessageType == NetIncomingMessageType.StatusChanged &&
                        (NetConnectionStatus)msg.ReadByte() == NetConnectionStatus.Disconnected)
                        denied = msg.ReadString().Contains("Farm is full", StringComparison.Ordinal);
                    extra.Recycle(msg);
                }
                return Task.FromResult(denied && extra.ConnectionStatus == NetConnectionStatus.Disconnected);
            });
            var after = await engine.InspectAsync();
            Check(after.OnlinePlayers.Select(p => p.SessionId).ToHashSet()
                .SetEquals(before.OnlinePlayers.Select(p => p.SessionId)), "capacity refusal displaced a player");
        }
        finally { extra.Shutdown("done"); }
        await lan.Drop(count);
        for (int i = 1; i < count; i++) await lan.Expect(i, 19, count, skipOthers: true);
        await lan.Join(count);
        Check((await engine.InspectAsync()).OnlinePlayers.Length == count, "rejoin after full lobby");
        Console.WriteLine($"PASS {count}/{count} active players, extra connection denied and released slot reclaimed");
    }
}
