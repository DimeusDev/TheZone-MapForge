using System.Numerics;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;

namespace MapForge.Core.Conversion;

internal sealed record MeshPart(int MaterialSlot, Surface Surface);

internal sealed record MeshLod(MeshPart[] Parts, int Triangles, Vector3 Min, Vector3 Max);

internal sealed class GameMesh(string?[] materials, List<MeshLod> lods, int fullTriangles)
{
    public string?[] Materials => materials;
    public MeshLod Lod => lods[0];
    public int FullTriangles => fullTriangles;
    public MeshLod? Next => lods.Count > 1 ? lods[1] : null;

    public void StepDown() => lods.RemoveAt(0);

    public Vector3 CentreOf(Placement placement)
    {
        var (min, max) = placement.Spline is { } spline ? SplineBender.Bend(Lod.Parts[0].Surface, spline).Bounds() : (Lod.Min, Lod.Max);
        return Vector3.Transform((min + max) / 2, placement.World);
    }

    public string?[] MaterialsWith(IReadOnlyList<string?> overrides)
    {
        if (overrides.Count == 0)
            return materials;
        var result = new string?[Math.Max(materials.Length, overrides.Count)];
        for (var i = 0; i < result.Length; i++)
            result[i] = overrides.ElementAtOrDefault(i) ?? materials.ElementAtOrDefault(i);
        return result;
    }
}

internal sealed partial class MeshLibrary(GameFiles files, int maxTriangles)
{
    // Below this, the far LODs of simple props (beams, planks) are no longer the same shape.
    private const int SmallestLod = 64;

    private readonly Dictionary<string, GameMesh?> _meshes = [];

    public GameMesh? Get(string path)
    {
        if (!_meshes.TryGetValue(path, out var mesh))
            _meshes[path] = mesh = Read(path);
        return mesh;
    }

    /// <summary>Steps the most expensive meshes down their LODs until everything placed fits the budget.</summary>
    public void FitBudget(IReadOnlyDictionary<string, int> copies, IReadOnlySet<string> foliage, long budget)
    {
        var placed = copies.Select(c => (Path: c.Key, Count: c.Value, Mesh: Get(c.Key)))
            .Where(p => p.Mesh is not null)
            .Select(p => (p.Count, Mesh: p.Mesh!, Floor: p.Count >= 40 || foliage.Contains(p.Path) ? 0.02 : 0.12))
            .ToList();
        var total = placed.Sum(p => (long)p.Count * p.Mesh.Lod.Triangles);

        while (total > budget)
        {
            var best = placed
                .Where(p => p.Mesh.Next is { } next && next.Triangles >= Math.Max(SmallestLod, p.Floor * p.Mesh.FullTriangles))
                .Select(p => (p.Mesh, Saved: (long)p.Count * (p.Mesh.Lod.Triangles - p.Mesh.Next!.Triangles)))
                .Where(p => p.Saved > 0)
                .OrderByDescending(p => p.Saved)
                .FirstOrDefault();
            if (best.Mesh is null)
                break;
            best.Mesh.StepDown();
            total -= best.Saved;
        }
    }

    private GameMesh? Read(string path)
    {
        if (files.Load<UStaticMesh>(path) is not { RenderData.LODs: { } sources } mesh)
            return null;

        var lods = sources.Select(ReadLod).OfType<MeshLod>().ToList();
        if (lods.Count == 0)
            return null;

        var full = lods[0];
        if (!Vegetation().IsMatch(path.AssetName()))
            lods.RemoveAll(lod => !SameShape(full, lod));

        var first = lods.FindIndex(lod => lod.Triangles <= maxTriangles);
        lods.RemoveRange(0, first >= 0 ? first : lods.Count - 1);

        var materials = (mesh.StaticMaterials ?? []).Select(m => m.MaterialInterface.Path()).ToArray();
        return new GameMesh(materials, lods, full.Triangles);
    }

    private static MeshLod? ReadLod(FStaticMeshLODResources lod)
    {
        if (lod is not { PositionVertexBuffer.Verts: { Length: > 0 } vertices, VertexBuffer.UV: { Length: > 0 } attributes, IndexBuffer: { } indexBuffer })
            return null;

        var positions = Array.ConvertAll(vertices, Space.Point);
        var normals = Array.ConvertAll(attributes, a =>
        {
            var n = (CUE4Parse.UE4.Objects.Core.Math.FVector)a.Normal[2];
            return Surface.Direction(new Vector3(n.X, n.Z, n.Y));
        });
        var uvs = Array.ConvertAll(attributes, a => a.UV.Length > 0 ? new Vector2(a.UV[0].U, a.UV[0].V) : default);
        var indices = new int[indexBuffer.Length];
        for (var i = 0; i < indices.Length; i++)
            indices[i] = indexBuffer[i];

        var whole = new Surface(positions, normals, uvs, indices);
        if (FacesInwards(whole))
            whole = whole with { Indices = Surface.Flip(indices) };

        var parts = lod.Sections
            .Where(s => s.NumTriangles > 0)
            .Select(s => new MeshPart(s.MaterialIndex, whole.Subset(whole.Indices.AsSpan(s.FirstIndex, s.NumTriangles * 3))))
            .ToArray();
        var (min, max) = whole.Bounds();
        return parts.Length == 0 ? null : new MeshLod(parts, parts.Sum(p => p.Surface.Triangles), min, max);
    }

    // The axis swap mirrors the mesh, and some meshes were authored mirrored already.
    private static bool FacesInwards(Surface s)
    {
        var inwards = 0;
        for (var i = 0; i + 2 < s.Indices.Length; i += 3)
        {
            var normal = s.Normals[s.Indices[i]] + s.Normals[s.Indices[i + 1]] + s.Normals[s.Indices[i + 2]];
            if (Vector3.Dot(s.FaceNormal(i), normal) < 0)
                inwards++;
        }
        return inwards * 2 > s.Triangles;
    }

    private static bool SameShape(MeshLod full, MeshLod lod)
    {
        var tolerance = Vector3.Max(new Vector3(0.02f), (full.Max - full.Min) * 0.12f);
        var min = Vector3.Abs(lod.Min - full.Min);
        var max = Vector3.Abs(lod.Max - full.Max);
        return min.X <= tolerance.X && min.Y <= tolerance.Y && min.Z <= tolerance.Z
               && max.X <= tolerance.X && max.Y <= tolerance.Y && max.Z <= tolerance.Z;
    }

    [GeneratedRegex("tree|pine|oak|elm|maple|birch|alder|willow|bush|shrub|grass|fern|foliage|plant|cork|spruce|fir_|palm|hedge|ivy|flower|weed", RegexOptions.IgnoreCase)]
    private static partial Regex Vegetation();
}
