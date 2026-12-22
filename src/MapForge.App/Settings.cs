using System.Text.Json;
using MapForge.Core;

namespace MapForge.App;

/// <summary>Folders are null when they are detected automatically.</summary>
public sealed record Settings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MapForge", "settings.json");

    public string? UncrashedFolder { get; init; }
    public string? ZoneFolder { get; init; }
    public string? Destination { get; init; }
    public bool Grid { get; init; } = true;
    public Quality Quality { get; init; } = Quality.Medium;
    public bool Decals { get; init; } = true;
    public bool Scenery { get; init; } = true;
    public bool RaceGates { get; init; }
    public bool Vegetation { get; init; } = true;
    public bool VegetationCollision { get; init; } = true;

    public static Settings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Losing a preference isn't worth interrupting anyone.
        }
    }
}
