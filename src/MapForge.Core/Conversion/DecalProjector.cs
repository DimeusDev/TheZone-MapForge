using System.Numerics;

namespace MapForge.Core.Conversion;

/// <summary>
/// glTF has no projected decals, so each one is cut out of the surfaces inside its box and laid just above them.
/// </summary>
internal sealed class DecalProjector(IEnumerable<Surface> surfaces)
{
    private const float Lift = 0.012f;

    private readonly List<(Surface Surface, Vector3 Min, Vector3 Max)> _surfaces =
        surfaces.Select(s => { var (min, max) = s.Bounds(); return (s, min, max); }).ToList();

    public Surface? Project(DecalPlacement decal)
    {
        // Unreal projects along local X; the box is -1..1 on each axis.
        var half = decal.HalfSize * Space.Centimetre;
        return Cut(Box(half.X))
               // Meshes here can be a simpler LOD than the one the decal was placed on, so look a little deeper.
               ?? Cut(Box(half.X * 4));

        Matrix4x4 Box(float depth) => Matrix4x4.CreateScale(depth, half.Z, half.Y) * decal.World;
    }

    private Surface? Cut(Matrix4x4 box)
    {
        if (!Matrix4x4.Invert(box, out var toBox))
            return null;

        var centre = box.Translation;
        var reach = Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX, box))
                    + Vector3.Abs(Vector3.TransformNormal(Vector3.UnitY, box))
                    + Vector3.Abs(Vector3.TransformNormal(Vector3.UnitZ, box));
        var axis = Surface.Direction(Vector3.TransformNormal(Vector3.UnitX, box));

        var facing = new List<(Vector3[] Polygon, Vector3 Normal)>();
        var away = new List<(Vector3[] Polygon, Vector3 Normal)>();
        float facingArea = 0, awayArea = 0;

        foreach (var (surface, min, max) in _surfaces)
        {
            if (!Overlaps(min, max, centre - reach, centre + reach))
                continue;
            for (var i = 0; i < surface.Indices.Length; i += 3)
            {
                var a = surface.Positions[surface.Indices[i]];
                var b = surface.Positions[surface.Indices[i + 1]];
                var c = surface.Positions[surface.Indices[i + 2]];
                if (!Overlaps(Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)), centre - reach, centre + reach))
                    continue;

                var normal = Surface.Direction(Vector3.Cross(b - a, c - a));
                var angle = Vector3.Dot(normal, axis);
                if (Math.Abs(angle) < 0.5f)
                    continue;

                var polygon = Clip([Vector3.Transform(a, toBox), Vector3.Transform(b, toBox), Vector3.Transform(c, toBox)]);
                if (polygon.Length < 3)
                    continue;
                (angle < 0 ? facing : away).Add((polygon, normal));
                (angle < 0 ? ref facingArea : ref awayArea) += Area(polygon, box);
            }
        }

        var front = facingArea * 1.05f >= awayArea;
        var picked = front ? facing : away;
        return picked.Count == 0 ? null : Build(picked, box, front ? 1 : -1);
    }

    private static Surface Build(List<(Vector3[] Polygon, Vector3 Normal)> polygons, Matrix4x4 box, float side)
    {
        var known = new Dictionary<(Vector3, Vector3), int>();
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();

        foreach (var (polygon, normal) in polygons)
        {
            var corners = polygon.Select(p =>
            {
                var position = Vector3.Transform(p, box) + normal * Lift;
                var key = (Round(position, 1000), Round(normal, 100));
                if (known.TryGetValue(key, out var n))
                    return n;
                positions.Add(position);
                normals.Add(normal);
                uvs.Add(new Vector2(1 + side * p.Y, 1 + p.Z) / 2);
                return known[key] = positions.Count - 1;
            }).ToArray();
            for (var i = 1; i < corners.Length - 1; i++)
                indices.AddRange([corners[0], corners[i], corners[i + 1]]);
        }
        return new Surface([.. positions], [.. normals], [.. uvs], [.. indices]);
    }

    private static Vector3[] Clip(Vector3[] polygon)
    {
        for (var axis = 0; axis < 3 && polygon.Length >= 3; axis++)
            polygon = ClipSide(ClipSide(polygon, axis, 1), axis, -1);
        return polygon;
    }

    private static Vector3[] ClipSide(Vector3[] polygon, int axis, int sign)
    {
        if (polygon.All(p => sign * p[axis] <= 1))
            return polygon;
        var result = new List<Vector3>();
        for (var i = 0; i < polygon.Length; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Length];
            var da = sign * a[axis] - 1;
            var db = sign * b[axis] - 1;
            if (da <= 0)
                result.Add(a);
            if (da <= 0 != db <= 0)
                result.Add(Vector3.Lerp(a, b, da / (da - db)));
        }
        return [.. result];
    }

    private static float Area(Vector3[] polygon, Matrix4x4 box)
    {
        var area = Vector3.Zero;
        for (var i = 1; i < polygon.Length - 1; i++)
            area += Vector3.Cross(
                Vector3.TransformNormal(polygon[i] - polygon[0], box),
                Vector3.TransformNormal(polygon[i + 1] - polygon[0], box));
        return area.Length() / 2;
    }

    private static bool Overlaps(Vector3 minA, Vector3 maxA, Vector3 minB, Vector3 maxB) =>
        minA.X <= maxB.X && minA.Y <= maxB.Y && minA.Z <= maxB.Z
        && maxA.X >= minB.X && maxA.Y >= minB.Y && maxA.Z >= minB.Z;

    private static Vector3 Round(Vector3 v, float scale) =>
        new(MathF.Round(v.X * scale), MathF.Round(v.Y * scale), MathF.Round(v.Z * scale));
}
