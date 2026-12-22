using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapForge.Core.Conversion;

/// <summary>The .json a map is saved as by Uncrashed's editor.</summary>
internal sealed record MapFile(
    [property: JsonPropertyName("S_AssetsTransform")] MapItem[]? Items,
    string? BaseMapRow,
    MapWeather? CustomWeather,
    MapRace? Race,
    MapTransform? CamLoc)
{
    public static MapFile Load(string path) =>
        JsonSerializer.Deserialize<MapFile>(File.ReadAllText(path)) ?? throw new InvalidDataException("The map file is empty.");
}

internal sealed record MapItem([property: JsonPropertyName("Rname")] string Name, MapTransform[]? Transform);

internal sealed record MapRace(MapCheckpoint[]? CheckPoints, MapTransform? StartTransform);

internal sealed record MapCheckpoint(MapTransform? Transform, string? RowName);

internal sealed record MapWeather(
    [property: JsonPropertyName("timeOfDay")] float TimeOfDay = 12,
    [property: JsonPropertyName("northyaw")] float NorthYaw = 0,
    float Cloud = 0);

internal sealed record MapTransform(MapVector? Rotation, MapVector? Translation, MapVector? Scale3D)
{
    public Matrix4x4 Matrix => Space.Transform(
        Rotation is { } r ? new Quaternion(r.X, r.Y, r.Z, r.W) : Quaternion.Identity,
        Translation is { } t ? new Vector3(t.X, t.Y, t.Z) : Vector3.Zero,
        Scale3D is { } s ? new Vector3(s.X, s.Y, s.Z) : Vector3.One);
}

internal sealed record MapVector(float X, float Y, float Z, float W);
