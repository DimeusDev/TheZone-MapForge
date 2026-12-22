using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MapForge.Core;

public static partial class Steam
{
    public static IReadOnlyList<string> Libraries()
    {
        if (InstallPath() is not { } root)
            return [];

        var libraries = new List<string> { root };
        var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            libraries.AddRange(LibraryPath().Matches(File.ReadAllText(vdf))
                .Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));

        return libraries.Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .ToList();
    }

    public static string? FindGame(int appId)
    {
        foreach (var library in Libraries())
        {
            var manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(manifest))
                continue;

            var match = InstallDir().Match(File.ReadAllText(manifest));
            if (!match.Success)
                continue;

            var folder = Path.Combine(library, "steamapps", "common", match.Groups[1].Value);
            if (Directory.Exists(folder))
                return folder;
        }
        return null;
    }

    public static IEnumerable<string> WorkshopItems(int appId) =>
        Libraries()
            .Select(library => Path.Combine(library, "steamapps", "workshop", "content", appId.ToString()))
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories);

    private static string? InstallPath() =>
        OperatingSystem.IsWindows()
            ? Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
            : null;

    [GeneratedRegex("""
        "path"\s+"([^"]+)"
        """)]
    private static partial Regex LibraryPath();

    [GeneratedRegex("""
        "installdir"\s+"([^"]+)"
        """)]
    private static partial Regex InstallDir();
}
