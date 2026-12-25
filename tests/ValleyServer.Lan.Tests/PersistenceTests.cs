using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lidgren.Network;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class PersistenceTests
{
    private sealed class DelayedStore : ISnapshotStore
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;
        public Task<WorldSnapshot?> LoadAsync() => Task.FromResult<WorldSnapshot?>(null);
        public async Task WriteAsync(Guid id, WorldSnapshot snapshot)
        {
            if (Interlocked.Increment(ref Calls) == 1)
            {
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                throw new IOException("simulated test failure");
            }
        }
    }

    public static async Task Run()
    {
        var storage = new DelayedStore();
        await using (var engine = await ServerEngine.CreateAsync(storage, initialWorld: LobbySnapshot.NewFarm()))
        {
            var saves = new LanCheckpoints(engine, TimeSpan.FromSeconds(60), 0);
            saves.Poll(59_999);
            Check(!saves.Busy, "early checkpoint");
            saves.Poll(60_000);
            await Until(() => Task.FromResult(storage.Calls == 1));
            saves.Request();
            saves.Poll(60_100);
            Check(saves.Busy && storage.Calls == 1 && (await engine.InspectAsync()).Save.Dirty,
                "overlapping checkpoint");
            storage.Release.SetResult();
            await Until(() => { saves.Poll(60_200); return Task.FromResult(!saves.Busy); });
            saves.Poll(65_199);
            Check(!saves.Busy, "checkpoint retry loop");
            saves.Poll(65_200);
            await saves.FinishAsync();
            Check(storage.Calls == 2 && !(await engine.InspectAsync()).Save.Dirty &&
                await engine.CheckpointAsync() == null, "checkpoint not retried or clean world rewritten");
        }
        Console.WriteLine("PASS nonblocking checkpoint, coalescing, delayed retry and clean-world skip");

        string directory = Directory.CreateTempSubdirectory("valley-lan-").FullName;
        try
        {
            var world = LobbySnapshot.NewFarm();
            var original = Guid.NewGuid();
            var old = new FileSnapshotStore(directory);
            await old.WriteAsync(original, world);
            var rotating = new FileSnapshotStore(directory, retainNewGenerations: 2);
            for (int i = 0; i < 5; i++) await rotating.WriteAsync(Guid.NewGuid(), world with { Revision = i + 1 });
            Check(File.Exists(Path.Combine(directory, $"snapshot-{original:N}.json")) &&
                Directory.GetFiles(directory, "snapshot-*.json").Length == 3 &&
                (await old.LoadAsync())!.Revision == 5, "overzealous generation rotation");
            Console.WriteLine("PASS bounded new snapshots preserve previously existing files and latest state");
            await ProcessRecovery(directory, world);
            await RecoverForage(Path.Combine(directory, "forage"), world);
            await ScenePreset(Directory.CreateDirectory(Path.Combine(directory, "scenes")).FullName);
            await ExtendOldWorld(Directory.CreateDirectory(Path.Combine(directory, "legacy")).FullName);
            await LaunchOptions(Directory.CreateDirectory(Path.Combine(directory, "options")).FullName);
            await FarmReportTests.Run(Path.Combine(directory, "reports"));
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task RecoverForage(string data, WorldSnapshot world)
    {
        var store = new FileSnapshotStore(data);
        await store.WriteAsync(Guid.NewGuid(), world);
        await store.WriteAsync(Guid.NewGuid(), world with { Revision = world.Revision + 1 });
        string manifest = Path.Combine(data, "current.json");
        var pointer = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!;
        string FileFor(string generation) => Path.Combine(data, pointer[generation]!["File"]!.GetValue<string>());
        string current = FileFor("Current"), previous = FileFor("Previous");

        // A valid checksum must not hide a site whose reward configuration is invalid.
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(current))!;
        var town = saved["Locations"]!.AsArray().Single(l => l!["Id"]!.GetValue<string>() == "Town")!;
        town["ForageSites"]![0]!["ForagingExperience"] = -1;
        await File.WriteAllTextAsync(current, saved.ToJsonString());
        byte[] invalid = await File.ReadAllBytesAsync(current);
        pointer["Current"]!["Sha256"] = Convert.ToHexString(SHA256.HashData(invalid));
        string original = pointer.ToJsonString();
        await File.WriteAllTextAsync(manifest, original);
        var load = await store.LoadWithMetadataAsync();
        Check(load.Recovered && load.World?.WorldId == world.WorldId && load.World.Revision == world.Revision &&
            load.World.Locations.Single(l => l.Id == "Town").ForageSites.Single().ForagingExperience == 7,
            "invalid forage configuration displaced the previous generation");
        Console.WriteLine("PASS invalid forage reward with a valid checksum recovers the previous world");

        await File.WriteAllTextAsync(previous, "broken");
        using var server = Launch(data, 0, "--new-players", "4");
        try
        {
            await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check(server.ExitCode != 0 && (await server.StandardError.ReadToEndAsync()).Contains("No valid committed snapshot")
                && (await File.ReadAllTextAsync(manifest)) == original && (await File.ReadAllTextAsync(previous)) == "broken"
                && (await File.ReadAllBytesAsync(current)).SequenceEqual(invalid)
                && Directory.GetFiles(data, "snapshot-*.json").Length == 2, "unrecoverable world was overwritten");
        }
        finally { await StopTestServer(server); }
        Console.WriteLine("PASS two damaged generations stop LAN startup without replacing any saved world");
    }

    internal static Process Launch(string data, int seconds, params string[] arguments)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        socket.Close();
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = arguments.Contains("--manager-input"),
            WorkingDirectory = data,
            ArgumentList = { typeof(LobbyServer).Assembly.Location, "--data", data, "--port", port.ToString(),
                "--autosave-seconds", seconds.ToString() }
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info)!;
    }

    internal static async Task<int> Ready(Process server)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (await server.StandardOutput.ReadLineAsync(timeout.Token) is string line)
            if (line.StartsWith("UDP 127.0.0.1:", StringComparison.Ordinal))
                return int.Parse(line.Split(' ')[1].Split(':')[1]);
        throw new Exception(await server.StandardError.ReadToEndAsync());
    }

    internal static async Task<NetClient> Join(int port, WorldSnapshot world, long id = 1)
    {
        var client = Client();
        await Connect(client, port);
        var p = world.Players.Single(p => p.Id == id);
        var request = client.CreateMessage();
        request.Write(SelectionTests.Request(new(p.Id, p.Name, p.HomeLocationId, p.Facing,
            Resume: LobbySnapshot.Resume(p.ResumeLocationId, p.ResumePosition, world.Calendar))));
        client.SendMessage(request, NetDeliveryMethod.ReliableOrdered);
        // A non-farm resume point also preloads its current map after Farm.
        foreach (var type in p.ResumeLocationId is "BusStop" or "SeedShop" ? new[] { 3, 3, 1, 0 } : new[] { 3, 1, 0 })
        {
            var data = await Receive(client, NetIncomingMessageType.Data);
            Check(data.ReadByte() == type, "unexpected join response");
            client.Recycle(data);
        }
        return client;
    }

    internal static async Task StopTestServer(Process server)
    {
        if (!server.HasExited) server.Kill();
        await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task ScenePreset(string directory)
    {
        var store = new FileSnapshotStore(directory);
        using var server = Launch(directory, 0, "--new-scenes", "--new-wallet", "separate", "--new-players", "4");
        try
        {
            await Ready(server);
            var world = (await store.LoadAsync())!;
            Check(world.TeamFlags.GetValueOrDefault(TravelProgress.Practice)?.Value == TravelProgress.Enabled &&
                world.Calendar.DayId == 2 && world.Calendar.TimeOfDay == 1230 && world.Shop.DayId == 2 &&
                world.Players.Length == 4 && world.Players.All(p => p.ResumeLocationId == "Town" &&
                    world.Wallet.Balance(p.Id) == 100) && world.Players.Select(p => p.ResumePosition).Distinct().Count() == 4,
                "scene practice world needs separate purses and four distinct starts outside the store");
        }
        finally { await StopTestServer(server); }
        Console.WriteLine("PASS optional Spring 2 scene world, noon store access, four 100g purses");
    }

    private static async Task ExtendOldWorld(string directory)
    {
        var store = new FileSnapshotStore(directory);
        var world = LobbySnapshot.NewFarm(WalletMode.Separate, 4);
        var original = world.Locations.RemoveAll(l => l.Id is not
            ("Farm" or "Cabin" or "BusStop" or "Backwoods" or "Forest" or "Town" or "Mountain" or "Railroad" or "Beach"));
        world = world with
        {
            Locations = original,
            Entities = world.Entities! with { Resources = world.Entities.Resources.RemoveAll(r =>
                !original.Any(l => l.Id == r.LocationId)) }
        };
        await store.WriteAsync(Guid.NewGuid(), world);
        foreach (var pass in new[] { 0, 1, 2 })
        {
            using var server = Launch(directory, 0, pass == 0 ? [] : ["--extend-maps", "--new-scenes"]);
            try
            {
                await Ready(server);
                var loaded = (await store.LoadAsync())!;
                Check(loaded.WorldId == world.WorldId && loaded.Players.Length == 4 && loaded.Wallet.Mode == WalletMode.Separate &&
                    !loaded.TeamFlags.ContainsKey(TravelProgress.Practice) &&
                    // ForageSites is an ImmutableArray. Compare persisted values including order,
                    // rather than the identities of arrays allocated by the two deserializations.
                    JsonNode.DeepEquals(JsonSerializer.SerializeToNode(world.Locations),
                        JsonSerializer.SerializeToNode(loaded.Locations.Take(world.Locations.Length))) &&
                    loaded.Entities!.Resources.SequenceEqual(world.Entities!.Resources) &&
                    loaded.Locations.Skip(original.Length).All(l => l.ForageSites.IsDefaultOrEmpty) &&
                    loaded.Locations.Length == (pass == 0 ? 9 : ClientMap.Supported.Count) &&
                    loaded.Revision == world.Revision + Math.Min(pass, 1),
                    "map extension must be additive, optional and idempotent");
            }
            finally { await StopTestServer(server); }
        }
        Console.WriteLine("PASS opt-in map extension preserves old farm, four players, locations and separate wallets");
    }

    private static async Task LaunchOptions(string data)
    {
        string[][] invalid =
        [
            ["--bind", "0.0.0.0"], ["--new-players", "9"], ["--new-players", "0"], ["--new-wallet", "unknown"],
            ["--new-players", "--autosave-seconds", "0"], ["--port", "--autosave-seconds", "1"],
            ["--data", "--help"], ["--new-players"]
        ];
        foreach (var args in invalid)
        {
            using var attempt = Launch(data, 0, args);
            try
            {
                await attempt.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(attempt.ExitCode != 0 && !Directory.EnumerateFileSystemEntries(data).Any(),
                    $"invalid options touched data directory: {string.Join(' ', args)}");
            }
            finally { await StopTestServer(attempt); }
        }
        Console.WriteLine("PASS invalid LAN options rejected before data directory writes");

        var store = new FileSnapshotStore(data);
        Guid? worldId = null;
        foreach (bool create in new[] { true, false })
        {
            using var server = Launch(data, 0, "--new-players", create ? "3" : "1",
                "--new-wallet", create ? "separate" : "shared", "--bind", "127.0.0.1");
            try
            {
                await Ready(server);
                var snapshot = (await store.LoadAsync())!;
                worldId ??= snapshot.WorldId;
                Check(snapshot.WorldId == worldId && snapshot.Players.Length == 3 &&
                    snapshot.Wallet.Mode == WalletMode.Separate, "new-world flags changed saved roster or wallet");
            }
            finally { await StopTestServer(server); }
        }
        Console.WriteLine("PASS selected roster and separate wallet survive restart with different new-world options");
    }

    private static async Task ProcessRecovery(string data, WorldSnapshot world)
    {
        var store = new FileSnapshotStore(data);
        using var server = Launch(data, 1);
        NetClient? client = null;
        try
        {
            int port = await Ready(server);
            using var other = Launch(data, 1);
            try
            {
                await other.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(other.ExitCode != 0 && (await other.StandardError.ReadToEndAsync()).Contains(".lan.lock"),
                    "second process opened same world");
            }
            finally { await StopTestServer(other); }
            client = await Join(port, world);
            var warp = client.CreateMessage();
            warp.Write(WorldProtocolTests.Warp(1, "BusStop", 12, 24, 36));
            client.SendMessage(warp, NetDeliveryMethod.ReliableOrdered);
            await Until(async () => (await store.LoadAsync())!.Players.First(p => p.Id == 1).ResumeLocationId == "BusStop");
        }
        finally
        {
            // Child process and test data are unique to this test.
            await StopTestServer(server);
            client?.Shutdown("crash test");
        }
        var saved = (await store.LoadAsync())!;
        Check(saved.WorldId == world.WorldId && saved.Players.First(p => p.Id == 1).ResumePosition == new Position(12, 24.25),
            "checkpoint lost before shutdown");
        Console.WriteLine("PASS exclusive process lock and live checkpoint survive abrupt test process exit");

        using var resumed = Launch(data, 0);
        try
        {
            int port = await Ready(resumed);
            client = await Join(port, saved);
            var warp = client.CreateMessage();
            warp.Write(WorldProtocolTests.Warp(1, "Farm", 61, 17, 36));
            client.SendMessage(warp, NetDeliveryMethod.ReliableOrdered);
            var result = await Receive(client, NetIncomingMessageType.Data);
            Check(result.ReadByte() == 3, "missing active map after restart");
            client.Recycle(result);
            client.Disconnect("last player left");
            await Until(async () => (await store.LoadAsync())!.Players.First(p => p.Id == 1).ResumeLocationId == "Farm");
            if (!OperatingSystem.IsWindows())
            {
                using var signal = Process.Start(new ProcessStartInfo("/bin/kill")
                    { ArgumentList = { "-TERM", resumed.Id.ToString() }, UseShellExecute = false })!;
                await signal.WaitForExitAsync();
                await resumed.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                var output = await resumed.StandardOutput.ReadToEndAsync();
                Check(resumed.ExitCode == 0 && output.Contains("Shutdown saved") && !output.Contains("@valley "),
                    "ungraceful termination");
            }
            Check((await store.LoadAsync())!.Players.First(p => p.Id == 1).ResumePosition == new Position(61, 17.25),
                "last departure not saved");
        }
        finally
        {
            client?.Shutdown("finished");
            await StopTestServer(resumed);
        }
        Console.WriteLine("PASS restart, role restoration, last-player departure and shutdown save");
    }
}
