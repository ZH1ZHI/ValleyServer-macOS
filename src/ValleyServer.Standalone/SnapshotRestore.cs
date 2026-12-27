using System.Text.Json;

namespace ValleyServer.Standalone;

public sealed partial class FileSnapshotStore
{
    // Copy only committed generations. A user may request either one explicitly
    // when the other is corrupt. Never run recovery against the original files.
    public async Task<SnapshotReport> RestoreToNewAsync(string destination, Guid? expectedWorld = null,
        string? generation = null)
    {
        if (generation is not (null or "current" or "previous"))
            throw new ArgumentException("Unknown snapshot generation.", nameof(generation));
        var source = new DirectoryInfo(_directory);
        if (!source.Exists || source.LinkTarget != null)
            throw new InvalidDataException("Choose an existing farm or backup directory without a symbolic link.");
        var target = new DirectoryInfo(destination);
        if (target.Parent is not { Exists: true } parent || Path.Exists(target.FullName) || target.LinkTarget != null)
            throw new IOException("Choose a new destination in an existing directory.");
        // Check each ancestor through the filesystem, including symlinks and
        // case-insensitive aliases. Never stage inside an existing farm.
        for (var folder = PhysicalPath(parent); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "current.json")) ||
                File.Exists(Path.Combine(folder.FullName, ".lan.lock")))
                throw new IOException("The destination must be outside existing farms.");
        var lockPath = Path.Combine(_directory, ".lan.lock");
        if (new FileInfo(lockPath).LinkTarget != null) throw new IOException("Linked farm lock.");
        using var lease = File.Exists(lockPath) ? new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        var pointer = await ReadPointerAsync();
        var manifest = ParseManifest(pointer);
        var entry = (generation == "previous" ? manifest.Previous : manifest.Current)
            ?? throw new InvalidDataException("Requested generation is unavailable.");
        var (world, bytes) = await ReadVerifiedAsync(entry);
        if (expectedWorld != null && world.WorldId != expectedWorld)
            throw new InvalidDataException("Selected farm does not match the expected world ID.");
        var previous = generation == null ? manifest.Previous : null;
        var stage = Path.Combine(parent.FullName, $".restore-{Guid.NewGuid():N}.partial");
        CreatePrivateDirectory(stage);
        try
        {
            await WriteDurablyAsync(Path.Combine(stage, entry.File), bytes);
            if (previous != null)
            {
                var (_, older) = await ReadVerifiedAsync(previous);
                await WriteDurablyAsync(Path.Combine(stage, previous.File), older);
            }
            await WriteDurablyAsync(Path.Combine(stage, "current.json"),
                JsonSerializer.SerializeToUtf8Bytes(new Manifest(entry, previous), Json));
            var result = await new FileSnapshotStore(stage).ReportAsync();
            var after = await ReadPointerAsync();
            if (!pointer.SequenceEqual(after) || lease == null && File.Exists(lockPath))
                throw new IOException("Farm changed during copy. Stop the server and try again.");
            Directory.Move(stage, target.FullName);
            return result;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static DirectoryInfo PhysicalPath(DirectoryInfo path)
    {
        if (path.Parent == null) return path;
        var child = new DirectoryInfo(Path.Combine(PhysicalPath(path.Parent).FullName, path.Name));
        if (child.LinkTarget == null) return child;
        return child.ResolveLinkTarget(true) as DirectoryInfo ?? throw new IOException("Invalid directory link.");
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
