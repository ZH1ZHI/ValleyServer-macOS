using System.Security.Cryptography;
using System.Text.Json;

namespace ValleyServer.Standalone;

public sealed record SnapshotLoad(WorldSnapshot? World, bool Recovered = false);

public interface ISnapshotStore
{
    Task<WorldSnapshot?> LoadAsync();
    async Task<SnapshotLoad> LoadWithMetadataAsync() => new(await LoadAsync());
    Task WriteAsync(Guid saveId, WorldSnapshot snapshot);
}

public sealed class FileSnapshotStore(string directory, int retainNewGenerations = 0) : ISnapshotStore
{
    private sealed record Entry(string File, string Sha256);
    private sealed record Manifest(Entry Current, Entry? Previous);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _directory = Path.GetFullPath(directory);
    private readonly Queue<string> _written = new();
    private readonly int _retention = retainNewGenerations is 0 or >= 2
        ? retainNewGenerations : throw new ArgumentOutOfRangeException(nameof(retainNewGenerations));

    public async Task<WorldSnapshot?> LoadAsync() => (await LoadWithMetadataAsync()).World;

    public async Task<SnapshotLoad> LoadWithMetadataAsync() => (await LoadGenerationAsync()).Load;

    private async Task<(SnapshotLoad Load, Entry? Verified)> LoadGenerationAsync()
    {
        string pointer = Path.Combine(_directory, "current.json");
        if (!File.Exists(pointer))
        {
            // Without the manifest we cannot tell a committed save from an interrupted write.
            if (Directory.Exists(_directory) && Directory.EnumerateFiles(_directory, "snapshot-*.json").Any())
                throw new InvalidDataException("Found snapshots without current.json. Restore the matching manifest from backup or choose an empty world directory.");
            return (new(null), null);
        }
        var manifest = JsonSerializer.Deserialize<Manifest>(await File.ReadAllBytesAsync(pointer), Json)
            ?? throw new InvalidDataException("Invalid snapshot manifest.");
        List<Exception> errors = [];
        foreach (var entry in new[] { manifest.Current, manifest.Previous })
        {
            if (entry is null) continue;
            try
            {
                if (string.IsNullOrEmpty(entry.File) || Path.GetFileName(entry.File) != entry.File || !entry.File.StartsWith("snapshot-", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid snapshot file name.");
                byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(_directory, entry.File));
                if (Convert.ToHexString(SHA256.HashData(bytes)) != entry.Sha256)
                    throw new InvalidDataException("Snapshot checksum mismatch.");
                var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(bytes, Json)
                    ?? throw new InvalidDataException("Empty snapshot.");
                InitialWorld.Validate(snapshot);
                return (new(snapshot, !ReferenceEquals(entry, manifest.Current)), entry);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException)
            {
                errors.Add(ex);
            }
        }
        throw new AggregateException("No valid committed snapshot could be loaded.", errors);
    }

    // The caller holds the world's exclusive lock. Save the exact verified bytes,
    // not a serialized projection. A self-contained manifest needs no older files.
    public async Task<string> BackupCurrentAsync(Guid worldId, long revision)
    {
        var (load, entry) = await LoadGenerationAsync();
        if (load.Recovered || load.World?.WorldId != worldId || load.World.Revision != revision || entry == null)
            throw new InvalidDataException("The current snapshot changed or could not be verified.");
        var snapshot = Path.Combine(_directory, entry.File);
        if (new FileInfo(snapshot).LinkTarget != null)
            throw new InvalidDataException("Cannot back up a linked snapshot.");
        var parent = new DirectoryInfo(_directory).Parent ?? throw new IOException("Cannot back up the root directory.");
        string id = Guid.NewGuid().ToString("N");
        string stage = Path.Combine(parent.FullName, $".backup-{id}.partial");
        string destination = Path.Combine(parent.FullName, $"ValleyBackup-{worldId:N}-r{revision}-{id[..12]}");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await WriteDurablyAsync(Path.Combine(stage, entry.File), await File.ReadAllBytesAsync(snapshot));
            await WriteDurablyAsync(Path.Combine(stage, "current.json"),
                JsonSerializer.SerializeToUtf8Bytes(new Manifest(entry, null), Json));
            // Re-read from disk, including SHA-256 and model validation.
            var copy = await new FileSnapshotStore(stage).LoadAsync();
            if (copy?.WorldId != worldId || copy.Revision != revision)
                throw new InvalidDataException("Backup verification failed.");
            Directory.Move(stage, destination);
            return destination;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    public async Task WriteAsync(Guid saveId, WorldSnapshot snapshot)
    {
        InitialWorld.Validate(snapshot);
        Directory.CreateDirectory(_directory);
        string file = $"snapshot-{saveId:N}.json";
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
        string target = Path.Combine(_directory, file);
        string pointer = Path.Combine(_directory, "current.json");
        string temporary = Path.Combine(_directory, $".current-{saveId:N}.tmp");
        // Keep the exact generation that passed both checksum and model validation.
        var previous = (await LoadGenerationAsync()).Verified;
        try
        {
            await WriteDurablyAsync(target, bytes);
            var manifest = new Manifest(new(file, Convert.ToHexString(SHA256.HashData(bytes))), previous);
            await WriteDurablyAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            File.Move(temporary, pointer, overwrite: true);
            if (_retention > 0) TrimNewGenerations(file, previous?.File);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    // Only this store's own committed files are eligible for rotation.
    // Never collect files from a previous process for deletion.
    private void TrimNewGenerations(string current, string? previous)
    {
        _written.Enqueue(current);
        while (_written.Count > _retention)
        {
            string candidate = _written.Dequeue();
            if (candidate == current || candidate == previous) continue;
            try { File.Delete(Path.Combine(_directory, candidate)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The manifest is already published. Cleanup cannot roll back a save.
                Console.Error.WriteLine($"Could not rotate {candidate}. {ex.Message}");
            }
        }
    }

    private static async Task WriteDurablyAsync(string path, byte[] bytes)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous);
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
        stream.Flush(flushToDisk: true);
    }
}
