using System.IO.Compression;

// .NET 10 writes the UTF-8 ZIP flag for non-ASCII paths and preserves Unix modes.
var source = new DirectoryInfo(args[0]);
ZipFile.CreateFromDirectory(source.FullName, args[1], CompressionLevel.Optimal, includeBaseDirectory: true);
using var archive = ZipFile.OpenRead(args[1]);
foreach (string path in new[] { "启动独立服.command", "app/ValleyServer.Lan" })
{
    var entry = archive.GetEntry($"{source.Name}/{path}");
    if (entry == null || entry.Length == 0 ||
        ((UnixFileMode)(entry.ExternalAttributes >> 16) & UnixFileMode.UserExecute) == 0)
        throw new InvalidDataException($"Missing executable in the LAN package: {path}");
}
