using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.UObject;

namespace MapForge.Core.Conversion;

internal sealed record CatalogueItem(string? Mesh, string? Blueprint, bool Triplanar, string?[] Overrides);

/// <summary>The game's tables of everything its map editor can place.</summary>
internal sealed class Catalogue
{
    private readonly GameFiles _files;
    private readonly Dictionary<string, FStructFallback> _items, _gates, _levels;

    public Catalogue(GameFiles files)
    {
        _files = files;
        _items = Table("Uncrashed/Content/MapEditor/DataTables/DT_MapEditorAssets");
        _gates = Table("Uncrashed/Content/MapEditor/DataTables/DT_MapEditorGates");
        _levels = Table("Uncrashed/Content/AntizeMenu/Logics/LevelName/DT_LevelName");
        if (_items.Count == 0)
            throw new InvalidDataException("Uncrashed's item list could not be read. Verify the game's files in Steam.");
    }

    public CatalogueItem? Item(string name)
    {
        if (!_items.TryGetValue(name, out var row))
            return null;
        var triplanar = row.Column<bool>("Triplanar?");
        var overrides = Materials(row, "OverrideMaterial?");
        if (overrides.Length == 0 && triplanar)
            overrides = Materials(row, "TriplanarMaterial");
        return new CatalogueItem(row.Column<FPackageIndex>("Mesh").Path(), row.Column<FPackageIndex>("Blueprint").Path(), triplanar, overrides);
    }

    public string? GateMesh(string name) =>
        _gates.TryGetValue(name, out var row) ? row.Column<FPackageIndex>("Mesh").Path() : null;

    public List<string> BaseLevels(string baseMap)
    {
        var names = _levels.TryGetValue(baseMap, out var row) && LevelName(row) is { } name
            ? [name, .. (row.Column<FName[]>("SubLevelName") ?? []).Select(n => n.Text)]
            : new[] { $"L_{baseMap}", baseMap }.Where(n => _files.FindLevel(n) is not null).Take(1);
        return names.Select(_files.FindLevel).OfType<string>().ToList();
    }

    public IEnumerable<(string Id, string Name, string? Picture)> OfficialLevels() =>
        from level in _levels
        where level.Value.Column<bool>("Displaylevel?")
        select (level.Key, level.Value.Column<FText>("Displayname")?.Text ?? level.Key, level.Value.Column<FPackageIndex>("DefaultDisplay").Path());

    private static string? LevelName(FStructFallback row) =>
        row.Properties.FirstOrDefault(p => p.Name.Text.StartsWith("WindowsName"))?.Tag?.GenericValue?.ToString();

    private static string?[] Materials(FStructFallback row, string column) =>
        (row.Column<FPackageIndex[]>(column) ?? []).Select(m => m.Path()).ToArray();

    private Dictionary<string, FStructFallback> Table(string path) =>
        _files.Load<UDataTable>(path)?.RowMap.ToDictionary(row => row.Key.Text, row => row.Value, StringComparer.OrdinalIgnoreCase) ?? [];
}
