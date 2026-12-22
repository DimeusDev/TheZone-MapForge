using System.Numerics;

namespace MapForge.Core.Conversion;

/// <summary>
/// The Zone makes every triangle solid, see-through or not. Splitting large leaf cards and dropping
/// the fully transparent pieces keeps drones from hitting thin air.
/// </summary>
internal static class CutOut
{
    private const float LargeTriangle = 4, PieceArea = 0.75f;
    private const int MaxSplits = 24;

    public static Surface Trim(Surface surface, Picture picture)
    {
        var positions = surface.Positions.ToList();
        var normals = surface.Normals.ToList();
        var uvs = surface.Uvs.ToList();
        var indices = new List<int>();

        for (var t = 0; t < surface.Indices.Length; t += 3)
        {
            var (a, b, c) = (surface.Indices[t], surface.Indices[t + 1], surface.Indices[t + 2]);
            var area = surface.FaceNormal(t).Length() / 2;
            if (area < LargeTriangle)
            {
                indices.AddRange([a, b, c]);
                continue;
            }

            var splits = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(area / PieceArea)), 2, MaxSplits);
            var corners = new Dictionary<(int, int), int>();
            for (var j = 0; j < splits; j++)
            for (var i = 0; i < splits - j; i++)
            {
                Add((i, j), (i + 1, j), (i, j + 1));
                if (i + j < splits - 1)
                    Add((i + 1, j), (i + 1, j + 1), (i, j + 1));
            }

            void Add((int, int) p, (int, int) q, (int, int) r)
            {
                if (IsVisible(picture, Uv(p), Uv(q), Uv(r)))
                    indices.AddRange([Corner(p), Corner(q), Corner(r)]);
            }

            T Mix<T>(IReadOnlyList<T> values, (int I, int J) at, Func<T, T, float, T> lerp)
            {
                // a + (b - a) * i/n + (c - a) * j/n, written as two interpolations
                var sum = at.I + at.J;
                return sum == 0 ? values[a] : lerp(values[a], lerp(values[b], values[c], (float)at.J / sum), (float)sum / splits);
            }

            Vector2 Uv((int, int) at) => Mix(uvs, at, Vector2.Lerp);

            int Corner((int, int) at)
            {
                if (corners.TryGetValue(at, out var index))
                    return index;
                var position = Mix(positions, at, Vector3.Lerp);
                var normal = Surface.Direction(Mix(normals, at, Vector3.Lerp));
                var uv = Uv(at);
                positions.Add(position);
                normals.Add(normal);
                uvs.Add(uv);
                return corners[at] = positions.Count - 1;
            }
        }
        return new Surface([.. positions], [.. normals], [.. uvs], [.. indices]).Subset(indices.ToArray());
    }

    private static bool IsVisible(Picture picture, Vector2 a, Vector2 b, Vector2 c)
    {
        var size = new Vector2(picture.Width, picture.Height);
        var min = Vector2.Min(a, Vector2.Min(b, c)) * size;
        var max = Vector2.Max(a, Vector2.Max(b, c)) * size;
        if (max.X - min.X >= picture.Width || max.Y - min.Y >= picture.Height)
            return true;
        for (var y = (int)MathF.Floor(min.Y); y <= max.Y; y++)
        for (var x = (int)MathF.Floor(min.X); x <= max.X; x++)
            if (picture.Alpha(Wrap(x, picture.Width), Wrap(y, picture.Height)) >= 128)
                return true;
        return false;
    }

    private static int Wrap(int value, int size) => (value % size + size) % size;
}
