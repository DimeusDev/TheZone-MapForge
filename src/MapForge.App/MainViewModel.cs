using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MapForge.Core;

namespace MapForge.App;

public sealed partial class MainViewModel : ObservableObject
{
    // Conversions use a lot of memory, so they run one at a time.
    private readonly SemaphoreSlim _turn = new(1);
    private const string NoGame = "Uncrashed wasn't found. Choose its folder in Settings.";

    private string? _paks, _customMaps, _officialError;

    public MainViewModel(Settings settings)
    {
        Settings = settings;
        Refresh();
    }

    public Settings Settings { get; private set; }
    public ObservableCollection<MapViewModel> Workshop { get; } = [];
    public ObservableCollection<MapViewModel> Official { get; } = [];

    /// <summary>The map being set up, or null while the list is shown.</summary>
    [ObservableProperty]
    private ConvertViewModel? _editor;

    [ObservableProperty]
    private bool _showSettings;

    [ObservableProperty]
    private bool _showCredits;

    public string WorkshopHeader => $"Workshop ({Workshop.Count})";
    public string OfficialHeader => Official.Count == 0 ? "Official" : $"Official ({Official.Count})";

    public bool ShowGrid
    {
        get => Settings.Grid;
        set => Change(Settings with { Grid = value });
    }

    public bool ShowList
    {
        get => !ShowGrid;
        set => ShowGrid = !value;
    }

    public string? Destination => Settings.Destination ?? _customMaps;
    public bool HasCustomDestination => Settings.Destination is not null && _customMaps is not null;

    public string? UncrashedFolder => Settings.UncrashedFolder ?? UncrashedLibrary.FindGame();
    public string? ZoneFolder => Settings.ZoneFolder ?? ZoneLibrary.FindGame();
    public string UncrashedText => UncrashedFolder ?? "Not found";
    public string ZoneText => ZoneFolder ?? "Not found";
    public bool UncrashedIsWrong => UncrashedFolder is not null && _paks is null;

    public string? WorkshopEmptyText =>
        _paks is null ? NoGame
        : Workshop.Count == 0 ? "No maps yet. Subscribe to some in Uncrashed's Steam Workshop, then refresh."
        : null;

    public string? OfficialEmptyText =>
        _paks is null ? NoGame
        : Official.Count == 0 ? _officialError ?? "Reading Uncrashed's maps"
        : null;

    [RelayCommand]
    private void Refresh()
    {
        _paks = UncrashedLibrary.FindPaks(Settings.UncrashedFolder);
        _customMaps = ZoneLibrary.FindCustomMaps(Settings.ZoneFolder);

        Fill(Workshop, UncrashedLibrary.WorkshopMaps());
        _ = LoadOfficial();
        OnPropertyChanged(string.Empty);
    }

    private async Task LoadOfficial()
    {
        var paks = _paks;
        IReadOnlyList<UncrashedMap> maps = [];
        _officialError = null;
        try
        {
            if (paks is not null)
                maps = await Task.Run(() => UncrashedLibrary.OfficialMaps(paks));
        }
        catch (Exception e)
        {
            _officialError = $"Uncrashed's own maps can't be read: {e.Message}";
        }
        if (paks != _paks)
            return;
        Fill(Official, maps);
        OnPropertyChanged(nameof(OfficialHeader));
        OnPropertyChanged(nameof(OfficialEmptyText));
    }

    private void Fill(ObservableCollection<MapViewModel> list, IReadOnlyList<UncrashedMap> maps)
    {
        var known = list.ToDictionary(m => m.Map.Id);
        list.Clear();
        foreach (var map in maps)
        {
            if (!known.TryGetValue(map.Id, out var item))
            {
                item = new MapViewModel(map, this);
                _ = item.LoadThumbnail();
            }
            list.Add(item);
        }
    }

    public void Open(MapViewModel map)
    {
        if (_paks is null)
        {
            ShowSettings = true;
            return;
        }
        Editor = new ConvertViewModel(map, this);
        _ = Editor.LoadPreview(_paks);
    }

    public void CloseEditor()
    {
        Editor?.StopLoading();
        Editor = null;
    }

    public void Convert(MapViewModel map, string destination, ConversionOptions options)
    {
        CloseEditor();
        _ = map.Run(_turn, _paks!, destination, options);
    }

    [RelayCommand]
    private void ToggleSettings() => ShowSettings = !ShowSettings;

    [RelayCommand]
    private void ToggleCredits() => ShowCredits = !ShowCredits;

    public void Change(Settings settings)
    {
        if (settings == Settings)
            return;
        var moved = settings.UncrashedFolder != Settings.UncrashedFolder || settings.ZoneFolder != Settings.ZoneFolder;
        Settings = settings;
        Settings.Save();
        if (moved)
            Refresh();
        OnPropertyChanged(string.Empty);
    }
}
