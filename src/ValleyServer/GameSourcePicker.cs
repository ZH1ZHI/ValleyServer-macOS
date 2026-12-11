using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HeadlessServer;

internal static class GameSourcePicker
{
    // Steam uses "path" in current library files and numbered keys in older ones.
    private static readonly Regex LibraryPath = new(
        """^\s*"(?:path|\d+)"\s+"(?<path>(?:\\.|[^"\\])*)"\s*(?://.*)?$""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static IEnumerable<string> AutomaticCandidates()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string steam = Path.Combine(home, "Library", "Application Support", "Steam");
        var libraries = new HashSet<string>(StringComparer.Ordinal) { steam };
        yield return SteamGame(steam);
        foreach (string directory in new[] { "steamapps", "config" })
        {
            string[] lines;
            try { lines = File.ReadAllLines(Path.Combine(steam, directory, "libraryfolders.vdf")); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (string line in lines)
            {
                var match = LibraryPath.Match(line);
                if (!match.Success) continue;
                string path = match.Groups["path"].Value.Replace(@"\\", @"\").Replace("\\\"", "\"");
                if (Path.IsPathFullyQualified(path) && libraries.Add(path))
                    yield return SteamGame(path);
            }
        }

        foreach (string apps in new[] { Path.Combine(home, "Applications"), "/Applications" })
        {
            yield return Path.Combine(apps, "Stardew Valley.app");
            yield return Path.Combine(apps, "Stardew Valley");
        }
    }

    private static string SteamGame(string library) =>
        Path.Combine(library, "steamapps", "common", "Stardew Valley");

    internal static string? ChooseDirectory()
    {
        const string prompt = "Select your Stardew Valley game folder / 选择你的星露谷游戏目录";
        if (!Console.IsInputRedirected && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_CONNECTION"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_TTY")))
        {
            var info = new ProcessStartInfo("/usr/bin/osascript")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            info.ArgumentList.Add("-e");
            info.ArgumentList.Add($"try\nreturn POSIX path of (choose folder with prompt \"{prompt}\" with showing package contents)\non error number -128\nreturn \"\"\nend try");
            using var picker = Process.Start(info)!;
            string path = picker.StandardOutput.ReadToEnd().TrimEnd('\r', '\n');
            picker.WaitForExit();
            if (picker.ExitCode == 0)
                return path.Length == 0 ? null : path;
        }

        Console.Error.WriteLine($"{prompt} (Enter to cancel / 回车取消):");
        string? input = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(input)) return null;
        if (input.Length >= 2 && input[0] == input[^1] && (input[0] == '"' || input[0] == '\''))
            input = input[1..^1];
        if (input.StartsWith("~/", StringComparison.Ordinal))
            input = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), input[2..]);
        return input;
    }
}
