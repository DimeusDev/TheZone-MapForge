using System.Numerics;

namespace MapForge.Core.Conversion;

/// <summary>Objects stay or go whole, by where their centre is. Only the terrain is cut along the edges.</summary>
internal sealed class Crop
{
    private readonly IReadOnlyList<MapArea> _areas;
    private readonly List<MapRect> _kept = [];

    public Crop(IReadOnlyList<MapArea> areas)
    {
        _areas = areas;
        float[] xs = [float.NegativeInfinity, .. areas.SelectMany(a => new[] { a.Rect.MinX, a.Rect.MaxX }).Distinct().Order(), float.PositiveInfinity];
        float[] zs = [float.NegativeInfinity, .. areas.SelectMany(a => new[] { a.Rect.MinZ, a.Rect.MaxZ }).Distinct().Order(), float.PositiveInfinity];
        for (var z = 0; z + 1 < zs.Length; z++)
        for (var x = 0; x + 1 < xs.Length; x++)
        {
            if (!Contains(Middle(xs[x], xs[x + 1]), Middle(zs[z], zs[z + 1])))
                continue;
            if (_kept.Count > 0 && _kept[^1] is var last && last.MaxX == xs[x] && last.MinZ == zs[z])
                _kept[^1] = last with { MaxX = xs[x + 1] };
            else
                _kept.Add(new MapRect(xs[x], zs[z], xs[x + 1], zs[z + 1]));
        }

        static float Middle(float a, float b) =>
            float.IsInfinity(a) ? float.IsInfinity(b) ? 0 : b - 1 : float.IsInfinity(b) ? a + 1 : (a + b) / 2;
    }

    public bool Contains(Vector3 point) => Contains(point.X, point.Z);

    private bool Contains(float x, float z)
    {
        var kept = !_areas.Any(a => a.Keep);
        foreach (var area in _areas)
        {
            if (!area.Rect.Contains(x, z))
                continue;
            if (!area.Keep)
                return false;
            kept = true;
        }
        return kept;
    }

    public Surface? Cut(Surface surface)
    {
        if (_areas.Count == 0)
            return surface;

        var (min, max) = surface.Bounds();
        var parts = new List<Surface>();
        foreach (var rect in _kept)
        {
            if (min.X >= rect.MaxX || max.X <= rect.MinX || min.Z >= rect.MaxZ || max.Z <= rect.MinZ)
                continue;
            var part = surface;
            if (min.X < rect.MinX)
                part = Clip(part, p => p.X - rect.MinX);
            if (max.X > rect.MaxX)
                part = Clip(part, p => rect.MaxX - p.X);
            if (min.Z < rect.MinZ)
                part = Clip(part, p => p.Z - rect.MinZ);
            if (max.Z > rect.MaxZ)
                part = Clip(part, p => rect.MaxZ - p.Z);
            if (part.Triangles > 0)
                parts.Add(part);
        }
        return parts.Count == 0 ? null : Surface.Merge(parts);
    }

    // Keeps the side where the distance is positive.
    private static Surface Clip(Surface surface, Func<Vector3, float> distance)
    {
        var distances = Array.ConvertAll(surface.Positions, p => distance(p));
        var positions = surface.Positions.ToList();
        var normals = surface.Normals.ToList();
        var uvs = surface.Uvs.ToList();
        var indices = new List<int>(surface.Indices.Length);
        var cuts = new Dictionary<(int, int), int>();
        Span<int> polygon = stackalloc int[4];

        for (var t = 0; t < surface.Indices.Length; t += 3)
        {
            var count = 0;
            for (var c = 0; c < 3; c++)
            {
                var (a, b) = (surface.Indices[t + c], surface.Indices[t + (c + 1) % 3]);
                if (distances[a] >= 0)
                    polygon[count++] = a;
                if (distances[a] >= 0 != distances[b] >= 0)
                    polygon[count++] = CutEdge(Math.Min(a, b), Math.Max(a, b));
            }
            for (var i = 2; i < count; i++)
                indices.AddRange([polygon[0], polygon[i - 1], polygon[i]]);
        }
        return new Surface([.. positions], [.. normals], [.. uvs], []).Subset([.. indices]);

        int CutEdge(int a, int b)
        {
            if (cuts.TryGetValue((a, b), out var index))
                return index;
            var at = distances[a] / (distances[a] - distances[b]);
            positions.Add(Vector3.Lerp(positions[a], positions[b], at));
            normals.Add(Surface.Direction(Vector3.Lerp(normals[a], normals[b], at)));
            uvs.Add(Vector2.Lerp(uvs[a], uvs[b], at));
            return cuts[(a, b)] = positions.Count - 1;
        }
    }
}
