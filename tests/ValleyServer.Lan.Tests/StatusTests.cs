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
            await StartupError(root, 2, "--new-players", "9", "--status-json");
            using (LanDataDirectory.Acquire(root))
                await StartupError(root, 1, "--status-json");
            Console.WriteLine("PASS managed CLI and directory errors never report listening or saved");

            var store = new FileSnapshotStore(root);
            var world = LobbySnapshot.NewFarm(WalletMode.Separate, 3);
            // Distinct balances, non-first join and different weather in town expose
            // projections that use list position, a placeholder, or the wrong region.
            var farm = world.Conditions.Regions[WeatherRegion.Farm];
            var town = world.Conditions.Regions[WeatherRegion.Town];
            world = world with
            {
                Players = world.Players.SetItem(1, world.Players[1] with { Name = "小雨 & Bee" }),
                Wallet = world.Wallet with { Gold = world.Wallet.Gold.Add(1, 49).Add(2, 765) },
                Conditions = world.Conditions with
                {
                    Regions = world.Conditions.Regions
                        .SetItem(WeatherRegion.Farm, new(farm.Today with { Kind = WeatherKind.Rain },
                            farm.Forecast with { Kind = WeatherKind.Wind }))
                        .SetItem(WeatherRegion.Town, new(town.Today with { Kind = WeatherKind.Sunny },
                            town.Forecast with { Kind = WeatherKind.Sunny })),
                    Luck = world.Conditions.Luck with { Value = -0.032m }
                }
            };
            await store.WriteAsync(Guid.NewGuid(), world);
            using var server = Launch(root, 0, "--status-json", "--manager-input", "--new-scenes", "--new-players", "1");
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
                CheckOverview(ready, null);
                Console.WriteLine("PASS farm forecast, signed luck and individual offline balances from the saved world");
                client = await Join(port, world, 2);
                Task WaitForLocation(string location) => Until(async () =>
                {
                    var status = await Next(server);
                    Check(status.GetProperty("event").GetString() == "status" &&
                        status.GetProperty("worldId").GetGuid() == world.WorldId, "stale or missing heartbeat");
                    if (status.GetProperty("online").GetInt32() != 1 ||
                        status.GetProperty("players")[1].GetProperty("location").GetString() != location) return false;
                    CheckOverview(status, location);
                    return true;
                });
                await WaitForLocation("Farm");
                var warp = client.CreateMessage();
                warp.Write(WorldProtocolTests.Warp(2, "BusStop", 12, 24, 36));
                client.SendMessage(warp, NetDeliveryMethod.ReliableOrdered);
                await WaitForLocation("BusStop");
                Console.WriteLine("PASS status stream tracks the second player joining and moving between maps");
                var request = Guid.NewGuid();
                await server.StandardInput.WriteLineAsync($"save {request:D}");
                JsonElement manual;
                do { manual = await Next(server); } while (manual.GetProperty("event").GetString() == "status");
                var current = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(root, "current.json")));
                Check(manual.GetProperty("event").GetString() == "manualSaved" &&
                    manual.GetProperty("requestId").GetGuid() == request &&
                    manual.GetProperty("revision").GetInt64() == (await store.LoadAsync())!.Revision &&
                    current.GetProperty("Current").GetProperty("File").GetString() == $"snapshot-{manual.GetProperty("saveId").GetGuid():N}.json",
                    "manual receipt must match the committed snapshot");
                await WaitForLocation("BusStop");
                Console.WriteLine("PASS manual save commits while a player stays online and does not stop the host");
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

    private static void CheckOverview(JsonElement message, string? secondPlayerLocation)
    {
        Check(message.GetProperty("weather").GetString() == "rain" &&
            message.GetProperty("forecast").GetString() == "wind" &&
            message.GetProperty("luck").GetDecimal() == -0.032m &&
            message.GetProperty("sharedGold").ValueKind == JsonValueKind.Null,
            "invalid farm weather, forecast, luck or wallet scope");
        var players = message.GetProperty("players");
        Check(players.GetArrayLength() == 3, "snapshot omitted offline slots");
        long[] balances = [49, 765, 0];
        for (int index = 0; index < balances.Length; index++)
        {
            var slot = players[index];
            string? location = index == 1 ? secondPlayerLocation : null;
            Check(slot.GetProperty("slot").GetInt32() == index + 1 &&
                slot.GetProperty("online").GetBoolean() == (location is not null) &&
                slot.GetProperty("location").GetString() == location &&
                slot.GetProperty("gold").GetInt64() == balances[index] &&
                !slot.TryGetProperty("sessionId", out _),
                "incorrect slot order, live location, scoped balance or identity");
        }
        Check(players[1].GetProperty("name").GetString() == "小雨 & Bee", "incorrect saved player name");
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
        using var server = Launch(data, 0, "--status-json", "--manager-input", "--new-scenes");
        try
        {
            var ready = await Next(server);
            Check(ready.GetProperty("practice").GetBoolean() && ready.GetProperty("day").GetInt32() == 2 &&
                ready.GetProperty("time").GetInt32() == 1230 && ready.GetProperty("wallet").GetString() == "shared",
                "missing practice preset");
            Check(ready.GetProperty("sharedGold").GetInt64() == 100 &&
                ready.GetProperty("maxPlayers").GetInt32() == 4 && ready.GetProperty("players").GetArrayLength() == 4 &&
                ready.GetProperty("players").EnumerateArray().All(p => p.GetProperty("gold").ValueKind == JsonValueKind.Null),
                "team balance must appear once, never as individual gold");
            Console.WriteLine("PASS shared practice wallet reported once for four default slots");
            // Invalidate only this throwaway world's manifest before the final save.
            await File.WriteAllTextAsync(Path.Combine(data, "current.json"), "broken");
            var request = Guid.NewGuid();
            await server.StandardInput.WriteLineAsync($"save {request:D}");
            JsonElement failed;
            do { failed = await Next(server); } while (failed.GetProperty("event").GetString() == "status");
            Check(failed.GetProperty("event").GetString() == "manualFailed" &&
                failed.GetProperty("requestId").GetGuid() == request && !server.HasExited, "lost manual save failure");
            Console.WriteLine("PASS manual failure is correlated and keeps serving");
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
