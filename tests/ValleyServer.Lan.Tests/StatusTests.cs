using System.Diagnostics;
using System.Text.Json;
using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static PersistenceTests;
using static TestClients;

internal static class StatusTests
{
    private const string Prefix = "@valley ";

    public static async Task Run()
    {
        string root = Directory.CreateTempSubdirectory("valley status 农场 ").FullName;
        try
        {
            await StartupError(root, 2, "--port", "0", "--status-json");
            using (LanDataDirectory.Acquire(root))
                await StartupError(root, 1, "--status-json");
            Console.WriteLine("PASS managed CLI and directory errors never report listening or saved");

            var store = new FileSnapshotStore(root);
            var world = LobbySnapshot.NewFarm(WalletMode.Separate, 3);
            await store.WriteAsync(Guid.NewGuid(), world);
            using var server = Launch(root, 0, "--status-json", "--new-scenes", "--new-players", "1");
            NetClient? client = null;
            try
            {
                int port = await Ready(server);
                var ready = await Next(server);
                Check(ready.GetProperty("event").GetString() == "ready" &&
                    ready.GetProperty("bind").GetString() == "127.0.0.1" && ready.GetProperty("port").GetInt32() == port &&
                    ready.GetProperty("data").GetString() == root && ready.GetProperty("worldId").GetGuid() == world.WorldId &&
                    ready.GetProperty("wallet").GetString() == "separate" && ready.GetProperty("maxPlayers").GetInt32() == 3 &&
                    ready.GetProperty("online").GetInt32() == 0 && ready.GetProperty("phase").GetString() == "running" &&
                    !ready.GetProperty("saving").GetBoolean() && !ready.GetProperty("practice").GetBoolean() &&
                    ready.GetProperty("savedRevision").GetInt64() == world.Revision &&
                    ready.GetProperty("revision").GetInt64() == world.Revision &&
                    ready.GetProperty("year").GetInt32() == 1 && ready.GetProperty("season").GetInt32() == 0 &&
                    ready.GetProperty("day").GetInt32() == 1 && ready.GetProperty("time").GetInt32() == 600,
                    "ready must describe the actual loaded world, not new-world flags");
                client = await Join(port, world);
                await Until(async () =>
                {
                    var status = await Next(server);
                    Check(status.GetProperty("event").GetString() == "status" &&
                        status.GetProperty("worldId").GetGuid() == world.WorldId, "stale or missing heartbeat");
                    return status.GetProperty("online").GetInt32() == 1;
                });
                Console.WriteLine("PASS status stream describes restored farm and player joining the bound endpoint");
                if (!OperatingSystem.IsWindows())
                {
                    await Terminate(server);
                    var saved = await NextTerminal(server);
                    var manifest = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(root, "current.json")));
                    Check(server.ExitCode == 0 && saved.GetProperty("event").GetString() == "saved" &&
                        saved.GetProperty("revision").GetInt64() == (await store.LoadAsync())!.Revision &&
                        manifest.GetProperty("Current").GetProperty("File").GetString() == $"snapshot-{saved.GetProperty("saveId").GetGuid():N}.json",
                        "terminal receipt does not match committed generation");
                    Console.WriteLine("PASS managed shutdown confirms the exact committed snapshot");
                }
            }
            finally
            {
                client?.Shutdown("status test");
                await StopTestServer(server);
            }
            if (!OperatingSystem.IsWindows())
                await FailedSave(Directory.CreateDirectory(Path.Combine(root, "failed-save")).FullName);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task StartupError(string data, int expectedExit, params string[] args)
    {
        using var server = Launch(data, 0, args);
        try
        {
            await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var error = await Next(server);
            Check(server.ExitCode == expectedExit && error.GetProperty("event").GetString() == "error" &&
                !string.IsNullOrEmpty(error.GetProperty("message").GetString()) &&
                !(await server.StandardOutput.ReadToEndAsync()).Contains(Prefix), "invalid startup reported success");
        }
        finally { await StopTestServer(server); }
    }

    private static async Task FailedSave(string data)
    {
        using var server = Launch(data, 0, "--status-json", "--new-scenes");
        try
        {
            var ready = await Next(server);
            Check(ready.GetProperty("practice").GetBoolean() && ready.GetProperty("day").GetInt32() == 2 &&
                ready.GetProperty("time").GetInt32() == 1230 && ready.GetProperty("wallet").GetString() == "shared",
                "missing practice preset");
            // Invalidate only this throwaway world's manifest before the final save.
            await File.WriteAllTextAsync(Path.Combine(data, "current.json"), "broken");
            await Terminate(server);
            var error = await NextTerminal(server);
            Check(server.ExitCode != 0 && error.GetProperty("event").GetString() == "error", "lost save reported success");
            Console.WriteLine("PASS failed shutdown does not emit a save receipt");
        }
        finally { await StopTestServer(server); }
    }

    private static async Task Terminate(Process server)
    {
        using var signal = Process.Start(new ProcessStartInfo("/bin/kill")
            { ArgumentList = { "-TERM", server.Id.ToString() }, UseShellExecute = false })!;
        await signal.WaitForExitAsync();
        await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static async Task<JsonElement> NextTerminal(Process server)
    {
        JsonElement item;
        do { item = await Next(server); } while (item.GetProperty("event").GetString() == "status");
        Check(!(await server.StandardOutput.ReadToEndAsync()).Contains(Prefix), "event after final message");
        return item;
    }

    private static async Task<JsonElement> Next(Process server)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (await server.StandardOutput.ReadLineAsync(timeout.Token) is string line)
        {
            if (!line.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            var item = JsonSerializer.Deserialize<JsonElement>(line[Prefix.Length..]);
            Check(item.GetProperty("v").GetInt32() == 1, "unexpected status schema");
            return item;
        }
        throw new Exception("No managed status event. " + await server.StandardError.ReadToEndAsync());
    }
}
