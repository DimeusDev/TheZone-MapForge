using System.Numerics;

namespace MapForge.Core.Conversion;

/// <summary>Indexed triangles in glTF space: metres, Y up, counter-clockwise front faces.</summary>
internal sealed record Surface(Vector3[] Positions, Vector3[] Normals, Vector2[] Uvs, int[] Indices)
{
    public int Triangles => Indices.Length / 3;

    public (Vector3 Min, Vector3 Max) Bounds() => Bounds(Matrix4x4.Identity);

    public (Vector3 Min, Vector3 Max) Bounds(Matrix4x4 world)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var position in Positions)
        {
            var p = Vector3.Transform(position, world);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return (min, max);
    }

    /// <summary>The given triangles with only the vertices they use.</summary>
    public Surface Subset(ReadOnlySpan<int> indices)
    {
        var remap = new Dictionary<int, int>();
        var used = new List<int>();
        var result = new int[indices.Length];
        for (var i = 0; i < indices.Length; i++)
        {
            if (!remap.TryGetValue(indices[i], out var n))
            {
                n = used.Count;
                remap.Add(indices[i], n);
                used.Add(indices[i]);
            }
            result[i] = n;
        }
        return new Surface(
            used.Select(i => Positions[i]).ToArray(),
            used.Select(i => Normals[i]).ToArray(),
            used.Select(i => Uvs[i]).ToArray(),
            result);
    }

    public Surface Transform(Matrix4x4 matrix)
    {
        var positions = Array.ConvertAll(Positions, p => Vector3.Transform(p, matrix));
        var normalMatrix = Matrix4x4.Invert(matrix, out var inverse) ? Matrix4x4.Transpose(inverse) : matrix;
        var normals = Array.ConvertAll(Normals, n => Direction(Vector3.TransformNormal(n, normalMatrix)));
        return new Surface(positions, normals, Uvs, matrix.GetDeterminant() < 0 ? Flip(Indices) : Indices);
    }

    /// <summary>World-aligned mapping: each triangle is projected along the axis it faces most.</summary>
    public Surface BoxMapped(float tile)
    {
        var corners = new Dictionary<(int Vertex, int Axis), int>();
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new int[Indices.Length];

        for (var i = 0; i + 2 < Indices.Length; i += 3)
        {
            var face = Vector3.Abs(FaceNormal(i));
            var axis = face.X >= face.Y && face.X >= face.Z ? 0 : face.Y >= face.Z ? 1 : 2;
            for (var c = i; c < i + 3; c++)
            {
                var key = (Indices[c], axis);
                if (!corners.TryGetValue(key, out var n))
                {
                    n = positions.Count;
                    corners.Add(key, n);
                    var p = Positions[Indices[c]];
                    positions.Add(p);
                    normals.Add(Normals[Indices[c]]);
                    uvs.Add(new Vector2(axis == 0 ? p.Z : p.X, axis == 1 ? -p.Z : -p.Y) / tile);
                }
                indices[c] = n;
            }
        }
        return new Surface([.. positions], [.. normals], [.. uvs], indices);
    }

    // The Zone ignores glTF's doubleSided flag.
    public Surface WithBackFaces()
    {
        var count = Positions.Length;
        return new Surface(
            [.. Positions, .. Positions],
            [.. Normals, .. Normals.Select(n => -n)],
            [.. Uvs, .. Uvs],
            [.. Indices, .. Flip(Indices).Select(i => i + count)]);
    }

    public Vector3 FaceNormal(int firstIndex)
    {
        var a = Positions[Indices[firstIndex]];
        return Vector3.Cross(Positions[Indices[firstIndex + 1]] - a, Positions[Indices[firstIndex + 2]] - a);
    }

    public static Surface Merge(IReadOnlyList<Surface> parts)
    {
        if (parts.Count == 1)
            return parts[0];

        var indices = new List<int>(parts.Sum(p => p.Indices.Length));
        var offset = 0;
        foreach (var part in parts)
        {
            foreach (var i in part.Indices)
                indices.Add(i + offset);
            offset += part.Positions.Length;
        }
        return new Surface(
            [.. parts.SelectMany(p => p.Positions)],
            [.. parts.SelectMany(p => p.Normals)],
            [.. parts.SelectMany(p => p.Uvs)],
            [.. indices]);
    }

    public static int[] Flip(int[] indices)
    {
        var flipped = new int[indices.Length];
        for (var i = 0; i + 2 < indices.Length; i += 3)
            (flipped[i], flipped[i + 1], flipped[i + 2]) = (indices[i + 2], indices[i + 1], indices[i]);
        return flipped;
    }

    public static Vector3 Direction(Vector3 v)
    {
        var length = v.Length();
        return length > 1e-12f ? v / length : Vector3.UnitY;
    }
}
