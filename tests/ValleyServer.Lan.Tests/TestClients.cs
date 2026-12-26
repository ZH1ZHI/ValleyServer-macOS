using System.Diagnostics;
using System.Net;
using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;

internal static class TestClients
{
    // A self-contained test bundle can exercise the exact executable in the
    // release archive on a machine with neither the game nor a .NET SDK.
    internal static ProcessStartInfo HostCommand(params string[] arguments)
    {
        string? app = Environment.GetEnvironmentVariable("VALLEY_SERVER_EXECUTABLE");
        bool published = !string.IsNullOrEmpty(app);
        if (published && (!Path.IsPathFullyQualified(app!) || !File.Exists(app)))
            throw new ArgumentException("VALLEY_SERVER_EXECUTABLE must name an existing absolute path.");
        var info = new ProcessStartInfo(published ? app! : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (!published) info.ArgumentList.Add(typeof(LobbyServer).Assembly.Location);
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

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

    public static async Task<byte[]> Connect(NetClient client, int port)
    {
        var endpoint = new IPEndPoint(IPAddress.Loopback, port);
        client.Configuration.EnableMessageType(NetIncomingMessageType.DiscoveryResponse);
        client.Start();
        client.DiscoverKnownPeer(endpoint);
        var discovery = await Receive(client, NetIncomingMessageType.DiscoveryResponse);
        Check(discovery.SenderEndPoint!.Equals(endpoint) && discovery.ReadString() == "1.6.15"
            && discovery.ReadString() == "ValleyServer", "wrong discovery response");
        client.Recycle(discovery);
        client.Connect(endpoint);
        var data = await Receive(client, NetIncomingMessageType.Data);
        Check(data.DeliveryMethod == NetDeliveryMethod.ReliableOrdered && client.ConnectionStatus == NetConnectionStatus.Connected,
            "missing reliable connection");
        var bytes = data.ReadBytes(data.LengthBytes);
        client.Recycle(data);
        return bytes;
    }

    public static NetClient Client() => new(new NetPeerConfiguration("StardewValley") { LocalAddress = IPAddress.Loopback, UseMessageRecycling = false });
}

internal sealed class LanFixture(ServerEngine engine) : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly LobbyServer server = new(engine, 0);
    private readonly Dictionary<long, NetClient> clients = [];
    private Task? run;
    public ServerEngine Engine => engine;
    public int Port => server.Port;

    public async Task Join(long id, Action<long, byte[]>? onPeer = null, int scenes = 1, byte[]? context = null)
    {
        run ??= server.RunAsync(stop.Token);
        var world = (await engine.InspectAsync()).World;
        var player = world.Players.Single(p => p.Id == id);
        var client = TestClients.Client();
        clients.Add(id, client);
        await TestClients.Connect(client, server.Port);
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
