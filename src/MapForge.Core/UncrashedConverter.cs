using System.Numerics;
using System.Text.Json;
using MapForge.Core.Conversion;

namespace MapForge.Core;

public sealed record ConversionProgress(string Stage, double Fraction);

/// <param name="MissingItems">Placed items this version of the game no longer has.</param>
public sealed record ConversionResult(string Folder, int MissingItems);

public sealed class UncrashedConverter
{
    private const float ChunkSize = 48;
    private const int MergeBelow = 600, MergeAtMost = 150_000;

    private readonly UncrashedMap _map;
    private readonly ConversionOptions _options;
    private readonly IProgress<ConversionProgress>? _progress;
    private readonly CancellationToken _cancel;

    private readonly MeshLibrary _meshes;
    private readonly MaterialBank _materials;
    private readonly GlbWriter _glb = new();
    private readonly Preset _preset;
    private readonly GameFiles _files;
    private readonly Crop _crop;

    private readonly Dictionary<(int Material, int X, int Y, int Z, bool FlyThrough), List<Surface>> _chunks = [];
    private readonly Dictionary<string, (GameMesh Mesh, string?[] Materials, List<Matrix4x4> Copies, bool FlyThrough)> _instances = [];
    private int? _standIn;
    private int _flyThroughs;

    private UncrashedConverter(UncrashedMap map, GameFiles files, ConversionOptions options, IProgress<ConversionProgress>? progress, CancellationToken cancel)
    {
        (_map, _files, _options, _progress, _cancel) = (map, files, options, progress, cancel);
        _preset = Preset.For(options.Quality);
        _crop = new Crop(options.Areas);
        _meshes = new MeshLibrary(files, _preset.MeshTriangles);
        _materials = new MaterialBank(files, _glb, _preset.AlbedoSize, _preset.NormalSize, options.Textures);
    }

    /// <summary>Converts a map into a new folder under <paramref name="destination"/>. Never overwrites anything.</summary>
    public static ConversionResult Convert(
        UncrashedMap map,
        string paksFolder,
        string destination,
        ConversionOptions options,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancel = default)
    {
        progress?.Report(new ConversionProgress("Opening Uncrashed", 0));
        using var files = new GameFiles(paksFolder);
        return new UncrashedConverter(map, files, options, progress, cancel).Run(destination);
    }

    private ConversionResult Run(string destination)
    {
        Report("Reading the map", 0.05);
        var scene = new MapScene(_map, _files, _materials, p => Report("Reading the map", 0.05 + 0.15 * p), _cancel);

        Report("Loading meshes", 0.2);
        var placements = scene.Placements.Where(IsWanted).ToList();
        var copies = placements.CountBy(p => p.Mesh).ToDictionary();
        _meshes.FitBudget(copies, placements.Where(p => p.Foliage).Select(p => p.Mesh).ToHashSet(), _preset.TriangleBudget);
        CoplanarFix.Apply(placements, _meshes);

        for (var i = 0; i < placements.Count; i++)
        {
            if (i % 200 == 0)
                Report("Building", 0.35 + 0.35 * i / placements.Count);
            Add(placements[i], copies[placements[i].Mesh], scene);
        }

        Report("Building terrain", 0.7);
        var focus = scene.FlownArea();
        var terrain = scene.Landscapes
            .Select(l => (Landscape: l, Meshes: l.Build(focus ?? l.Centre(), _preset.TerrainTriangles).Select(_crop.Cut).OfType<Surface>().ToList()))
            .ToList();

        var decals = scene.Decals.Where(d => _options.Decals && _crop.Contains(d.World.Translation)).ToList();
        if (decals.Count > 0)
        {
            Report("Placing decals", 0.75);
            ProjectDecals(decals, terrain.SelectMany(t => t.Meshes));
        }

        if (_chunks.Count == 0 && _instances.Count == 0 && terrain.All(t => t.Meshes.Count == 0))
            throw new InvalidDataException("Nothing is left of this map. Change the kept and removed areas.");

        Report("Writing", 0.85);
        var (toZone, turn) = scene.ZoneTransform();
        foreach (var (landscape, meshes) in terrain)
            WriteTerrain(landscape, meshes, toZone);
        WriteChunks(toZone);
        WriteInstances(toZone);
        return Save(destination, scene, turn);

        bool IsWanted(Placement placement) =>
            (_options.Scenery || !placement.Scenery)
            && (_options.RaceGates || !placement.RaceGate)
            && _meshes.Get(placement.Mesh) is { } mesh
            && _crop.Contains(mesh.CentreOf(placement))
            && (_options.Vegetation || !scene.IsVegetation(placement, mesh));
    }

    // Small meshes are merged into chunks to save draw calls; large or very numerous ones share one mesh between nodes.
    private void Add(Placement placement, int copies, MapScene scene)
    {
        if (_meshes.Get(placement.Mesh) is not { } mesh)
            return;

        var materials = mesh.MaterialsWith(placement.Overrides);
        var flyThrough = !_options.VegetationCollision && scene.IsVegetation(placement, mesh);
        var merge = placement.Triplanar
                    || placement.Spline is not null
                    || mesh.Lod.Triangles <= MergeBelow && (long)mesh.Lod.Triangles * copies <= MergeAtMost
                    || mesh.Lod.Parts.Any(p => Material(materials, p).WorldTile is not null)
                    || !Space.TryDecompose(placement.World, out _, out _, out _);
        if (!merge)
        {
            var key = $"{placement.Mesh}|{string.Join('|', materials)}";
            if (!_instances.TryGetValue(key, out var instances))
                _instances[key] = instances = (mesh, materials, [], flyThrough);
            instances.Copies.Add(placement.World);
            return;
        }

        var centre = Vector3.Transform((mesh.Lod.Min + mesh.Lod.Max) / 2, placement.World) / ChunkSize;
        foreach (var part in mesh.Lod.Parts)
        {
            var material = Material(materials, part);
            if (material.Hidden)
                continue;

            var surface = placement.Spline is { } spline ? SplineBender.Bend(part.Surface, spline) : part.Surface;
            surface = surface.Transform(placement.World);
            if ((material.WorldTile ?? (placement.Triplanar ? _materials.TriplanarTile(materials.ElementAtOrDefault(part.MaterialSlot)) : null)) is { } tile)
                surface = surface.BoxMapped(tile);

            var chunk = (material.Index, (int)MathF.Floor(centre.X), (int)MathF.Floor(centre.Y), (int)MathF.Floor(centre.Z), flyThrough);
            if (!_chunks.TryGetValue(chunk, out var surfaces))
                _chunks[chunk] = surfaces = [];
            surfaces.Add(material.TwoSided ? surface.WithBackFaces() : surface);
        }
    }

    private ZoneMaterial Material(string?[] materials, MeshPart part) =>
        _materials.Get(materials.ElementAtOrDefault(part.MaterialSlot));

    private void ProjectDecals(List<DecalPlacement> decals, IEnumerable<Surface> terrain)
    {
        var instanced = _instances.Values.SelectMany(i => i.Copies.SelectMany(copy =>
            i.Mesh.Lod.Parts.Where(p => !Material(i.Materials, p).Hidden).Select(p => p.Surface.Transform(copy))));
        var projector = new DecalProjector(_chunks.Values.SelectMany(s => s).Concat(instanced).Concat(terrain));

        foreach (var decal in decals)
        {
            _cancel.ThrowIfCancellationRequested();
            if (projector.Project(decal) is not { } surface || _materials.Decal(decal.Material) is not { } material)
                continue;
            var centre = decal.World.Translation / ChunkSize;
            var chunk = (material.Index, (int)MathF.Floor(centre.X), (int)MathF.Floor(centre.Y), (int)MathF.Floor(centre.Z), false);
            if (!_chunks.TryGetValue(chunk, out var surfaces))
                _chunks[chunk] = surfaces = [];
            surfaces.Add(surface);
        }
    }

    private void WriteTerrain(Landscape landscape, List<Surface> meshes, Matrix4x4 toZone)
    {
        var looks = new TerrainMaterials(_materials, landscape);
        foreach (var mesh in meshes)
            _glb.Node("terrain", _glb.Mesh("terrain", looks.Split(mesh).Select(p => (p.Surface.Transform(toZone), p.Material.Index))));
    }

    private void WriteChunks(Matrix4x4 toZone)
    {
        foreach (var (key, surfaces) in _chunks)
            WriteNode("chunk", _glb.Mesh("chunk", [(Surface.Merge(surfaces).Transform(toZone), key.Material)]), Matrix4x4.Identity, key.FlyThrough);
    }

    private void WriteInstances(Matrix4x4 toZone)
    {
        foreach (var (path, (mesh, materials, copies, flyThrough)) in _instances)
        {
            var parts = new List<(Surface, int)>();
            foreach (var part in mesh.Lod.Parts)
            {
                var material = Material(materials, part);
                if (material.Hidden)
                    continue;
                var surface = !flyThrough && material.CutOut is { } picture ? CutOut.Trim(part.Surface, picture) : part.Surface;
                if (surface.Triangles > 0)
                    parts.Add((material.TwoSided ? surface.WithBackFaces() : surface, material.Index));
            }
            if (parts.Count == 0)
                continue;

            var name = path.Split('|')[0].AssetName();
            var index = _glb.Mesh(name, parts);
            foreach (var copy in copies)
                WriteNode(name, index, copy * toZone, flyThrough);
        }
    }

    // The Zone makes every mesh solid, unless one named "X-collider" is there to stand in for X's shape.
    private void WriteNode(string name, int mesh, Matrix4x4 world, bool flyThrough)
    {
        Space.TryDecompose(world, out var scale, out var rotation, out var translation);
        if (!flyThrough)
        {
            _glb.Node(name, mesh, scale, rotation, translation);
            return;
        }
        _standIn ??= _glb.Mesh("stand_in", [(new Surface(
            [new Vector3(0, -1000, 0), new Vector3(0, -1000, 0.1f), new Vector3(0.1f, -1000, 0)],
            [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], new Vector2[3], [0, 1, 2]), _materials.Get(null).Index)]);
        name = $"flythrough_{_flyThroughs++}";
        _glb.Node(name, mesh, scale, rotation, translation);
        _glb.Node($"{name}-collider", _standIn.Value, scale, rotation, translation);
    }

    private ConversionResult Save(string destination, MapScene scene, float turn)
    {
        _cancel.ThrowIfCancellationRequested();
        var name = ZoneLibrary.FreeName(destination, ZoneLibrary.FolderName(_options.Name ?? _map.Title, _map.Id));
        var folder = Path.Combine(destination, name);
        Directory.CreateDirectory(folder);
        try
        {
            _glb.Save(Path.Combine(folder, $"{name}.glb"), name);
            File.WriteAllText(Path.Combine(folder, "manifest.json"), Manifest(scene.Weather, turn));
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
        Report("Done", 1);
        return new ConversionResult(folder, scene.Missing);
    }

    private string Manifest(MapWeather weather, float turn)
    {
        var hour = weather.TimeOfDay % 24;
        var sky = hour switch
        {
            >= 17.5f and < 20.5f => "sunset",
            < 7.5f or >= 20.5f => "dawn",
            _ => weather.Cloud > 0.5f ? "cloudy_sunny" : "sunny",
        };
        var sun = weather.NorthYaw + 90 + (hour - 12) * 15 + float.RadiansToDegrees(turn);
        var skybox = new { skybox_name = sky, sky_rotation = MathF.Round(MathF.IEEERemainder(sun, 360), 2), energy = 1f };
        return JsonSerializer.Serialize(new
        {
            spawn_point = new[] { MapScene.ZoneSpawn.X, MapScene.ZoneSpawn.Y, MapScene.ZoneSpawn.Z, 0, 0, 0, 1, 1, 1 },
            skybox,
            // The Zone picks one of these at random.
            lighting_variations = new Dictionary<string, object> { [sky] = new { skybox } },
            assets = Array.Empty<object>(),
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private void Report(string stage, double fraction)
    {
        _cancel.ThrowIfCancellationRequested();
        _progress?.Report(new ConversionProgress(stage, fraction));
    }

    private sealed record Preset(int MeshTriangles, long TriangleBudget, int TerrainTriangles, int AlbedoSize, int NormalSize)
    {
        public static Preset For(Quality quality) => quality switch
        {
            Quality.Low => new Preset(2_000, 1_500_000, 400_000, 256, 128),
            Quality.High => new Preset(12_000, 6_000_000, 2_000_000, 1024, 512),
            _ => new Preset(4_000, 3_000_000, 1_000_000, 512, 256),
        };
    }
}
