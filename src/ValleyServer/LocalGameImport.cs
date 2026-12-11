using System.Diagnostics;

namespace HeadlessServer;

internal static class LocalGameImport
{
    internal static int Run()
    {
        try
        {
            string destination = Path.GetFullPath("runtime");
            if (Directory.Exists(destination))
                return 0;
            if (File.Exists(destination) || new FileInfo(destination).LinkTarget != null)
                throw new IOException("A file or broken link already occupies runtime/. Move it before importing.");

            foreach (string candidate in GameSourcePicker.AutomaticCandidates())
            {
                if (FindBundle(candidate) is { } source)
                {
                    Import(source, destination);
                    return 0;
                }
            }

            while (true)
            {
                Console.Error.WriteLine("Choose your installed Mac copy of Stardew Valley. 请选择已安装的 Mac 版星露谷游戏目录。");
                string? selected = GameSourcePicker.ChooseDirectory();
                if (selected == null)
                    return 1;
                if (FindBundle(selected) is { } source)
                {
                    Import(source, destination);
                    return 0;
                }
                Console.Error.WriteLine("No compatible game was found in that folder. 所选目录内没有找到兼容的游戏本体。");
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Game import failed / 游戏导入失败: {error.Message}");
            return 1;
        }
    }

    private static string? FindBundle(string selection)
    {
        if (!Directory.Exists(selection))
            return null;
        var folder = new DirectoryInfo(selection);
        if (folder.Name == "MacOS" && folder.Parent?.Name == "Contents")
            folder = folder.Parent;
        if (folder.Name == "Contents" && folder.Parent != null)
            folder = folder.Parent;

        foreach (string path in new[] { folder.FullName, Path.Combine(folder.FullName, "Stardew Valley"),
                                        Path.Combine(folder.FullName, "Stardew Valley.app") })
        {
            if (!File.Exists(Path.Combine(path, "Contents/MacOS/Stardew Valley.dll")))
                continue;
            try
            {
                CheckBundle(path);
                return path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or BadImageFormatException)
            {
                Console.Error.WriteLine($"{path}: {error.Message}");
            }
        }
        return null;
    }

    private static void CheckBundle(string path)
    {
        string binaries = Path.Combine(path, "Contents/MacOS");
        MacGameAssemblies.CheckVersion(Path.Combine(binaries, "Stardew Valley.dll"));
        foreach (string file in new[] { "StardewValley.GameData.dll", "MonoGame.Framework.dll", "Lidgren.Network.dll",
                                        "xTile.dll", "liblwjgl_lz4.dylib" })
        {
            if (!File.Exists(Path.Combine(binaries, file)))
                throw new FileNotFoundException($"Missing Contents/MacOS/{file}.");
        }
        if (!File.Exists(Path.Combine(path, "Contents/Resources/Content/Maps/Farm.xnb")))
            throw new FileNotFoundException("Missing Contents/Resources/Content/Maps/Farm.xnb.");
    }

    private static void Import(string source, string destination)
    {
        // Resolve directory aliases before copying so the copy cannot recurse into itself.
        string contents = PhysicalDirectory(Path.Combine(source, "Contents"));
        string root = PhysicalDirectory(Directory.GetCurrentDirectory());
        if (root.Equals(contents, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(contents + "/", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Move the server folder outside the game's Contents directory and try again.");

        string staging = Path.Combine(root, $".runtime-import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            Console.WriteLine($"Copying game files to runtime/ · 正在复制游戏本体: {source}");
            // The complete Mac game lives in Contents. Only copy that bundle directory,
            // even if the selected folder also contains unrelated files.
            var copy = new ProcessStartInfo("/usr/bin/ditto") { ArgumentList = { contents, Path.Combine(staging, "Contents") } };
            using var process = Process.Start(copy) ?? throw new IOException("Could not start ditto.");
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new IOException($"ditto exited with status {process.ExitCode}. Check available disk space and read/write permissions.");
            CheckBundle(staging);
            try
            {
                Directory.Move(staging, destination);
            }
            catch (IOException) when (Directory.Exists(destination))
            {
                // Another first launch may already have published a complete copy.
                CheckBundle(destination);
            }
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    private static string PhysicalDirectory(string path)
    {
        var info = new ProcessStartInfo("/bin/pwd", "-P") { WorkingDirectory = path, RedirectStandardOutput = true };
        using var process = Process.Start(info) ?? throw new IOException($"Cannot resolve {path}.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"Cannot resolve {path}.");
        return output.EndsWith('\n') ? output[..^1] : output;
    }
}
