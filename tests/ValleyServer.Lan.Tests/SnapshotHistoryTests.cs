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

    private static async Task Restores(string root, string data, string current, string previous, Guid worldId)
    {
        var target = Path.Combine(root, "restored copy");
        byte[] good = await File.ReadAllBytesAsync(current);
        byte[] older = await File.ReadAllBytesAsync(previous);
        string[] flags = ["--restore-to", target];
        await Command(data, 2, "--generation", "previous");
        await Command(data, 2, [.. flags, "--new-scenes"]);
        await Command(data, 2, [.. flags, "--snapshot-report"]);
        await Command(data, 1, "--restore-to", Path.Combine(data, "nested"));
        var alias = Path.Combine(root, "alias");
        Directory.CreateSymbolicLink(alias, data);
        await Command(data, 1, "--restore-to", Path.Combine(alias, "nested"));
        string deep = Directory.CreateDirectory(Path.Combine(data, "sub")).FullName;
        var subAlias = Path.Combine(root, "sub-alias");
        Directory.CreateSymbolicLink(subAlias, deep);
        await Command(data, 1, "--restore-to", Path.Combine(subAlias, "nested"));
        Check(!Directory.Exists(Path.Combine(data, "nested")) && !Directory.Exists(Path.Combine(deep, "nested")),
            "copied into source");
        await Command(data, 1, [.. flags, "--expect-world", Guid.NewGuid().ToString()]);
        using (LanDataDirectory.Acquire(data)) await Command(data, 1, flags);
        Check(!Directory.Exists(target), "published partial destination");
        var before = Fingerprint(data);
        var report = (await Command(data, 0, [.. flags, "--expect-world", worldId.ToString()]))!;
        Check(report["WorldId"]!.GetValue<Guid>() == worldId && report["Snapshots"]!.GetValue<int>() == 2 &&
            report["Revision"]!.GetValue<long>() == 1 && Directory.GetFileSystemEntries(target).Length == 3 &&
            File.ReadAllBytes(Path.Combine(target, Path.GetFileName(current))).SequenceEqual(good) &&
            File.ReadAllBytes(Path.Combine(target, Path.GetFileName(previous))).SequenceEqual(older) &&
            before.SequenceEqual(Fingerprint(data)), "copy lacks exact verified pair or modified the source");
        var saved = Fingerprint(target);
        await Command(data, 1, flags);
        var empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        await Command(data, 1, "--restore-to", empty);
        Check(saved.SequenceEqual(Fingerprint(target)) && !Directory.EnumerateFileSystemEntries(empty).Any(),
            "overwrote destination");
        await File.WriteAllTextAsync(previous, "bad");
        var single = Path.Combine(root, "single");
        await Command(data, 1, "--restore-to", single);
        await Command(data, 0, "--restore-to", single, "--generation", "current");
        Check((await new FileSnapshotStore(single).LoadAsync())!.Revision == 1, "explicit current promotion");
        await File.WriteAllBytesAsync(previous, older);
        await File.WriteAllTextAsync(current, "bad");
        string prior = Path.Combine(root, "prior");
        await Command(data, 1, "--restore-to", prior);
        var broken = Fingerprint(data);
        var recovered = (await Command(data, 0, "--restore-to", prior, "--generation", "previous"))!;
        var copy = await new FileSnapshotStore(prior).LoadWithMetadataAsync();
        Check(recovered["PreviousRevision"] == null && copy.World?.WorldId == worldId && !copy.Recovered &&
            File.ReadAllBytes(Path.Combine(prior, Path.GetFileName(previous))).SequenceEqual(older) &&
            broken.SequenceEqual(Fingerprint(data)) && !Directory.EnumerateDirectories(root, "*.partial").Any(),
            "implicit fallback or incomplete promotion");
        Console.WriteLine("PASS verified pair, explicit generation, locks, nested paths, farm identity and no overwrite");
    }

    public static async Task Run()
    {
        string root = Directory.CreateTempSubdirectory("valley-history-").FullName;
        try
        {
            await RotationTests.Run(root);
            var stats = (await Command(Path.Combine(root, "new-index"), 0, "--snapshot-report"))!;
            Check(stats["RotationState"]!.GetValue<string>() == "Managed" &&
                stats["ManagedSnapshots"]!.GetValue<int>() == 2 && stats["UntrackedBytes"]!.GetValue<long>() > 0 &&
                stats["Backup"]!["State"]!.GetValue<string>() == "Verified" &&
                stats["Backup"]!["Revision"]!.GetValue<int>() == 3 && stats["Backup"]!["PreviousRevision"]!.GetValue<int>() == 1,
                "inventory missed separate backup and legacy files");
            var blocked = (await Command(Path.Combine(root, "blocked"), 0, "--snapshot-report"))!;
            Check(blocked["Backup"]!["State"]!.GetValue<string>() == "Blocked", "bad backup reported as safe");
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
                report["UnreferencedBytes"]!.GetValue<long>() == 3 && report["UntrackedBytes"]!.GetValue<long>() == 3 &&
                report["ManagedSnapshots"]!.GetValue<int>() == 0 && report["Backup"]!["State"]!.GetValue<string>() == "Missing" &&
                before.SequenceEqual(Fingerprint(data)),
                "incorrect logical bytes or inspection modified the farm");
            string link = Path.Combine(data, "snapshot-link.json");
            File.CreateSymbolicLink(link, previous);
            await Command(data, 1, "--snapshot-report");
            File.Delete(link);
            await Restores(root, data, current, previous, world.WorldId);
            await File.WriteAllTextAsync(current, "damaged");
            var damaged = Fingerprint(data);
            await Command(data, 1, "--snapshot-report");
            Check(damaged.SequenceEqual(Fingerprint(data)), "silent fallback or repair");
            Console.WriteLine("PASS read-only snapshot inventory, legacy bytes, missing farm, links, damage and conflicting options");
        }
        finally { Directory.Delete(root, true); }
    }
}
