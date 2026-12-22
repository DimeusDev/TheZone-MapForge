using System.Numerics;

namespace MapForge.Core.Conversion;

/// <summary>
/// Mappers lay strips flush on floors. Unreal hides the resulting flicker, The Zone doesn't,
/// so where two different-looking tops share a plane the smaller item moves until they are 1 cm apart.
/// </summary>
internal static class CoplanarFix
{
    private const float Gap = 0.01f, Tie = 0.003f;

    public static void Apply(List<Placement> placements, MeshLibrary meshes)
    {
        var looks = new Dictionary<string, int>();
        var items = new List<(int Index, Vector3 Min, Vector3 Max, float Area, int Look)>();
        for (var i = 0; i < placements.Count; i++)
        {
            var placement = placements[i];
            if (placement.Spline is not null || meshes.Get(placement.Mesh) is not { } mesh || !IsUpright(placement.World))
                continue;
            var (min, max) = WorldBounds(mesh.Lod, placement.World);
            var look = string.Join('|', mesh.MaterialsWith(placement.Overrides));
            if (!looks.TryGetValue(look, out var id))
                looks[look] = id = looks.Count;
            items.Add((i, min, max, (max.X - min.X) * (max.Z - min.Z), id));
        }
        items.Sort((a, b) => a.Max.Y.CompareTo(b.Max.Y));

        var moves = new Dictionary<int, float>();
        for (var i = 0; i < items.Count; i++)
        for (var j = i + 1; j < items.Count && items[j].Max.Y - items[i].Max.Y < Gap; j++)
        {
            var (a, b) = (items[i], items[j]);
            if (a.Look == b.Look
                || Math.Min(a.Max.X, b.Max.X) - Math.Max(a.Min.X, b.Min.X) <= Gap
                || Math.Min(a.Max.Z, b.Max.Z) - Math.Max(a.Min.Z, b.Min.Z) <= Gap)
                continue;

            var (small, large) = a.Area <= b.Area ? (a, b) : (b, a);
            var above = small.Max.Y - large.Max.Y;
            var move = above > -Tie ? Gap - above : -Gap - above;
            if (Math.Abs(move) > Math.Abs(moves.GetValueOrDefault(small.Index)))
                moves[small.Index] = move;
        }

        foreach (var (index, move) in moves)
            placements[index] = placements[index] with { World = placements[index].World * Matrix4x4.CreateTranslation(0, move, 0) };
    }

    // One of the mesh's own axes points straight up.
    private static bool IsUpright(Matrix4x4 m) =>
        IsVertical(m.M11, m.M12, m.M13) || IsVertical(m.M21, m.M22, m.M23) || IsVertical(m.M31, m.M32, m.M33);

    private static bool IsVertical(float x, float y, float z) =>
        Math.Abs(y) > 0.999f * new Vector3(x, y, z).Length();

    private static (Vector3 Min, Vector3 Max) WorldBounds(MeshLod lod, Matrix4x4 world)
    {
        var centre = Vector3.Transform((lod.Min + lod.Max) / 2, world);
        var half = (lod.Max - lod.Min) / 2;
        var reach = Vector3.Abs(new Vector3(world.M11, world.M12, world.M13)) * half.X
                    + Vector3.Abs(new Vector3(world.M21, world.M22, world.M23)) * half.Y
                    + Vector3.Abs(new Vector3(world.M31, world.M32, world.M33)) * half.Z;
        return (centre - reach, centre + reach);
    }
}
