using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class SmapiJoinTests
{
    private const string Metadata = """
        {"IsHost":false,"Platform":"Mac","GameVersion":"1.6.15","ApiVersion":"4.5.2","Mods":[{"ID":"Example.Overlay","Name":"日历","Version":"1.0.0"}]}
        """;
    private static byte[] Context(long id) => LobbyProtocol.Frame(255, w => w.Write(Metadata), id);

    public static async Task Run()
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), LobbySnapshot.NewFarm(playerCount: 2));
        await using (var lan = new LanFixture(engine))
        {
            await lan.Join(1);
            await lan.Join(2, context: Context(2));
            Check((await engine.InspectAsync()).OnlinePlayers.Length == 2, "mixed lobby");
            lan.Send(2, LobbyProtocol.Frame(254, w => w.Write("{}"), 2));
            var chat = LobbyProtocol.Frame(10, w => { w.Write(1L); w.Write((short)0); w.Write("Hello"); }, 2);
            lan.Send(2, chat);
            Check((await lan.Expect(1, 10, 2)).SequenceEqual(chat), "unexpected relay or chat loss");
            await lan.Drop(2);
            await lan.Expect(1, 19, 2);
            await lan.Join(2, context: SelectionTests.Compress(Context(2)));
            await lan.Drop(1);
            await lan.Expect(2, 19, 1);
            await lan.Join(1);
            Check((await engine.InspectAsync()).OnlinePlayers.Length == 2, "mixed rejoin");
            Console.WriteLine("PASS vanilla and SMAPI handshake, private mod messages, compressed reconnect in both orders");
        }
        await RejectInvalidJoins();
        await EightMixedJoins();
    }

    private static async Task EightMixedJoins()
    {
        var farm = LobbySnapshot.NewFarm(WalletMode.Separate, 8);
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), farm);
        await using var lan = new LanFixture(engine);
        for (long slot = 1; slot <= 8; slot++)
            await lan.Join(slot, context: slot % 2 == 0 ? Context(slot) : null);
        var before = (await engine.InspectAsync()).OnlinePlayers.ToDictionary(p => p.PlayerId, p => p.SessionId);
        Check(before.Count == 8, "mixed roster did not fill");
        await lan.Drop(8);
        for (int slot = 1; slot < 8; slot++) await lan.Expect(slot, 19, 8);
        await lan.Join(8, context: SelectionTests.Compress(Context(8)));
        var after = (await engine.InspectAsync()).OnlinePlayers;
        Check(after.Length == 8 && after.All(p => (before[p.PlayerId] == p.SessionId) == (p.PlayerId != 8)),
            "reclaim of the last mixed slot displaced another player");
        lan.Send(8, LobbyProtocol.Frame(254, w => w.Write("{}"), 8));
        var chat = LobbyProtocol.Frame(10, w => { w.Write(0L); w.Write((short)0); w.Write("Ready"); }, 8);
        lan.Send(8, chat);
        for (int slot = 1; slot < 8; slot++)
            Check((await lan.Expect(slot, 10, 8)).SequenceEqual(chat), $"unexpected message on slot {slot}");
        Console.WriteLine("PASS eight mixed slots, four SMAPI contexts, compressed last-slot rejoin and isolated mod traffic");
    }

    private static async Task RejectInvalidJoins()
    {
        await using var engine = await LobbySnapshot.OpenAsync(new Store(), LobbySnapshot.NewFarm(playerCount: 2));
        var before = await engine.InspectAsync();
        var player = before.World.Players.Single(p => p.Id == 1);
        var selection = SelectionTests.Request(new(1, player.Name, player.HomeLocationId, player.Facing,
            Resume: LobbySnapshot.Resume(player.ResumeLocationId, player.ResumePosition, before.World.Calendar)));
        var server = new LobbyServer(engine, 0);
        using var stop = new CancellationTokenSource();
        var loop = server.RunAsync(stop.Token);
        async Task Reject(params byte[][] packets)
        {
            var client = Client();
            try
            {
                Check((await Connect(client, server.Port))[25] == 2, "lost an available role");
                foreach (var packet in packets)
                {
                    var request = client.CreateMessage();
                    request.Write(packet);
                    client.SendMessage(request, NetDeliveryMethod.ReliableOrdered);
                }
                await Until(() =>
                {
                    while (client.ReadMessage(out var m)) client.Recycle(m);
                    return Task.FromResult(client.ConnectionStatus == NetConnectionStatus.Disconnected);
                });
                var after = await engine.InspectAsync();
                Check(after.OnlinePlayers.IsEmpty && after.World.Revision == before.World.Revision,
                    "context changed the world");
            }
            finally { client.Shutdown("done"); }
        }
        try
        {
            await Reject(Context(1), Context(1), selection);
            await Reject(Context(2), selection);
            await Reject(Context(99), selection);
            await Reject(Context(1)[..^1], selection);
            await Reject(LobbyProtocol.Frame(255, w => w.Write("{"), 1), selection);
            await Reject(LobbyProtocol.Frame(255, w => w.Write("""{"ApiVersion":"\uD800"}"""), 1), selection);
            await Reject(LobbyProtocol.Frame(255, w => w.Write("{}"), 1), selection);
            await Reject(LobbyProtocol.Frame(255, w => w.Write(new byte[] { 1, 0xff }), 1), selection);
            await Reject(LobbyProtocol.Frame(255, w => { w.Write(Metadata); w.Write(1); }, 1), selection);
            await Reject(LobbyProtocol.Frame(254, w => w.Write("{}"), 1), selection);
            selection[^1] ^= 1;
            await Reject(Context(1), selection);
            Check(!(await engine.EventsAsync()).Any(e => e.Payload is PlayerJoinReserved), "context reserved a player");
            Console.WriteLine("PASS invalid, repeated and mismatched contexts cannot reserve or replace a role");
        }
        finally { stop.Cancel(); await loop; }
    }
}
