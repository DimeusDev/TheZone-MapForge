using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

namespace MapForge.Core.Conversion;

internal sealed class GameFiles : IDisposable
{
    private readonly DefaultFileProvider _provider;
    private readonly Dictionary<string, UObject?> _templates = [];
    private readonly Lazy<Dictionary<string, string>> _levels;

    public GameFiles(string paksFolder)
    {
        _provider = new DefaultFileProvider(paksFolder, SearchOption.TopDirectoryOnly,
            new VersionContainer(EGame.GAME_UE4_27), StringComparer.OrdinalIgnoreCase);
        _provider.Initialize();
        _provider.Mount();
        _levels = new(() => _provider.Files.Keys
            .Where(path => path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
            .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First()[..^".umap".Length], StringComparer.OrdinalIgnoreCase));
    }

    public string? FindLevel(string name) => _levels.Value.GetValueOrDefault(name);

    public IReadOnlyList<UObject> LoadAll(string path) =>
        _provider.TryLoadPackage(PackagePath(path), out var package) ? package.GetExports().ToList() : [];

    // Exports are read as they are enumerated, which takes a while in a large level.
    public IReadOnlyList<UObject> LoadAll(string path, Action<double> progress)
    {
        if (!_provider.TryLoadPackage(PackagePath(path), out var package))
            return [];
        var exports = new List<UObject>(package.ExportMapLength);
        foreach (var export in package.GetExports())
        {
            exports.Add(export);
            if (exports.Count % 500 == 0)
                progress((double)exports.Count / package.ExportMapLength);
        }
        return exports;
    }

    public T? Load<T>(string path) where T : UObject => LoadAll(path).OfType<T>().FirstOrDefault();

    /// <summary>
    /// Reads a property, falling back to the Blueprint it was placed from:
    /// a level only stores what differs from its Blueprint.
    /// </summary>
    public T? Get<T>(UObject source, string name, T? fallback = default)
    {
        for (UObject? o = source; o is not null; o = Template(o))
            if (o.TryGetValue(out T value, name))
                return value;
        return fallback;
    }

    private UObject? Template(UObject o)
    {
        if (o.Template is not { } template)
            return null;
        var path = template.GetPathName();
        if (!_templates.TryGetValue(path, out var loaded))
            _templates[path] = loaded = template.TryLoad(out var t) ? t : null;
        return loaded;
    }

    public void Dispose() => _provider.Dispose();

    private static string PackagePath(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') ? path[..dot] : path;
    }
}

internal static class UnrealExtensions
{
    public static string? Path(this FPackageIndex? index) =>
        index is { IsNull: false } ? index.ResolvedObject?.GetPathName() : null;

    public static bool IsEngineAsset(this string path) =>
        path.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase);

    public static string AssetName(this string path) => path[(path.LastIndexOfAny(['.', '/']) + 1)..];

    /// <summary>Data table columns carry a generated suffix: Mesh_2_9AE7353A...</summary>
    public static T? Column<T>(this FStructFallback row, string name)
    {
        var property = row.Properties.FirstOrDefault(p => p.Name.Text == name || p.Name.Text.StartsWith(name + "_"));
        return property?.Tag is { } tag && tag.GetValue(typeof(T)) is T value ? value : default;
    }
}
