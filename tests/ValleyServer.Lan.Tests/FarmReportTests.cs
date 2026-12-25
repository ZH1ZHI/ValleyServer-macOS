using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class FarmReportTests
{
    private static async Task<string> RunCommand(string path, int status, params string[] more)
    {
        var command = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { typeof(LobbyServer).Assembly.Location, "--farm-report", "--data", path }
        };
        foreach (var arg in more) command.ArgumentList.Add(arg);
        using var process = Process.Start(command)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            string text = await output;
            Check(process.ExitCode == status && (status == 0 || text.Length == 0), await error);
            return text;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    public static async Task Run(string data)
    {
        await RunCommand(data, 1);
        await RunCommand(data, 2, "--extend-maps");
        await RunCommand(data, 2, "--new-scenes");
        Check(!Directory.Exists(data), "report created a world");

        var world = LobbySnapshot.NewFarm(playerCount: 2);
        world = world with { Players = world.Players.SetItem(0, world.Players[0] with { Name = "PrivateFarmer" }) };
        var store = new FileSnapshotStore(data);
        await store.WriteAsync(Guid.NewGuid(), world);
        var id = Guid.NewGuid();
        await store.WriteAsync(id, world with { Revision = 1 });
        string[] Fingerprint() => Directory.GetFiles(data).Order().Select(file =>
            Path.GetFileName(file) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))).ToArray();
        var before = Fingerprint();
        string text = await RunCommand(data, 0);
        var row = JsonNode.Parse(text)!;
        Check(!text.Contains("PrivateFarmer") && !text.Contains(data) && row["WorldId"]!.GetValue<Guid>() == world.WorldId &&
            row["Revision"]!.GetValue<int>() == 1 && !row["SceneTest"]!.GetValue<bool>() &&
            row["Center"]!["Required"]!.GetValue<int>() == 106 && row["Center"]!["Bundles"]!.AsArray().Count == 26 &&
            row["Center"]!["Contributed"]!.GetValue<int>() == 0 && row["Players"]!.AsArray().Count == 2 &&
            row["Boat"]!["Withdrawals"]!.AsArray().Count == 3 &&
            before.SequenceEqual(Fingerprint()), "report leaked data, changed files or misreported a fresh farm");
        // Recovery is useful for a running server. A report must never pass
        // off an earlier generation as the latest successful shutdown.
        await File.WriteAllTextAsync(Path.Combine(data, $"snapshot-{id:N}.json"), "damaged");
        var damaged = Fingerprint();
        await RunCommand(data, 1);
        Check(damaged.SequenceEqual(Fingerprint()), "report attempted to recover or repair a generation");
        Console.WriteLine("PASS read-only farm report, private names, missing farm, conflicting switches and stale generation");
    }
}
