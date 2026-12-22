using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace MapForge.Core.Conversion;

/// <summary>A landscape's height grid, in metres, and how strongly each layer is painted on it.</summary>
internal sealed class Landscape
{
    // Components per terrain mesh, each way.
    private const int BlocksPerMesh = 4;

    private readonly float[,] _heights;
    private readonly bool[,] _present;
    private readonly int _quads;
    private readonly Vector2 _origin, _spacing;

    public Dictionary<string, byte[,]> Layers { get; } = [];
    public string? Material { get; }

    public Landscape(GameFiles files, LevelReader levels, ALandscapeProxy landscape)
    {
        var components = landscape.LandscapeComponents.Select(c => c.Load()).OfType<ULandscapeComponent>().ToList();
        if (components.Count == 0)
            throw new InvalidDataException("The landscape has no components.");

        Material = files.Get<FPackageIndex>(landscape, "LandscapeMaterial").Path();
        _quads = landscape.ComponentSizeQuads;
        var minX = components.Min(c => c.SectionBaseX);
        var minY = components.Min(c => c.SectionBaseY);
        var width = components.Max(c => c.SectionBaseX) - minX + _quads + 1;
        var height = components.Max(c => c.SectionBaseY) - minY + _quads + 1;
        _heights = new float[height, width];
        _present = new bool[(height - 1) / _quads, (width - 1) / _quads];

        var root = files.Get<FPackageIndex>(landscape, "RootComponent")?.Load();
        var location = root is null ? new FVector(0, 0, 0) : files.Get(root, "RelativeLocation", new FVector(0, 0, 0));
        // The flat base levels don't store their scale. It is the 1.28 m per quad of the others.
        var scale = root is null ? new FVector(128, 128, 128) : files.Get(root, "RelativeScale3D", new FVector(128, 128, 128));
        _origin = new Vector2(location.X + minX * scale.X, location.Y + minY * scale.Y) * Space.Centimetre;
        _spacing = new Vector2(scale.X, scale.Y) * Space.Centimetre;

        var texels = Texels(_quads, landscape.SubsectionSizeQuads, landscape.NumSubsections);
        var textures = new Dictionary<UTexture2D, Picture?>();
        Picture? Read(UTexture2D? texture)
        {
            if (texture is null)
                return null;
            if (!textures.TryGetValue(texture, out var picture))
                textures[texture] = picture = Picture.FromTexture(texture, int.MaxValue);
            return picture;
        }

        foreach (var component in components)
        {
            var row = component.SectionBaseY - minY;
            var column = component.SectionBaseX - minX;
            if (Read(component.GetHeightmap()) is not { } map)
                continue;

            _present[row / _quads, column / _quads] = true;
            var bias = component.HeightmapScaleBias;
            Copy(map, (int)MathF.Round(bias.Z * map.Width), (int)MathF.Round(bias.W * map.Height), (r, c, i) =>
                _heights[row + r, column + c] =
                    ((((map.Pixels[i] << 8) | map.Pixels[i + 1]) - 32768) / 128f * scale.Z + location.Z) * Space.Centimetre);

            var weightBias = component.WeightmapScaleBias;
            var weightmaps = component.GetWeightmapTextures();
            foreach (var allocation in component.GetWeightmapLayerAllocations())
            {
                if (Read(weightmaps.ElementAtOrDefault(allocation.WeightmapTextureIndex)) is not { } weights
                    || levels.LayerName(allocation.LayerInfo.Path()) is not { } layer)
                    continue;
                if (!Layers.TryGetValue(layer, out var grid))
                    Layers[layer] = grid = new byte[height, width];
                Copy(weights, (int)MathF.Round(weightBias.Z * weights.Width - 0.5f), (int)MathF.Round(weightBias.W * weights.Height - 0.5f),
                    (r, c, i) => grid[row + r, column + c] = weights.Pixels[i + allocation.WeightmapTextureChannel]);
            }
        }

        void Copy(Picture from, int left, int top, Action<int, int, int> set)
        {
            if (left < 0 || top < 0 || left + texels[^1] >= from.Width || top + texels[^1] >= from.Height)
                return;
            for (var r = 0; r <= _quads; r++)
            for (var c = 0; c <= _quads; c++)
                set(r, c, ((top + texels[r]) * from.Width + left + texels[c]) * 4);
        }
    }

    public (Vector2 Min, Vector2 Max) Centre()
    {
        var centre = _origin + new Vector2(_heights.GetLength(1), _heights.GetLength(0)) * _spacing / 2;
        return (centre - new Vector2(100), centre + new Vector2(100));
    }

    /// <summary>The layer painted strongest at a point, if any.</summary>
    public string? DominantLayer(Vector3 point)
    {
        var column = Math.Clamp((int)MathF.Round((point.X - _origin.X) / _spacing.X), 0, _heights.GetLength(1) - 1);
        var row = Math.Clamp((int)MathF.Round((point.Z - _origin.Y) / _spacing.Y), 0, _heights.GetLength(0) - 1);
        string? best = null;
        byte strongest = 0;
        foreach (var (name, weights) in Layers)
            if (weights[row, column] > strongest)
                (best, strongest) = (name, weights[row, column]);
        return best;
    }

    /// <summary>
    /// Triangulates the terrain: each block gets the coarsest grid that stays close enough to the real heights,
    /// more loosely the further it is from where the map is flown.
    /// </summary>
    public List<Surface> Build((Vector2 Min, Vector2 Max) focus, int maxTriangles)
    {
        var steps = Steps(_quads);
        var errors = new float[_present.GetLength(0), _present.GetLength(1)][];
        Parallel.For(0, errors.GetLength(0), y =>
        {
            for (var x = 0; x < errors.GetLength(1); x++)
                if (_present[y, x])
                    errors[y, x] = steps.Select(step => Error(y, x, step)).ToArray();
        });

        int[,] chosen;
        for (float near = 0.1f, falloff = 0.01f; ; near *= 1.6f, falloff *= 1.6f)
        {
            chosen = Choose(near, falloff, out var triangles);
            if (triangles <= maxTriangles || near > 50)
                break;
        }

        var meshes = new List<Surface>();
        for (var y = 0; y < errors.GetLength(0); y += BlocksPerMesh)
        for (var x = 0; x < errors.GetLength(1); x += BlocksPerMesh)
        {
            var blocks = new List<Surface>();
            for (var by = y; by < Math.Min(y + BlocksPerMesh, errors.GetLength(0)); by++)
            for (var bx = x; bx < Math.Min(x + BlocksPerMesh, errors.GetLength(1)); bx++)
                if (chosen[by, bx] > 0)
                    blocks.Add(Block(by, bx, chosen));
            if (blocks.Count > 0)
                meshes.Add(Surface.Merge(blocks));
        }
        return meshes;

        int[,] Choose(float near, float falloff, out int triangles)
        {
            var result = new int[errors.GetLength(0), errors.GetLength(1)];
            triangles = 0;
            for (var y = 0; y < result.GetLength(0); y++)
            for (var x = 0; x < result.GetLength(1); x++)
            {
                if (!_present[y, x])
                    continue;
                var centre = _origin + new Vector2(x + 0.5f, y + 0.5f) * _quads * _spacing;
                var distance = Vector2.Distance(centre, Vector2.Clamp(centre, focus.Min, focus.Max));
                var fit = Array.FindIndex(errors[y, x], e => e <= near + falloff * distance);
                result[y, x] = steps[fit >= 0 ? fit : ^1];
                var across = Lines(result[y, x]) - 1;
                triangles += across * across * 2;
            }
            return result;
        }
    }

    private float Error(int blockY, int blockX, int step)
    {
        float worst = 0;
        for (var y = 0; y <= _quads; y++)
        for (var x = 0; x <= _quads; x++)
        {
            var (row, below) = Cell(y, step);
            var (column, right) = Cell(x, step);
            float H(int r, int c) => _heights[blockY * _quads + r, blockX * _quads + c];
            var fx = (float)(x - column) / (right - column);
            var fy = (float)(y - row) / (below - row);
            var shown = float.Lerp(
                float.Lerp(H(row, column), H(row, right), fx),
                float.Lerp(H(below, column), H(below, right), fx), fy);
            worst = Math.Max(worst, Math.Abs(shown - H(y, x)));
        }
        return worst;
    }

    private Surface Block(int blockY, int blockX, int[,] steps)
    {
        var step = steps[blockY, blockX];
        var side = Lines(step);
        var positions = new Vector3[side * side];
        var normals = new Vector3[side * side];
        for (var r = 0; r < side; r++)
        for (var c = 0; c < side; c++)
        {
            var (y, x) = (Math.Min(r * step, _quads), Math.Min(c * step, _quads));
            var (row, column) = (blockY * _quads + y, blockX * _quads + x);
            positions[r * side + c] = new Vector3(
                _origin.X + column * _spacing.X,
                EdgeHeight(blockY, blockX, y, x, steps),
                _origin.Y + row * _spacing.Y);
            normals[r * side + c] = Normal(row, column);
        }

        var indices = new List<int>((side - 1) * (side - 1) * 6);
        for (var r = 0; r < side - 1; r++)
        for (var c = 0; c < side - 1; c++)
        {
            var i = r * side + c;
            indices.AddRange([i, i + side, i + 1, i + 1, i + side, i + side + 1]);
        }
        return new Surface(positions, normals, new Vector2[positions.Length], [.. indices]);
    }

    // Where a neighbour is coarser, this block's edge follows the neighbour's straight lines so no crack opens.
    private float EdgeHeight(int blockY, int blockX, int row, int column, int[,] steps)
    {
        int Step(int y, int x) => y >= 0 && x >= 0 && y < steps.GetLength(0) && x < steps.GetLength(1) ? steps[y, x] : 0;
        float H(int r, int c) => _heights[blockY * _quads + r, blockX * _quads + c];

        if (column == 0 || column == _quads)
        {
            var step = Step(blockY, blockX + (column == 0 ? -1 : 1));
            if (step > 0)
            {
                var (start, end) = Cell(row, step);
                return float.Lerp(H(start, column), H(end, column), (float)(row - start) / (end - start));
            }
        }
        if (row == 0 || row == _quads)
        {
            var step = Step(blockY + (row == 0 ? -1 : 1), blockX);
            if (step > 0)
            {
                var (start, end) = Cell(column, step);
                return float.Lerp(H(row, start), H(row, end), (float)(column - start) / (end - start));
            }
        }
        return H(row, column);
    }

    private Vector3 Normal(int row, int column)
    {
        float Slope(int r0, int c0, int r1, int c1, float spacing)
        {
            (r0, r1) = (Math.Max(r0, 0), Math.Min(r1, _heights.GetLength(0) - 1));
            (c0, c1) = (Math.Max(c0, 0), Math.Min(c1, _heights.GetLength(1) - 1));
            return (_heights[r1, c1] - _heights[r0, c0]) / ((r1 - r0 + c1 - c0) * spacing);
        }
        return Vector3.Normalize(new Vector3(
            -Slope(row, column - 1, row, column + 1, _spacing.X),
            1,
            -Slope(row - 1, column, row + 1, column, _spacing.Y)));
    }

    // Each subsection stores its own copy of the edge it shares with the next.
    private static int[] Texels(int quads, int subsectionQuads, int subsections) =>
        Enumerable.Range(0, quads + 1)
            .Select(q => q + Math.Min(q / subsectionQuads, subsections - 1))
            .ToArray();

    // Halving steps, so every coarse grid line is also a fine one. The last cell of a block can be narrower.
    private static int[] Steps(int quads)
    {
        var steps = new List<int> { 1 };
        while (steps[0] < quads)
            steps.Insert(0, steps[0] * 2);
        return [.. steps];
    }

    private int Lines(int step) => (_quads + step - 1) / step + 1;

    private (int Start, int End) Cell(int at, int step)
    {
        var start = Math.Min(at, _quads - 1) / step * step;
        return (start, Math.Min(start + step, _quads));
    }
}
