using System.Net;
using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class TestClients
{
    public static void Check(bool condition, string detail)
    {
        if (!condition) throw new Exception(detail);
    }

    public static async Task Until(Func<Task<bool>> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!await condition()) await Task.Delay(10, deadline.Token);
    }

    public static async Task<NetIncomingMessage> Receive(NetClient client, NetIncomingMessageType type)
    {
        NetIncomingMessage? result = null;
        await Until(() =>
        {
            while (client.ReadMessage(out var m))
            {
                if (m.MessageType == NetIncomingMessageType.WarningMessage) throw new Exception(m.ReadString());
                if (m.MessageType == type)
                {
                    result = m;
                    break;
                }
                client.Recycle(m);
            }
            return Task.FromResult(result != null);
        });
        return result!;
    }

    // Lidgren 0.3.1 iterates pending handshakes in Heartbeat without locking
    // against Connect. Start the handshake inline on the discovery callback
    // so the fixture never mutates that collection from the test runner.
    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    public static async Task BeginConnect(NetClient client, int port, IPAddress? local = null)
    {
        var endpoint = new IPEndPoint(local ?? IPAddress.Loopback, port);
        if (local != null) client.Configuration.LocalAddress = local;
        client.Configuration.EnableMessageType(NetIncomingMessageType.DiscoveryResponse);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool connecting = false;
        client.RegisterReceivedCallback(_ =>
        {
            if (connecting || !client.ReadMessage(out var message)) return;
            try
            {
                if (message.MessageType == NetIncomingMessageType.WarningMessage) throw new Exception(message.ReadString());
                if (message.MessageType != NetIncomingMessageType.DiscoveryResponse) return;
                Check(endpoint.Equals(message.SenderEndPoint) && message.ReadString() == "1.6.15"
                    && message.ReadString() == "ValleyServer", "wrong discovery response");
                connecting = true; // Connect can synchronously emit a status notification.
                client.Connect(endpoint);
                started.TrySetResult();
            }
            catch (Exception ex) { connecting = true; started.TrySetException(ex); }
            finally { client.Recycle(message); }
        }, new InlineContext());
        client.Start();
        client.DiscoverKnownPeer(endpoint);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(6));
    }

    public static async Task<byte[]> Connect(NetClient client, int port, IPAddress? local = null)
    {
        await BeginConnect(client, port, local);
        var data = await Receive(client, NetIncomingMessageType.Data);
        Check(data.DeliveryMethod == NetDeliveryMethod.ReliableOrdered && client.ConnectionStatus == NetConnectionStatus.Connected,
            "missing reliable connection");
        var bytes = data.ReadBytes(data.LengthBytes);
        client.Recycle(data);
        return bytes;
    }

    private sealed class FixtureClient(NetPeerConfiguration config) : NetClient(config)
    {
        public override NetConnection Connect(IPEndPoint endpoint, NetOutgoingMessage? hail)
        {
            Check(Thread.CurrentThread.Name == Configuration.NetworkThreadName,
                "fixture added a handshake off the Lidgren network thread");
            return base.Connect(endpoint, hail);
        }
    }

    public static NetClient Client() => new FixtureClient(new NetPeerConfiguration("StardewValley") { LocalAddress = IPAddress.Loopback, UseMessageRecycling = false });
}

internal sealed class LanFixture(ServerEngine engine, LobbyServer? runningLobby = null, IPAddress? local = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly LobbyServer server = runningLobby ?? new(engine, 0);
    private readonly Dictionary<long, NetClient> clients = [];
    private Task? run;
    public ServerEngine Engine => engine;
    public int Port => server.Port;

    public async Task Join(long id, Action<long, byte[]>? onPeer = null, int scenes = 1, byte[]? context = null)
    {
        if (runningLobby == null) run ??= server.RunAsync(stop.Token);
        var world = (await engine.InspectAsync()).World;
        var player = world.Players.Single(p => p.Id == id);
        var client = TestClients.Client();
        clients.Add(id, client);
        await TestClients.Connect(client, server.Port, local);
        if (context != null) Send(id, context);
        Send(id, SelectionTests.Request(new(id, player.Name, player.HomeLocationId, player.Facing,
            Resume: LobbySnapshot.Resume(player.ResumeLocationId, player.ResumePosition, world.Calendar))));
        for (int i = 0; i < scenes; i++) await Expect(id, 3);
        await Expect(id, 1);
        var own = await Expect(id, 0);
        TestClients.Check(BitConverter.ToInt64(own, 13) == id, "wrong owner");
        foreach (long other in clients.Keys.Where(n => n != id))
        {
            var frame = await Expect(id, 2, other);
            onPeer?.Invoke(other, frame);
            await Expect(other, 2, id);
        }
    }

    // Long-lived observers still need to consume their incoming queues.
    public void Drain()
    {
        foreach (var client in clients.Values)
        {
            TestClients.Check(client.ConnectionStatus == NetConnectionStatus.Connected, "Lost a test observer");
            while (client.ReadMessage(out var message))
            {
                if (message.MessageType == NetIncomingMessageType.WarningMessage) throw new Exception(message.ReadString());
                client.Recycle(message);
            }
        }
    }

    public async Task Drop(long id)
    {
        if (!clients.Remove(id, out var client)) throw new InvalidOperationException();
        client.Disconnect("interrupted");
        await TestClients.Until(async () => !(await engine.InspectAsync()).OnlinePlayers.Any(p => p.PlayerId == id));
        client.Shutdown("disconnected");
    }

    public void Send(long id, byte[] bytes)
    {
        var client = clients[id];
        var message = client.CreateMessage();
        message.Write(bytes);
        client.SendMessage(message, NetDeliveryMethod.ReliableOrdered);
    }

    public async Task<byte[]> Expect(long id, byte type, long? source = null, bool skipOthers = false)
    {
        var client = clients[id];
        for (int i = 0; i < 64; i++)
        {
            var message = await TestClients.Receive(client, NetIncomingMessageType.Data);
            TestClients.Check(message.DeliveryMethod == NetDeliveryMethod.ReliableOrdered, "unordered delta");
            var data = message.ReadBytes(message.LengthBytes);
            client.Recycle(message);
            long sender = BitConverter.ToInt64(data, 1);
            if (data[0] == type && (source == null || source == sender)) return data;
            if (!skipOthers) throw new Exception($"viewer {id} expected {type}/{source} received {data[0]}/{sender}");
        }
        throw new Exception("expected frame did not arrive");
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        if (run != null) await run;
        foreach (var client in clients.Values) client.Shutdown("fixture complete");
        stop.Dispose();
    }
}
