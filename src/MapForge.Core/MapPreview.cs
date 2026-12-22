using System.Numerics;
using MapForge.Core.Conversion;

namespace MapForge.Core;

/// <summary>A material as the map uses it. <paramref name="Image"/> is a small PNG or JPEG of its texture.</summary>
public sealed record MapTexture(string Name, byte[] Image);

/// <param name="Pixels">RGBA, premultiplied.</param>
/// <param name="Textures">Which of the preview's textures each pixel shows, or -1.</param>
public sealed record TopView(MapRect Area, int Width, int Height, byte[] Pixels, int[] Textures);

/// <summary>A light version of a map, to look at from above before converting it.</summary>
public sealed class MapPreview
{
    private const int TextureSize = 128, MeshTriangles = 1_500, TerrainTriangles = 150_000;
    private static readonly Vector3 Sun = Vector3.Normalize(new Vector3(0.5f, 1, 0.35f));

    private readonly List<Piece> _pieces = [];
    private readonly List<MapTexture> _textures = [];
    private readonly List<Mipmaps> _pictures = [];

    public IReadOnlyList<MapTexture> Textures => _textures;
    public Vector2 Spawn { get; }

    /// <summary>The part of the map that is flown, without the far scenery.</summary>
    public MapRect Focus { get; }

    private MapPreview(UncrashedMap map, GameFiles files, IProgress<ConversionProgress>? progress, CancellationToken cancel)
    {
        var glb = new GlbWriter();
        var materials = new MaterialBank(files, glb, TextureSize, 4);
        var meshes = new MeshLibrary(files, MeshTriangles);
        var scene = new MapScene(map, files, materials, p => progress?.Report(new("Reading the map", 0.05 + 0.25 * p)), cancel);
        var indices = new Dictionary<int, int>();
        var areas = new List<float>();
        var meshCount = scene.Placements.DistinctBy(p => p.Mesh).Count();
        var opened = new HashSet<string>();

        foreach (var placement in scene.Placements)
        {
            cancel.ThrowIfCancellationRequested();
            if (opened.Add(placement.Mesh))
                progress?.Report(new("Loading objects and textures", 0.3 + 0.55 * opened.Count / meshCount));
            if (meshes.Get(placement.Mesh) is not { } mesh)
                continue;
            var names = mesh.MaterialsWith(placement.Overrides);
            var vegetation = scene.IsVegetation(placement, mesh);
            var centre = mesh.CentreOf(placement);
            foreach (var part in mesh.Lod.Parts)
            {
                var path = names.ElementAtOrDefault(part.MaterialSlot);
                var material = materials.Get(path);
                if (material.Hidden)
                    continue;

                var (surface, world) = (part.Surface, placement.World);
                if (placement.Spline is { } spline)
                    surface = SplineBender.Bend(surface, spline);
                if ((material.WorldTile ?? (placement.Triplanar ? materials.TriplanarTile(path) : null)) is { } tile)
                    (surface, world) = (surface.Transform(world).BoxMapped(tile), Matrix4x4.Identity);
                Add(new Piece(surface, world, centre, Texture(path?.AssetName() ?? "none", material), placement.Scenery, placement.RaceGate, vegetation));
            }
        }

        progress?.Report(new("Building terrain", 0.85));
        var focus = scene.FlownArea();
        foreach (var landscape in scene.Landscapes)
        {
            cancel.ThrowIfCancellationRequested();
            var looks = new TerrainMaterials(materials, landscape);
            foreach (var mesh in landscape.Build(focus ?? landscape.Centre(), TerrainTriangles))
            foreach (var (surface, material) in looks.Split(mesh))
                Add(new Piece(surface, Matrix4x4.Identity, null, Texture(glb.NameOf(material.Index), material), false, false, false));
        }

        progress?.Report(new("Preparing textures", 0.95));
        foreach (var decal in scene.Decals.Select(d => d.Material).Distinct())
            if (materials.Decal(decal) is { } material)
                Texture(glb.NameOf(material.Index), material);

        var order = Enumerable.Range(0, _textures.Count).OrderByDescending(i => areas[i]).ToArray();
        var rank = new int[order.Length];
        for (var i = 0; i < order.Length; i++)
            rank[order[i]] = i;
        _textures = [.. order.Select(i => _textures[i])];
        _pictures = [.. order.Select(i => _pictures[i])];
        _pieces = _pieces.ConvertAll(p => p with { Texture = rank[p.Texture] });

        var spawn = scene.Spawn().World.Translation;
        Spawn = new Vector2(spawn.X, spawn.Z);
        var (min, max) = focus ?? (Spawn - new Vector2(100), Spawn + new Vector2(100));
        Focus = new MapRect(min.X, min.Y, max.X, max.Y);

        int Texture(string name, ZoneMaterial material)
        {
            if (indices.TryGetValue(material.Index, out var index))
                return index;
            var image = glb.AlbedoOf(material.Index);
            _textures.Add(new MapTexture(name, image));
            _pictures.Add(new Mipmaps(Picture.FromBytes(image)!));
            areas.Add(0);
            return indices[material.Index] = _textures.Count - 1;
        }

        void Add(Piece piece)
        {
            _pieces.Add(piece);
            var size = piece.Max - piece.Min;
            areas[piece.Texture] += size.X * size.Z + size.X * size.Y + size.Y * size.Z;
        }
    }

    public static MapPreview Load(UncrashedMap map, string paksFolder, IProgress<ConversionProgress>? progress = null, CancellationToken cancel = default)
    {
        progress?.Report(new("Opening Uncrashed", 0));
        using var files = new GameFiles(paksFolder);
        return new MapPreview(map, files, progress, cancel);
    }

    /// <summary>Shows an image file in place of a texture, or the game's own when the file is null.</summary>
    /// <returns>False when the file isn't a readable image.</returns>
    public bool Replace(MapTexture texture, string? file)
    {
        var picture = file is null ? Picture.FromBytes(texture.Image) : Picture.FromFile(file)?.Fit(TextureSize);
        if (picture is null)
            return false;
        _pictures[_textures.IndexOf(texture)] = new Mipmaps(picture);
        return true;
    }

    /// <summary>Draws the map from above. What the options cut away is faded and never hides what stays.</summary>
    public TopView Render(MapRect area, int width, int height, ConversionOptions options, CancellationToken cancel = default)
    {
        var crop = new Crop(options.Areas);
        var visible = _pieces.Where(p =>
            p.Max.X >= area.MinX && p.Min.X <= area.MaxX && p.Max.Z >= area.MinZ && p.Min.Z <= area.MaxZ
            && (options.Scenery || !p.Scenery)
            && (options.RaceGates || !p.RaceGate)
            && (options.Vegetation || !p.Vegetation));

        var result = new Canvas(area, width, height);
        Parallel.ForEach(visible,
            new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) },
            () => new Canvas(area, width, height),
            (piece, _, canvas) =>
            {
                var kept = piece.Centre is not { } centre ? crop.Cut(piece.Surface) : crop.Contains(centre) ? piece.Surface : null;
                if (kept != piece.Surface)
                    canvas.Draw(piece.Surface, piece.World, piece.Texture, _pictures[piece.Texture], removed: true);
                if (kept is not null)
                    canvas.Draw(kept, piece.World, piece.Texture, _pictures[piece.Texture], removed: false);
                return canvas;
            },
            canvas =>
            {
                lock (result)
                    result.Merge(canvas);
            });
        return new TopView(area, width, height, result.Pixels, result.Textures);
    }

    /// <param name="Centre">Null for terrain, which is cut instead of dropped whole.</param>
    private sealed record Piece(Surface Surface, Matrix4x4 World, Vector3? Centre, int Texture, bool Scenery, bool RaceGate, bool Vegetation)
    {
        private readonly (Vector3 Min, Vector3 Max) _bounds = Surface.Bounds(World);
        public Vector3 Min => _bounds.Min;
        public Vector3 Max => _bounds.Max;
    }

    private sealed class Mipmaps
    {
        private readonly List<Picture> _levels;

        public Mipmaps(Picture picture)
        {
            _levels = [picture];
            while (Math.Max(_levels[^1].Width, _levels[^1].Height) > 1)
                _levels.Add(_levels[^1].Resize(Math.Max(1, _levels[^1].Width / 2), Math.Max(1, _levels[^1].Height / 2)));
        }

        public int Texels => _levels[0].Width * _levels[0].Height;

        public Picture Level(float texelsPerPixel) =>
            _levels[texelsPerPixel > 1 ? Math.Min((int)(MathF.Log2(texelsPerPixel) / 2 + 0.5f), _levels.Count - 1) : 0];
    }

    private sealed class Canvas(MapRect area, int width, int height)
    {
        private const float Beneath = 10_000;

        private readonly float[] _heights = Filled(width * height, float.NegativeInfinity);
        private readonly Vector2 _origin = new(area.MinX, area.MinZ);
        private readonly Vector2 _scale = new(width / (area.MaxX - area.MinX), height / (area.MaxZ - area.MinZ));

        public byte[] Pixels { get; } = new byte[width * height * 4];
        public int[] Textures { get; } = Filled(width * height, -1);

        public void Draw(Surface surface, Matrix4x4 world, int texture, Mipmaps mipmaps, bool removed)
        {
            var points = Array.ConvertAll(surface.Positions, p => Vector3.Transform(p, world));
            for (var t = 0; t < surface.Indices.Length; t += 3)
            {
                var (i, j, k) = (surface.Indices[t], surface.Indices[t + 1], surface.Indices[t + 2]);
                var (a, b, c) = (Pixel(points[i]), Pixel(points[j]), Pixel(points[k]));
                var area = Cross(b - a, c - a);
                if (Math.Abs(area) < 1e-6f)
                    continue;

                var left = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5f));
                var right = Math.Min(width - 1, (int)MathF.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5f));
                var top = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5f));
                var bottom = Math.Min(height - 1, (int)MathF.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5f));
                if (left > right || top > bottom)
                    continue;

                var (ta, tb, tc) = (surface.Uvs[i], surface.Uvs[j], surface.Uvs[k]);
                var picture = mipmaps.Level(Math.Abs(Cross(tb - ta, tc - ta) / area) * mipmaps.Texels);
                var normal = Surface.Direction(Vector3.Cross(points[j] - points[i], points[k] - points[i]));
                var light = 0.45f + 0.65f * Math.Max(0, Vector3.Dot(normal.Y < 0 ? -normal : normal, Sun));
                if (removed)
                    light *= 0.25f;

                for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    var wb = Cross(p - a, c - a) / area;
                    var wc = Cross(b - a, p - a) / area;
                    var wa = 1 - wb - wc;
                    if (wa < 0 || wb < 0 || wc < 0)
                        continue;
                    var at = y * width + x;
                    var elevation = points[i].Y * wa + points[j].Y * wb + points[k].Y * wc - (removed ? Beneath : 0);
                    if (elevation <= _heights[at])
                        continue;

                    var uv = ta * wa + tb * wb + tc * wc;
                    var texel = (Wrap(uv.Y, picture.Height) * picture.Width + Wrap(uv.X, picture.Width)) * 4;
                    if (picture.Pixels[texel + 3] < 100)
                        continue;
                    _heights[at] = elevation;
                    Textures[at] = texture;
                    Picture.Write(Pixels, at * 4, picture.Rgb(texel) * light);
                    Pixels[at * 4 + 3] = 255;
                }
            }
        }

        public void Merge(Canvas other)
        {
            for (var i = 0; i < _heights.Length; i++)
            {
                if (other._heights[i] <= _heights[i])
                    continue;
                _heights[i] = other._heights[i];
                Textures[i] = other.Textures[i];
                other.Pixels.AsSpan(i * 4, 4).CopyTo(Pixels.AsSpan(i * 4));
            }
        }

        private Vector2 Pixel(Vector3 point) => (new Vector2(point.X, point.Z) - _origin) * _scale;

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        private static int Wrap(float uv, int size) => Math.Clamp((int)((uv - MathF.Floor(uv)) * size), 0, size - 1);

        private static T[] Filled<T>(int length, T value)
        {
            var array = new T[length];
            Array.Fill(array, value);
            return array;
        }
    }
}
