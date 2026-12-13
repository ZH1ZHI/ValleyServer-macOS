using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Lidgren.Network;
using ValleyServer.Standalone;
using static PersistenceTests;
using static TestClients;

// Explicit opt-in. Never attach to a running host or use an existing save.
// Kill only children created below, including the deliberately interrupted one.
internal static class StabilityTests
{
    private static Process Start(string directory, int port)
    {
        var exe = Environment.GetEnvironmentVariable("VALLEY_SERVER_EXECUTABLE");
        if (string.IsNullOrEmpty(exe) || !Path.IsPathFullyQualified(exe))
            throw new ArgumentException("Set VALLEY_SERVER_EXECUTABLE to the absolute path of a published LAN host.");
        return Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = directory,
            ArgumentList = { "--bind", "127.0.0.1", "--port", port.ToString(), "--data", directory,
                "--autosave-seconds", "0", "--status-json" }
        })!;
    }

    private static async Task<JsonElement> Status(Process process, int online, string? location = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (await process.StandardOutput.ReadLineAsync(timeout.Token) is string line)
        {
            if (!line.StartsWith("@valley ", StringComparison.Ordinal)) continue;
            var row = JsonSerializer.Deserialize<JsonElement>(line[8..]);
            Check(row.GetProperty("event").GetString() is "ready" or "status", "unexpected host error or exit");
            if (row.GetProperty("online").GetInt32() != online) continue;
            if (location is not null && row.GetProperty("players")[0].GetProperty("location").GetString() != location)
                continue;
            return row;
        }
        throw new IOException("Missing host state");
    }

    private static void Warp(NetClient player, bool toBusStop)
    {
        var message = player.CreateMessage();
        message.Write(toBusStop ? WorldProtocolTests.Warp(1, "BusStop", 12, 24, 36)
                                : WorldProtocolTests.Warp(1, "Farm", 61, 17, 36));
        player.SendMessage(message, NetDeliveryMethod.ReliableOrdered);
    }

    public static async Task Run()
    {
        var directory = Directory.CreateTempSubdirectory("valley-stability-").FullName;
        try { await Exercise(directory); }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task Exercise(string directory)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        socket.Close();
        var store = new FileSnapshotStore(directory);
        async Task<WorldSnapshot> Committed()
        {
            var load = await store.LoadWithMetadataAsync();
            Check(!load.Recovered, "current generation failed validation");
            return load.World ?? throw new IOException("no checkpoint");
        }
        using var host = Start(directory, port);
        WorldSnapshot last;
        NetClient? player = null;
        try
        {
            await Status(host, 0);
            last = await Committed();
            // Wait for both the live occupancy change and a durable save on every departure.
            for (int round = 1; round <= 30; round++)
            {
                bool toBusStop = round % 2 != 0;
                string target = toBusStop ? "BusStop" : "Farm";
                player = await Join(port, last);
                Warp(player, toBusStop);
                await Status(host, 1, target);
                player.Disconnect("cycle complete");
                await Status(host, 0);
                player.Shutdown("done");
                player = null;
                await Until(async () => (await Committed()).Revision > last.Revision);
                var next = await Committed();
                Check(next.WorldId == last.WorldId && next.Players[0].ResumeLocationId == target &&
                    next.Players[0].ResumePosition == (toBusStop ? new Position(12, 24.25) : new Position(61, 17.25)),
                    $"incorrect saved position on cycle {round}");
                last = next;
                if (round % 10 == 0) Console.WriteLine($"Confirmed departures and saves: {round}");
            }
            Console.WriteLine("PASS 30 joins, warps, departures and verified checkpoints");
            player = await Join(port, last);
            Warp(player, true);
            var dirty = await Status(host, 1, "BusStop");
            Check(dirty.GetProperty("revision").GetInt64() > last.Revision &&
                dirty.GetProperty("savedRevision").GetInt64() == last.Revision, "expected uncommitted progress");
            Check(!host.HasExited, "unexpected early exit");
            host.Kill();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check(host.ExitCode != 0, "expected abrupt exit");
        }
        finally
        {
            player?.Shutdown("host interrupted");
            await StopTestServer(host);
        }

        using var restarted = Start(directory, port);
        NetClient? returning = null;
        try
        {
            var ready = await Status(restarted, 0);
            var recovered = await Committed();
            Check(ready.GetProperty("worldId").GetGuid() == last.WorldId &&
                ready.GetProperty("port").GetInt32() == port &&
                ready.GetProperty("revision").GetInt64() == last.Revision &&
                recovered.WorldId == last.WorldId && recovered.Revision == last.Revision &&
                recovered.Players[0].ResumeLocationId == "Farm" &&
                recovered.Players[0].ResumePosition == last.Players[0].ResumePosition,
                "restart incorrectly restored an uncommitted change or lost a checkpoint");
            returning = await Join(port, recovered);
            await Status(restarted, 1, "Farm");
            Warp(returning, true);
            await Status(restarted, 1, "BusStop");
            returning.Disconnect("after recovery");
            await Status(restarted, 0);
            await Until(async () => (await Committed()).Revision > last.Revision);
            Check((await Committed()).Players[0].ResumeLocationId == "BusStop", "new progress not saved after restart");
            Console.WriteLine("PASS interrupted online host, same port restart, committed position, rejoin and fresh save");
        }
        finally
        {
            returning?.Shutdown("done");
            await StopTestServer(restarted);
        }
    }
}
