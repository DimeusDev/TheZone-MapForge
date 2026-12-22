using System.Text.Json;
using MapForge.Core.Conversion;

namespace MapForge.Core;

/// <param name="JsonPath">What the mapper placed, or null for one of the game's own maps.</param>
public sealed record UncrashedMap(string Id, string Title, string BaseLevel, string? JsonPath, Func<byte[]?> ReadThumbnail)
{
    public bool IsOfficial => JsonPath is null;
}

public static class UncrashedLibrary
{
    public const int AppId = 1682970;

    public static string? FindGame() => Steam.FindGame(AppId);

    /// <param name="folder">The game's folder, or a copy of just its Paks folder.</param>
    public static string? FindPaks(string? folder = null)
    {
        if ((folder ?? FindGame()) is not { } game)
            return null;
        return new[] { Path.Combine(game, "Uncrashed", "Content", "Paks"), game }
            .FirstOrDefault(paks => Directory.Exists(paks) && Directory.EnumerateFiles(paks, "*.pak").Any());
    }

    public static IReadOnlyList<UncrashedMap> SubscribedMaps() =>
        Steam.WorkshopItems(AppId)
            .Select(ReadItem)
            .OfType<UncrashedMap>()
            .OrderBy(map => map.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>The maps the game shows in its own menu.</summary>
    public static IReadOnlyList<UncrashedMap> OfficialMaps(string paksFolder)
    {
        using var files = new GameFiles(paksFolder);
        return new Catalogue(files).OfficialLevels()
            .Select(level =>
            {
                var picture = level.Picture is null ? null : Picture.FromTexture(files, level.Picture, 512)?.Jpeg();
                return new UncrashedMap(level.Id, level.Name, level.Id, null, () => picture);
            })
            .OrderBy(map => map.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // Workshop items can also be drones or prop groups; only maps have an .info next to a .json.
    internal static UncrashedMap? ReadItem(string folder)
    {
        foreach (var infoPath in Directory.EnumerateFiles(folder, "*.info"))
        {
            var json = Path.ChangeExtension(infoPath, ".json");
            if (!File.Exists(json))
                continue;

            var info = ReadInfo(infoPath);
            var thumbnail = Path.Combine(folder, "Thumbnail.jpg");
            return new UncrashedMap(
                Path.GetFileName(folder),
                string.IsNullOrWhiteSpace(info.Name) ? Path.GetFileNameWithoutExtension(json) : info.Name.Trim(),
                info.BaseMapRow ?? "",
                json,
                () => File.Exists(thumbnail) ? File.ReadAllBytes(thumbnail) : null);
        }
        return null;
    }

    private static MapInfo ReadInfo(string path)
    {
        try
        {
            // ReadAllText honours the BOM: the game writes UTF-16 when the title isn't ASCII.
            return JsonSerializer.Deserialize<MapInfo>(File.ReadAllText(path)) ?? new MapInfo(null, null);
        }
        catch (JsonException)
        {
            return new MapInfo(null, null);
        }
    }

    private sealed record MapInfo(string? Name, string? BaseMapRow);
}
