using MapForge.Core.Conversion;

namespace MapForge.Core;

public enum Quality { Low, Medium, High }

public sealed record ConversionOptions(
    Quality Quality = Quality.Medium,
    bool Decals = true,
    bool Scenery = true,
    bool Vegetation = true,
    bool VegetationCollision = true,
    bool RaceGates = false)
{
    /// <summary>What to call the map; its Workshop title when null.</summary>
    public string? Name { get; init; }

    public IReadOnlyList<MapArea> Areas { get; init; } = [];

    /// <summary>Image files to use instead of the game's, by <see cref="MapTexture.Name"/>.</summary>
    public IReadOnlyDictionary<string, string> Textures { get; init; } = new Dictionary<string, string>();

    public bool Keeps(float x, float z) => new Crop(Areas).Contains(new(x, 0, z));
}

/// <summary>A rectangle seen from above, in metres.</summary>
public readonly record struct MapRect(float MinX, float MinZ, float MaxX, float MaxZ)
{
    public bool Contains(float x, float z) => x >= MinX && x < MaxX && z >= MinZ && z < MaxZ;
}

/// <summary>Keep areas drop everything outside them; the others drop what is inside.</summary>
public sealed record MapArea(MapRect Rect, bool Keep);
