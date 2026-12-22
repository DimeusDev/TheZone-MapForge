using System.Numerics;
using System.Text.RegularExpressions;

namespace MapForge.Core.Conversion;

internal sealed record GroundLayer(ZoneMaterial Material, float Tile);

/// <summary>Finds which of a landscape material's textures belongs to each painted layer.</summary>
internal sealed partial class TerrainMaterials
{
    private const float GroundTile = 4, RockTile = 16;
    private const float SteepSlope = 0.72f;

    private readonly Landscape _landscape;
    private readonly Dictionary<string, Lazy<GroundLayer>> _layers = [];
    private readonly Lazy<GroundLayer> _flat, _steep;
    private readonly Lazy<GroundLayer>? _slope;

    public TerrainMaterials(MaterialBank bank, Landscape landscape)
    {
        _landscape = landscape;
        if (landscape.Material is not { } path)
        {
            _flat = _steep = new(() => new GroundLayer(bank.Ground("terrain", null, null, null), GroundTile));
            return;
        }

        var source = bank.Source(path);
        var colors = source.Textures.Where(t => ColorParameter().IsMatch(t.Key) && !t.Value.IsEngineAsset()).ToList();
        if (colors.Count == 0)
        {
            var single = new Lazy<GroundLayer>(() => SingleSurface(bank, source, path));
            (_flat, _steep) = (single, single);
            return;
        }

        var unclaimed = colors.ToList();
        foreach (var layer in landscape.Layers.Keys)
        {
            if (LayerTexture(layer) is not { } match)
                continue;
            unclaimed.Remove(match.Texture);
            var normal = source.Textures.FirstOrDefault(t => match.Name.IsMatch(t.Key)
                && t.Key.Contains("normal", StringComparison.OrdinalIgnoreCase)
                && !t.Key.Contains("triplanar", StringComparison.OrdinalIgnoreCase)).Value;
            _layers[layer] = Ground(layer, match.Texture.Value, Tint(match.Name.IsMatch), normal, GroundTile);
        }

        var rock = unclaimed.Where(t => Rock().IsMatch(t.Key + " " + t.Value)).Select(t => t.Key).FirstOrDefault();
        var plain = colors.FirstOrDefault(t => !Rock().IsMatch(t.Key), colors[0]);
        _flat = Ground("flat", plain.Value, Tint(PrefixOf(plain.Key)), null, GroundTile);
        _steep = rock is null ? _flat : Ground("slope", source.Textures[rock], Tint(PrefixOf(rock)), null, RockTile);
        if (rock is not null && _layers.Count > 0)
            _slope = _steep;

        Lazy<GroundLayer> Ground(string name, string texture, Vector3? tint, string? normal, float tile) =>
            new(() => new GroundLayer(bank.Ground($"terrain_{name}", texture, tint, normal), tile));

        Vector3? Tint(Func<string, bool> belongs) => source.Colors
            .Where(c => belongs(c.Key) && TintParameter().IsMatch(c.Key))
            .Select(c => (Vector3?)c.Value)
            .FirstOrDefault();

        // "Layer4_LayerInfo" matches a parameter named for "Layer4_LayerInfo", or failing that "Layer4".
        (Regex Name, KeyValuePair<string, string> Texture)? LayerTexture(string layer)
        {
            var words = layer.Split('_');
            for (var n = words.Length; n > 0; n--)
            {
                var name = string.Join('_', words[..n]);
                if (name.Length < 3)
                    break;
                var regex = new Regex($"(^|[^a-z0-9]){Regex.Escape(name)}([^a-z0-9]|$)", RegexOptions.IgnoreCase);
                var matches = colors.Where(t => regex.IsMatch(t.Key))
                    .OrderBy(t => t.Key.Contains("triplanar", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matches.Count > 0)
                    return (regex, matches[0]);
            }
            return null;
        }
    }

    /// <summary>Splits a piece of terrain by what each triangle is painted with.</summary>
    public IEnumerable<(Surface Surface, ZoneMaterial Material)> Split(Surface mesh)
    {
        var groups = new Dictionary<GroundLayer, List<int>>();
        for (var i = 0; i < mesh.Indices.Length; i += 3)
        {
            var (a, b, c) = (mesh.Indices[i], mesh.Indices[i + 1], mesh.Indices[i + 2]);
            var normal = Vector3.Normalize(mesh.Normals[a] + mesh.Normals[b] + mesh.Normals[c]);
            var centre = (mesh.Positions[a] + mesh.Positions[b] + mesh.Positions[c]) / 3;
            var layer = For(_landscape.DominantLayer(centre), normal.Y < SteepSlope);
            if (!groups.TryGetValue(layer, out var indices))
                groups[layer] = indices = [];
            indices.AddRange([a, b, c]);
        }

        foreach (var (layer, indices) in groups)
        {
            var surface = mesh.Subset(indices.ToArray());
            var uvs = Array.ConvertAll(surface.Positions, p => new Vector2(p.X, p.Z) / layer.Tile);
            yield return (surface with { Uvs = uvs }, layer.Material);
        }
    }

    private GroundLayer For(string? layer, bool steep)
    {
        if (steep && _slope is not null)
            return _slope.Value;
        if (_layers.Count > 0)
            return layer is not null && _layers.TryGetValue(layer, out var painted) ? painted.Value : _flat.Value;
        return (steep ? _steep : _flat).Value;
    }

    private static GroundLayer SingleSurface(MaterialBank bank, MaterialSource source, string path)
    {
        if (path.Contains("baseboard", StringComparison.OrdinalIgnoreCase))
            return new GroundLayer(bank.FromPicture("terrain_board", Board()), 2);
        var tiling = source.Scalars.FirstOrDefault(s => TilingParameter().IsMatch(s.Key) && s.Value is > 0 and < 0.05f).Value;
        return new GroundLayer(bank.Get(path), tiling > 0 ? Space.Centimetre / tiling : GroundTile);
    }

    // The editor's measuring board: dark lines on pale grey.
    private static Picture Board()
    {
        const int size = 256, line = 6;
        var board = Picture.Solid(new Vector3(182, 189, 197) / 255, size: size);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
            if (x < line || y < line || x >= size - line || y >= size - line)
                Picture.Write(board.Pixels, (y * size + x) * 4, new Vector3(92, 97, 104));
        return board;
    }

    private static Func<string, bool> PrefixOf(string parameter)
    {
        var end = parameter.IndexOf("texture", StringComparison.OrdinalIgnoreCase);
        var prefix = (end > 0 ? parameter[..end] : parameter).TrimEnd('_', ' ');
        return name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("base ?colou?r|albedo|diffuse|_col$|colou?r texture", RegexOptions.IgnoreCase)]
    private static partial Regex ColorParameter();

    [GeneratedRegex("colou?r ?(adjust|correction)|tint", RegexOptions.IgnoreCase)]
    private static partial Regex TintParameter();

    [GeneratedRegex("rock|cliff|stone|slope", RegexOptions.IgnoreCase)]
    private static partial Regex Rock();

    [GeneratedRegex("^(tiles?|tiling|uv ?scale|world ?scale)$", RegexOptions.IgnoreCase)]
    private static partial Regex TilingParameter();
}
