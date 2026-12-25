using System.Net;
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
            Check(FarmScene.Reserved(entry).Count(x => x.Location == "Cabin") == 6 * count + 1,
                "bed footprint or exit not reserved");
        }
        foreach (int count in new[] { 0, 9 })
        {
            try { LobbySnapshot.NewFarm(playerCount: count); throw new Exception("unsupported player count"); }
            catch (ArgumentOutOfRangeException) { }
        }
        Console.WriteLine("PASS actual capacity and all bed footprints for one to eight players");
        foreach (int count in new[] { 4, 8 }) await FullFarm(count);
        await OvernightTests.FullRoster(8);
    }

    private static async Task FullFarm(int count)
    {
        var world = LobbySnapshot.NewFarm(playerCount: count);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), world);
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
