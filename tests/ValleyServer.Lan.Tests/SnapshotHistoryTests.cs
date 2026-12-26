using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class SnapshotHistoryTests
{
    private static async Task<JsonNode?> Command(string data, int expected, params string[] options)
    {
        var launch = HostCommand(["--data", data, .. options]);
        using var process = Process.Start(launch)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            string result = await output;
            Check(process.ExitCode == expected && (expected == 0 || result == ""),
                $"{options[0]}: expected {expected}, got {process.ExitCode} {await errors}");
            if (expected != 0) return null;
            Check(!result.Contains("SecretFarmer") && !result.Contains(data), "private details in report");
            return JsonNode.Parse(result);
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    private static string[] Fingerprint(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
        .Order().Select(path => path + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();

    public static async Task Run()
    {
        string root = Directory.CreateTempSubdirectory("valley-history-").FullName;
        try
        {
            string data = Path.Combine(root, "live");
            await Command(data, 1, "--snapshot-report");
            await Command(data, 2, "--snapshot-report", "--status-json");
            await Command(data, 2, "--snapshot-report", "--farm-report");
            await Command(data, 2, "--snapshot-report", "--expand-players", "8");
            Check(!Directory.Exists(data), "inspection created a farm");
            var world = LobbySnapshot.NewFarm();
            world = world with { Players = world.Players.SetItem(0, world.Players[0] with { Name = "SecretFarmer" }) };
            var store = new FileSnapshotStore(data);
            var first = Guid.NewGuid();
            var last = Guid.NewGuid();
            await store.WriteAsync(first, world);
            await store.WriteAsync(last, world with { Revision = 1 });
            string current = Path.Combine(data, $"snapshot-{last:N}.json");
            string previous = Path.Combine(data, $"snapshot-{first:N}.json");
            string legacy = Path.Combine(data, "snapshot-unknown.json");
            await File.WriteAllTextAsync(legacy, "abc");
            await File.WriteAllTextAsync(Path.Combine(data, "other.txt"), "untouched");
            var before = Fingerprint(data);
            var report = (await Command(data, 0, "--snapshot-report"))!;
            Check(report["WorldId"]!.GetValue<Guid>() == world.WorldId && report["Revision"]!.GetValue<int>() == 1 &&
                report["PreviousRevision"]!.GetValue<int>() == world.Revision && report["Snapshots"]!.GetValue<int>() == 3 &&
                report["ReferencedBytes"]!.GetValue<long>() == new FileInfo(current).Length + new FileInfo(previous).Length &&
                report["UnreferencedBytes"]!.GetValue<long>() == 3 && before.SequenceEqual(Fingerprint(data)),
                "incorrect logical bytes or inspection modified the farm");
            string link = Path.Combine(data, "snapshot-link.json");
            File.CreateSymbolicLink(link, previous);
            await Command(data, 1, "--snapshot-report");
            File.Delete(link);
            await File.WriteAllTextAsync(current, "damaged");
            var damaged = Fingerprint(data);
            await Command(data, 1, "--snapshot-report");
            Check(damaged.SequenceEqual(Fingerprint(data)), "silent fallback or repair");
            Console.WriteLine("PASS read-only snapshot inventory, legacy bytes, missing farm, links, damage and conflicting options");
        }
        finally { Directory.Delete(root, true); }
    }
}
