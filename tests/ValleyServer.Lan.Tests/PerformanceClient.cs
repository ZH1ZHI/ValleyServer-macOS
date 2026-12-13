using System.Diagnostics;
using Lidgren.Network;
using ValleyServer.Standalone;
using static TestClients;

// Opt-in load on a scratch world only. Discovery and play stay on loopback.
// Not part of the timed application processes. No game installation required.
internal static class PerformanceClient
{
    public static async Task Run(string[] args)
    {
        if (args.Length != 4 || !int.TryParse(args[1], out int port) || port is < 1 or > 65535 ||
            !int.TryParse(args[3], out int seconds) || seconds is < 1 or > 3600)
            throw new ArgumentException("Usage: --perf-local PORT TEST_DIRECTORY SECONDS");
        var directory = Path.GetFullPath(args[2]);
        var load = await new FileSnapshotStore(directory).LoadWithMetadataAsync();
        var world = load.World ?? throw new InvalidDataException("No benchmark world.");
        Check(!load.Recovered && File.Exists(Path.Combine(directory, ".valley-benchmark")) &&
            world.Players.Length == 2 && world.Calendar.DayId == 1, "Use a disposable two-slot test world.");
        var client = await PersistenceTests.Join(port, world);
        try
        {
            var clock = Stopwatch.StartNew();
            int packets = 0;
            Console.WriteLine("READY player 1");
            while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
            {
                Check(client.ConnectionStatus == NetConnectionStatus.Connected, "Player disconnected during the sample.");
                while (client.ReadMessage(out var message))
                {
                    if (message.MessageType == NetIncomingMessageType.Data) packets++;
                    client.Recycle(message);
                }
                await Task.Delay(25);
            }
            Check(packets > 0 && client.ConnectionStatus == NetConnectionStatus.Connected, "No ongoing world updates.");
            Console.WriteLine($"PASS connected for {seconds}s, received {packets} data messages");
        }
        finally
        {
            client.Disconnect("end of benchmark");
            await Task.Delay(300);
            client.Shutdown("done");
        }
    }
}
