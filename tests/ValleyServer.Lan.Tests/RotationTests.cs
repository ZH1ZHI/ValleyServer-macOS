using System.Diagnostics;
using System.Text.Json.Nodes;
using ValleyServer.Lan;
using ValleyServer.Standalone;
using static TestClients;

internal static class RotationTests
{
    private static readonly WorldSnapshot Farm = LobbySnapshot.NewFarm();

    private static async Task<string> Save(string root, long revision, int retention = 2)
    {
        var id = Guid.NewGuid();
        // A different store on every save simulates a process restart.
        await new FileSnapshotStore(root, retention).WriteAsync(id, Farm with { Revision = revision });
        return Path.Combine(root, $"snapshot-{id:N}.json");
    }

    private static int Count(string root) => Directory.GetFiles(root, "snapshot-*.json").Length;
    private static async Task<long> Revision(string root) => (await new FileSnapshotStore(root).LoadAsync())!.Revision;
    private static string Pointer(string root) => Path.Combine(root, "current.json");

    internal static async Task Run(string root)
    {
        string live = Path.Combine(root, "rotation");
        string legacy = await Save(live, 1, 0);
        string other = Path.Combine(live, $"snapshot-{Guid.NewGuid():N}.json");
        File.Copy(legacy, other);
        string[] saved = new string[22];
        for (int i = 1; i <= 21; i++) saved[i] = await Save(live, i, 16);
        Check(Count(live) == 18 && File.Exists(legacy) && File.Exists(other) &&
            saved[1..6].All(path => !File.Exists(path)) && saved[6..].All(File.Exists) && await Revision(live) == 21,
            "restart retention did not preserve exactly 16 managed files and both unrelated snapshots");
        string backup = Path.Combine(live, "auto-backup");
        var report = await new FileSnapshotStore(backup).ReportAsync();
        Check(report.Snapshots == 2 && report.Revision == 17 && report.PreviousRevision == 9 &&
            File.ReadAllBytes(Path.Combine(backup, Path.GetFileName(saved[17]))).SequenceEqual(File.ReadAllBytes(saved[17])),
            "expected independent verified copies at saves 1, 9 and 17");
        try { await Save(backup, 22); throw new Exception("auto-backup accepted in-place hosting"); }
        catch (InvalidDataException) { }
        string restored = Path.Combine(root, "from-backup");
        await File.WriteAllTextAsync(saved[21], "damaged");
        await File.WriteAllTextAsync(saved[20], "damaged");
        await new FileSnapshotStore(backup).RestoreToNewAsync(restored);
        await Save(restored, 18);
        Check(await Revision(restored) == 18 && await Revision(backup) == 17 && Count(live) == 18,
            "backup depends on live farm or restore altered the source");
        Console.WriteLine("PASS 21 restart saves, 16 managed snapshots, two unrelated files, verified backup pair and independent restore");

        string manual = Path.Combine(root, "manual");
        var name = await Save(manual, 1);
        byte[] copy = await File.ReadAllBytesAsync(name);
        await Save(manual, 2);
        await Save(manual, 3);
        Check(!File.Exists(name), "first snapshot not retired");
        await File.WriteAllBytesAsync(name, copy);
        await Save(manual, 4);
        Check(File.Exists(name) && Count(manual) == 3, "adopted a manual copy under a previously retired name");
        await Reindex(root);
        await Blocked(root);
        await Damaged(root);
    }

    // Only the release check opts in. Work exclusively with newly launched,
    // loopback-only children in a new temporary farm, never with an existing PID.
    public static async Task RestartProcesses()
    {
        var directory = Directory.CreateTempSubdirectory("valley-restart-");
        string root = directory.FullName;
        try
        {
            Guid? id = null;
            var store = new FileSnapshotStore(root);
            for (int round = 1; round <= 22; round++)
            {
                using var child = PersistenceTests.Launch(root, 0);
                try
                {
                    await PersistenceTests.Ready(child);
                    var output = child.StandardOutput.ReadToEndAsync();
                    var errors = child.StandardError.ReadToEndAsync();
                    using var term = Process.Start("/bin/kill", ["-TERM", child.Id.ToString()])!;
                    await term.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    string log = await errors;
                    string text = await output;
                    Check(term.ExitCode == 0 && child.ExitCode == 0 && text.Contains("Shutdown saved revision") &&
                        !log.Contains("maintenance paused"), $"shutdown {round} failed: {log}");
                    var report = await store.ReportAsync();
                    id ??= report.WorldId;
                    Check(report.WorldId == id && report.Snapshots == Math.Min(round + 1, 16) &&
                        report.Snapshots == report.ManagedSnapshots && report.UntrackedBytes == 0 &&
                        report.Backup.State == "Verified" && (report.Backup.PreviousRevision != null) == (round >= 8),
                        $"bad history after restart {round}");
                }
                finally { if (!child.HasExited) child.Kill(); }
            }
            Console.WriteLine("PASS 22 graceful host restarts with a bounded live farm and a verified rotating backup");
        }
        finally { directory.Delete(true); }
    }

    private static async Task Reindex(string root)
    {
        var live = Path.Combine(root, "new-index");
        await Save(live, 1);
        await Save(live, 2, 0); // e.g. an offline tool writing a legacy manifest
        await Save(live, 3);
        await Save(live, 4);
        await Save(live, 5);
        string backup = Path.Combine(live, "auto-backup");
        var pair = await new FileSnapshotStore(backup).ReportAsync();
        Check(pair.Revision == 3 && pair.PreviousRevision == 1 && Count(live) == 4,
            "resuming automatic rotation after a legacy write invalidated the backup");
        using var child = PersistenceTests.Launch(backup, 0);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var output = child.StandardOutput.ReadToEndAsync();
            var log = child.StandardError.ReadToEndAsync();
            await child.WaitForExitAsync(deadline.Token);
            Check(child.ExitCode == 1 && !(await output).Contains("UDP ") &&
                (await log).Contains("--restore-to") && !File.Exists(Path.Combine(backup, ".lan.lock")),
                "host opened a read-only archive");
        }
        finally { if (!child.HasExited) child.Kill(); }
        Console.WriteLine("PASS fresh index on existing backup and refusal to host an automatic archive");
    }

    private static async Task Blocked(string root)
    {
        string live = Path.Combine(root, "blocked");
        Directory.CreateDirectory(live);
        string backup = Path.Combine(live, "auto-backup");
        await File.WriteAllTextAsync(backup, "owner's file");
        string first = await Save(live, 1);
        await Save(live, 2);
        await Save(live, 3);
        Check(File.Exists(first) && await Revision(live) == 3 && await File.ReadAllTextAsync(backup) == "owner's file",
            "failed backup deleted generations or rolled back the primary");
        File.Move(backup, Path.Combine(live, "moved"));
        await Save(live, 4);
        Check(!File.Exists(first) && Count(live) == 2 && await Revision(backup) == 4, "retry did not back up before collection");
        var manifest = JsonNode.Parse(await File.ReadAllBytesAsync(Pointer(backup)))!;
        string file = Path.Combine(backup, manifest["Current"]!["File"]!.GetValue<string>());
        await File.WriteAllTextAsync(file, "bad backup");
        await Save(live, 5);
        Check(Count(live) == 3 && await Revision(live) == 5 && await File.ReadAllTextAsync(file) == "bad backup",
            "invalid backup was overwritten or authorized deletion");

        string linked = Path.Combine(root, "linked");
        Directory.CreateDirectory(linked);
        string independent = Directory.CreateDirectory(Path.Combine(root, "independent")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(linked, "auto-backup"), independent);
        for (int i = 1; i <= 3; i++) await Save(linked, i);
        Check(!Directory.EnumerateFileSystemEntries(independent).Any() && Count(linked) == 3, "link traversal");
        Console.WriteLine("PASS blocked backup, retry, corrupt copy and symlink protect all affected snapshots");
    }

    private static async Task Damaged(string root)
    {
        string live = Path.Combine(root, "tampered");
        string first = await Save(live, 1);
        await Save(live, 2);
        await File.WriteAllTextAsync(first, "not the original bytes");
        await Save(live, 3);
        Check(Count(live) == 3 && await Revision(live) == 3 && await File.ReadAllTextAsync(first) == "not the original bytes",
            "changed candidate removed");
        var manifest = JsonNode.Parse(await File.ReadAllBytesAsync(Pointer(live)))!;
        manifest["Rotation"] = new JsonObject { ["Format"] = 999 };
        await File.WriteAllTextAsync(Pointer(live), manifest.ToJsonString());
        await Save(live, 4);
        Check(Count(live) == 4 && await Revision(live) == 4, "invalid index blocked loading or deleted files");
        string recovered = Path.Combine(root, "fallback");
        string old = await Save(recovered, 1);
        string broken = await Save(recovered, 2);
        await File.WriteAllTextAsync(broken, "damaged");
        await Save(recovered, 3);
        var prior = await new FileSnapshotStore(recovered).ReportAsync();
        Check(File.Exists(old) && File.Exists(broken) && Count(recovered) == 3 && prior.PreviousRevision == 1,
            "fallback discarded evidence");
        Console.WriteLine("PASS modified old generation, invalid ownership index and recovery never trigger unsafe deletion");
    }
}
