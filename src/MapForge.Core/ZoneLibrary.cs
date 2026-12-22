using System.Globalization;
using System.Text;

namespace MapForge.Core;

public static class ZoneLibrary
{
    public const int AppId = 3491280;

    public static string? FindGame() => Steam.FindGame(AppId);

    public static string? FindCustomMaps(string? gameFolder = null) =>
        (gameFolder ?? FindGame()) is { } game ? Path.Combine(game, "custom_maps") : null;

    public static string FreeName(string destination, string name)
    {
        var candidate = name;
        for (var n = 2; Path.Exists(Path.Combine(destination, candidate)); n++)
            candidate = $"{name}_{n}";
        return candidate;
    }

    public static string FolderName(UncrashedMap map, string? title = null)
    {
        var name = new StringBuilder();
        foreach (var c in (title ?? map.Title).Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
                name.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
                     && name.Length > 0 && name[^1] != '_')
                name.Append('_');
        }
        var slug = name.ToString().Trim('_');
        return slug.Length > 0 ? slug : $"uncrashed_{map.Id}";
    }
}
