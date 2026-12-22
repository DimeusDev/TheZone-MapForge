using System.Numerics;
using System.Text.RegularExpressions;

namespace MapForge.Core.Conversion;

/// <summary>Everything a map places, before anything is chosen, cut or built.</summary>
internal sealed partial class MapScene
{
    // The Zone always starts uploaded maps here, facing -Z.
    public static readonly Vector3 ZoneSpawn = new(0, 10, 0);
    private const float SpawnHeight = 1;

    private readonly UncrashedMap _map;
    private readonly GameFiles _files;
    private readonly MaterialBank _materials;
    private readonly Catalogue _catalogue;
    private readonly LevelReader _levels;
    private readonly MapFile _file;
    private Matrix4x4? _startPad, _levelStart;

    public List<Placement> Placements { get; } = [];
    public List<DecalPlacement> Decals { get; } = [];
    public List<Landscape> Landscapes { get; } = [];
    public MapWeather Weather => _file.CustomWeather ?? new MapWeather();
    public int Missing { get; private set; }

    public MapScene(UncrashedMap map, GameFiles files, MaterialBank materials, Action<double> progress, CancellationToken cancel)
    {
        (_map, _files, _materials) = (map, files, materials);
        _file = map.JsonPath is { } json ? MapFile.Load(json) : new MapFile(null, map.BaseLevel, null, null, null);
        _catalogue = new Catalogue(files);
        _levels = new LevelReader(files);
        PlaceItems();
        PlaceGates();
        PlaceBaseLevels(progress, cancel);
    }

    /// <summary>Unreal shades leaves with their own model, which tells plants apart better than any name.</summary>
    public bool IsVegetation(Placement placement, GameMesh mesh) =>
        DeadWood().IsMatch(placement.Mesh.AssetName())
        || mesh.MaterialsWith(placement.Overrides).Any(m => m is not null && _materials.Source(m).Foliage);

    // Where the map's items are, ignoring the few strays. In an official map everything belongs to the level.
    public (Vector2 Min, Vector2 Max)? FlownArea()
    {
        var points = (_file.Items ?? []).SelectMany(i => i.Transform ?? []).Select(t => t.Matrix.Translation).ToList();
        if (_map.IsOfficial)
            points.AddRange(Placements.Select(p => p.World.Translation));
        if (points.Count == 0)
            return null;
        var x = points.Select(p => p.X).Order().ToList();
        var z = points.Select(p => p.Z).Order().ToList();
        var (low, high) = ((int)(0.05 * (points.Count - 1)), (int)(0.95 * (points.Count - 1)));
        var margin = new Vector2(30);
        var (min, max) = (new Vector2(x[low], z[low]) - margin, new Vector2(x[high], z[high]) + margin);
        if (!_map.IsOfficial)
            return (min, max);
        var spawn = Spawn().World.Translation;
        var start = new Vector2(spawn.X, spawn.Z);
        return (Vector2.Min(min, start - margin), Vector2.Max(max, start + margin));
    }

    public (Matrix4x4 World, bool AlongY) Spawn()
    {
        var raceStart = _file.Race is { CheckPoints.Length: > 0, StartTransform: { } start } && start.Matrix.Translation.Length() > 1e-3f
            ? start.Matrix
            : (Matrix4x4?)null;

        // Start pads and race starts point along Unreal's +Y, everything else along +X.
        return (_startPad ?? raceStart) is { } spawn
            ? (spawn, true)
            : (_levelStart ?? _file.CamLoc?.Matrix ?? Matrix4x4.Identity, false);
    }

    /// <summary>
    /// Moves and turns the whole map so its start is where The Zone spawns players.
    /// An uploaded map loses its manifest, so this can't be left to the spawn point setting.
    /// </summary>
    public (Matrix4x4 ToZone, float Turn) ZoneTransform()
    {
        var (spawn, alongY) = Spawn();
        var forward = Vector3.TransformNormal(alongY ? Vector3.UnitZ : Vector3.UnitX, spawn);
        var turn = -MathF.Atan2(-forward.X, -forward.Z);

        return (Matrix4x4.CreateTranslation(-spawn.Translation)
                * Matrix4x4.CreateRotationY(turn)
                * Matrix4x4.CreateTranslation(ZoneSpawn - new Vector3(0, SpawnHeight, 0)), turn);
    }

    private void PlaceItems()
    {
        var blueprints = new Dictionary<string, BlueprintParts>();
        foreach (var item in _file.Items ?? [])
        {
            var transforms = (item.Transform ?? []).Select(t => t.Matrix).ToList();
            if (_catalogue.Item(item.Name) is not { } entry)
            {
                if (!item.Name.StartsWith("decal_", StringComparison.OrdinalIgnoreCase))
                    Missing += transforms.Count;
                else if (CustomDecal(item.Name) is { } picture)
                    Decals.AddRange(transforms.Select(t => new DecalPlacement(t, new Vector3(7.5f, 200, 200), picture)));
                continue;
            }

            if (entry.Mesh is { } mesh)
            {
                Placements.AddRange(transforms.Select(t => new Placement(mesh, t, entry.Overrides, entry.Triplanar)));
                continue;
            }

            if (entry.Blueprint is not { } blueprint)
                continue;
            if (blueprint.Contains("BP_ME_Spawner", StringComparison.OrdinalIgnoreCase))
            {
                if (transforms.Count > 0)
                    _startPad ??= transforms[0];
                continue;
            }

            if (!blueprints.TryGetValue(blueprint, out var parts))
                blueprints[blueprint] = parts = _levels.ReadBlueprint(blueprint);
            foreach (var transform in transforms)
            {
                Placements.AddRange(parts.Meshes.Select(p => p with { World = p.World * transform }));
                foreach (var (world, size, own) in parts.Decals)
                    if ((entry.Overrides.FirstOrDefault() ?? own) is { } material)
                        Decals.Add(new DecalPlacement(world * transform, size, material));
            }
        }
    }

    private string? CustomDecal(string name)
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_map.JsonPath!)!, "Decals", Path.GetFileName(name)));
        return File.Exists(path) ? path : null;
    }

    private void PlaceGates()
    {
        foreach (var gate in _file.Race?.CheckPoints ?? [])
            if (gate is { Transform: { } transform, RowName: { } name } && _catalogue.GateMesh(name) is { } mesh)
                Placements.Add(new Placement(mesh, transform.Matrix, [], RaceGate: true));
    }

    private void PlaceBaseLevels(Action<double> progress, CancellationToken cancel)
    {
        var levels = new Queue<string>(_catalogue.BaseLevels(_file.BaseMapRow ?? ""));
        if (levels.Count == 0)
            throw new InvalidDataException($"This map is built on \"{_file.BaseMapRow}\", which isn't in your Uncrashed install.");

        var first = levels.Peek();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var done = 0.0;
        while (levels.TryDequeue(out var path))
        {
            if (!seen.Add(path))
                continue;
            cancel.ThrowIfCancellationRequested();
            var level = _levels.Read(path, read =>
            {
                cancel.ThrowIfCancellationRequested();
                // One more than is known, as this level can bring in others.
                done = Math.Max(done, (seen.Count - 1 + read) / (seen.Count + levels.Count + 1));
                progress(done);
            });
            foreach (var name in level.Sublevels)
                if (_files.FindLevel(name) is { } sublevel)
                    levels.Enqueue(sublevel);

            if (path == first)
                _levelStart = level.PlayerStart;
            Placements.AddRange(level.Meshes.Where(m => !SkyDome().IsMatch(m.Mesh)).Select(m => m with { Scenery = !_map.IsOfficial }));
            Landscapes.AddRange(level.Landscapes
                .Where(l => l.LandscapeComponents.Length > 0)
                .Select(l => new Landscape(_files, _levels, l)));
        }
    }

    [GeneratedRegex("(^|_)(branch|stump)(_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex DeadWood();

    [GeneratedRegex(@"sky_?sphere|sky_?dome|_sky_\d", RegexOptions.IgnoreCase)]
    private static partial Regex SkyDome();
}
