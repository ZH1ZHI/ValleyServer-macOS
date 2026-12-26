using System.Security.Cryptography;
using System.Text.Json;

namespace ValleyServer.Standalone;

public sealed record BackupReport(string State, long? Revision = null, long? PreviousRevision = null, long ReferencedBytes = 0);

public sealed record SnapshotReport(Guid WorldId, long Revision, long? PreviousRevision,
    int Snapshots, long ReferencedBytes, long UnreferencedBytes,
    string RotationState, int ManagedSnapshots, long UntrackedBytes, BackupReport Backup);

public sealed partial class FileSnapshotStore
{
    private static Manifest ParseManifest(byte[] bytes) =>
        JsonSerializer.Deserialize<Manifest>(bytes, Json) ?? throw new InvalidDataException("Invalid snapshot manifest.");

    private static void RequireFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || info.Length == 0)
            throw new InvalidDataException("Missing, empty or linked snapshot file.");
    }

    private async Task<byte[]> ReadPointerAsync()
    {
        var path = Path.Combine(_directory, "current.json");
        RequireFile(path);
        return await File.ReadAllBytesAsync(path);
    }

    private async Task<(WorldSnapshot World, byte[] Bytes)> ReadVerifiedAsync(Entry entry)
    {
        if (string.IsNullOrEmpty(entry.File) || Path.GetFileName(entry.File) != entry.File ||
            !entry.File.StartsWith("snapshot-", StringComparison.Ordinal) ||
            !entry.File.EndsWith(".json", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid snapshot file name.");
        var path = Path.Combine(_directory, entry.File);
        RequireFile(path);
        byte[] bytes = await File.ReadAllBytesAsync(path);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != entry.Sha256)
            throw new InvalidDataException("Snapshot checksum mismatch.");
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(bytes, Json)
            ?? throw new InvalidDataException("Empty snapshot.");
        InitialWorld.Validate(snapshot);
        return (snapshot, bytes);
    }

    // No directory creation, lock file, player names, local paths or automatic fallback.
    // A change of manifest invalidates the observation instead of mixing generations.
    public async Task<SnapshotReport> ReportAsync()
    {
        var directory = new DirectoryInfo(_directory);
        if (!directory.Exists || directory.LinkTarget != null)
            throw new InvalidDataException("Select an existing farm directory without a symbolic link.");
        var pointer = await ReadPointerAsync();
        var manifest = ParseManifest(pointer);
        if (manifest.Current == null) throw new InvalidDataException("Missing current snapshot.");
        var (world, current) = await ReadVerifiedAsync(manifest.Current);
        long referenced = current.Length;
        long? prior = null;
        if (manifest.Previous is { } previous)
        {
            var (older, copy) = await ReadVerifiedAsync(previous);
            if (older.WorldId != world.WorldId || older.Revision > world.Revision || previous.File == manifest.Current.File)
                throw new InvalidDataException("Previous generation does not match this farm.");
            referenced += copy.Length;
            prior = older.Revision;
        }
        var index = Decode(manifest, world.WorldId);
        string state = manifest.Automatic ? "Archive" : manifest.Rotation == null ? "Legacy"
            : index == null ? "Invalid" : "Managed";
        var tracked = index?.Files.ToDictionary(entry => entry.File) ?? [];
        int count = 0, managed = 0;
        long other = 0, untracked = 0;
        foreach (var info in directory.EnumerateFiles("snapshot-*.json"))
        {
            if (info.LinkTarget != null) throw new InvalidDataException("Cannot inspect linked snapshots.");
            count++;
            bool referencedFile = info.Name == manifest.Current.File || info.Name == manifest.Previous?.File;
            if (!referencedFile) other = checked(other + info.Length);
            if (tracked.TryGetValue(info.Name, out var entry))
            {
                bool valid = referencedFile || info.Length > 0 && await MatchesAsync(info, entry);
                if (valid) { managed++; continue; }
                state = "Invalid";
            }
            if (!referencedFile) untracked = checked(untracked + info.Length);
        }
        var backup = manifest.Automatic ? new BackupReport("ReadOnly") : await BackupStatusAsync(world.WorldId);
        var after = await ReadPointerAsync();
        if (!pointer.SequenceEqual(after)) throw new IOException("Farm changed during inventory. Try again.");
        return new(world.WorldId, world.Revision, prior, count, referenced, other, state, managed, untracked, backup);
    }

    private static async Task<bool> MatchesAsync(FileInfo info, Entry entry)
    {
        await using var stream = info.OpenRead();
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)) == entry.Sha256;
    }

    private async Task<BackupReport> BackupStatusAsync(Guid worldId)
    {
        var path = Path.Combine(_directory, ArchiveFolder);
        if (new DirectoryInfo(path).LinkTarget != null || File.Exists(path)) return new("Blocked");
        if (!Directory.Exists(path)) return new("Missing");
        try
        {
            var (_, report) = await new FileSnapshotStore(path).VerifyBackupAsync(worldId);
            return report;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new("Blocked"); }
    }
}
