using System.Security.Cryptography;
using System.Text.Json;

namespace ValleyServer.Standalone;

public sealed partial class FileSnapshotStore
{
    private const string ArchiveFolder = "auto-backup";
    private const int BackupInterval = 8;
    private const int PendingLimit = 64;
    private sealed record History(int Format, Guid WorldId, long Sequence, Entry[] Files);
    private sealed record Rotation(History Index, string Sha256);

    public static void CheckHostingDirectory(string directory)
    {
        var path = Path.Combine(directory, "current.json");
        if (!File.Exists(path)) return;
        RequireFile(path);
        if (ParseManifest(File.ReadAllBytes(path)).Automatic)
            throw new InvalidDataException("Automatic backups are read-only. Use --restore-to first.");
    }

    private static string Digest(History history) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(history)));

    private static JsonElement Encode(History history) =>
        JsonSerializer.SerializeToElement(new Rotation(history, Digest(history)));

    private static bool IsManagedName(string? file) => file is { Length: 46 } &&
        file.StartsWith("snapshot-", StringComparison.Ordinal) && file.EndsWith(".json", StringComparison.Ordinal) &&
        Guid.TryParseExact(file.AsSpan(9, 32), "N", out var id) && file == $"snapshot-{id:N}.json";

    private static History? Decode(Manifest pointer, Guid worldId)
    {
        Rotation? rotation;
        try { rotation = pointer.Rotation?.Deserialize<Rotation>(); }
        catch (JsonException) { return null; }
        if (rotation?.Index is not { Format: 1, Files.Length: > 0 } index ||
            index.WorldId != worldId || index.Sequence < index.Files.Length || index.Sequence == long.MaxValue ||
            rotation.Sha256 != Digest(index) || index.Files[0] != pointer.Current ||
            index.Files.Length > 1 && index.Files[1] != pointer.Previous ||
            index.Files.Any(entry => entry == null || !IsManagedName(entry.File) || entry.Sha256?.Length != 64) ||
            index.Files.DistinctBy(entry => entry.File).Count() != index.Files.Length) return null;
        return index;
    }

    // The primary manifest is the only source of ownership. Never infer it from
    // file names, matching world content, modification times or directory scans.
    private (History? Index, bool Maintain) NextIndex(WorldSnapshot world, Entry current, SnapshotLoad load, Manifest? old)
    {
        if (_retention == 0) return (null, false);
        var start = new History(1, world.WorldId, 1, [current]);
        if (old == null) return (start, true);
        if (load.Recovered || load.World?.WorldId != world.WorldId || load.World.Revision > world.Revision)
            return (start, false);
        if (old.Rotation == null) return (start, true);
        var index = Decode(old, world.WorldId);
        if (index == null)
        {
            Console.Error.WriteLine("Unrecognized snapshot index. Preserving all previous files.");
            return (start, false);
        }

        // A published index includes pending retirements. A crash before cleanup
        // leaves them eligible for a verified retry on the next successful save.
        var files = new List<Entry> { current };
        foreach (var entry in index.Files)
        {
            if (!File.Exists(Path.Combine(_directory, entry.File))) continue;
            if (files.Count >= (long)_retention + PendingLimit)
            {
                Console.Error.WriteLine("Rotation backlog full. Leaving older files untouched.");
                break;
            }
            files.Add(entry);
        }
        return (new(1, world.WorldId, index.Sequence + 1, files.ToArray()), true);
    }

    private async Task MaintainHistoryAsync(History index, Manifest live, byte[] pointer, byte[] bytes)
    {
        try
        {
            if (new DirectoryInfo(_directory).LinkTarget != null)
                throw new InvalidDataException("Cannot rotate a linked farm directory.");
            await VerifyAndRefreshBackupAsync(index, bytes);
            if (index.Files.Length <= _retention) return;
            // Verify both committed generations and every retirement before
            // deleting anything. A changed candidate is never treated as ours.
            foreach (var entry in index.Files.Skip(_retention).Prepend(live.Previous!).Prepend(live.Current))
            {
                if (entry == null) throw new InvalidDataException("Missing protected snapshot.");
                var (snapshot, _) = await ReadVerifiedAsync(entry);
                if (snapshot.WorldId != index.WorldId)
                    throw new InvalidDataException("Snapshot belongs to another farm.");
            }
            var after = await ReadPointerAsync();
            if (!pointer.SequenceEqual(after)) throw new IOException("Active manifest changed.");
            // Release ownership first. A crash can leave extra files, but a
            // later manual copy under a retired name will never be re-adopted.
            string temp = Path.Combine(_directory, $".retire-{Guid.NewGuid():N}.tmp");
            var trimmed = live with { Rotation = Encode(index with { Files = index.Files[.._retention] }) };
            try
            {
                await WriteDurablyAsync(temp, JsonSerializer.SerializeToUtf8Bytes(trimmed, Json));
                File.Move(temp, Path.Combine(_directory, "current.json"), overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            foreach (var entry in index.Files.Skip(_retention))
            {
                if (entry.File == live.Current.File || entry.File == live.Previous?.File) continue;
                File.Delete(Path.Combine(_directory, entry.File));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The primary commit has already succeeded. Do not retry the
            // transaction, invalidate multiplayer receipts or replace a backup.
            Console.Error.WriteLine($"Snapshot maintenance paused. Primary save committed. {ex.Message}");
        }
    }

    private async Task VerifyAndRefreshBackupAsync(History index, byte[] bytes)
    {
        string path = Path.Combine(_directory, ArchiveFolder);
        var folder = new DirectoryInfo(path);
        if (folder.LinkTarget != null || File.Exists(path))
            throw new IOException("Automatic backup path is occupied or linked.");
        if (!folder.Exists)
        {
            var stage = Path.Combine(_directory, $".auto-{Guid.NewGuid():N}.partial");
            CreatePrivateDirectory(stage);
            try
            {
                await new FileSnapshotStore(stage).PublishBackupAsync(index, bytes, null);
                Directory.Move(stage, path);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            return;
        }

        var archive = new FileSnapshotStore(path);
        var (previous, _) = await archive.VerifyBackupAsync(index.WorldId);
        if ((index.Sequence - 1) % BackupInterval == 0)
            await archive.PublishBackupAsync(index, bytes, previous);
    }

    private async Task<(Manifest Pointer, BackupReport Report)> VerifyBackupAsync(Guid worldId)
    {
        var pointer = ParseManifest(await ReadPointerAsync());
        if (!pointer.Automatic || Decode(pointer, worldId) is not { } index ||
            index.Files.Length != (pointer.Previous == null ? 1 : 2))
            throw new InvalidDataException("Unrecognized automatic backup. No files will be retired.");
        var (current, bytes) = await ReadVerifiedAsync(pointer.Current);
        if (current.WorldId != worldId) throw new InvalidDataException("Backup belongs to a different farm.");
        if (pointer.Previous == null) return (pointer, new("Verified", current.Revision, null, bytes.Length));
        var (old, previous) = await ReadVerifiedAsync(pointer.Previous);
        if (old.WorldId != worldId) throw new InvalidDataException("Prior backup belongs to a different farm.");
        return (pointer, new("Verified", current.Revision, old.Revision, (long)bytes.Length + previous.Length));
    }

    private async Task PublishBackupAsync(History index, byte[] bytes, Manifest? old)
    {
        var current = index.Files[0];
        Entry[] retained = old == null ? [current] : [current, old.Current];
        // Backup history has its own count across legacy saves or a rebuilt primary index.
        var generation = old == null ? 1 : checked(Decode(old, index.WorldId)!.Sequence + 1);
        var next = new Manifest(current, old?.Current, Encode(new(1, index.WorldId, generation, retained)), Automatic: true);
        string temporary = Path.Combine(_directory, $".backup-{Guid.NewGuid():N}.tmp");
        try
        {
            await WriteDurablyAsync(Path.Combine(_directory, current.File), bytes);
            if ((await ReadVerifiedAsync(current)).World.WorldId != index.WorldId)
                throw new InvalidDataException("Backup verification failed.");
            await WriteDurablyAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(next, Json));
            File.Move(temporary, Path.Combine(_directory, "current.json"), overwrite: old != null);
            var (verified, _) = await VerifyBackupAsync(index.WorldId);
            if (verified.Current != current || verified.Previous != old?.Current)
                throw new IOException("Backup changed during verification.");
            if (old?.Previous != null) File.Delete(Path.Combine(_directory, old.Previous.File));
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
