using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MapForge.Core;

namespace MapForge.App;

public sealed partial class MainViewModel : ObservableObject
{
    // Conversions use a lot of memory, so they run one at a time.
    private readonly SemaphoreSlim _turn = new(1);
    private const string NoGame = "Uncrashed wasn't found. Choose its folder in Settings, or browse the Workshop.";

    private string? _paks, _customMaps, _officialError;

    public MainViewModel(Settings settings)
    {
        Settings = settings;
        Workshop = new WorkshopViewModel(this);
        DetectGames();
        if (_paks is null && Subscribed.Count == 0)
            Tab = 1;
    }

    public Settings Settings { get; private set; }
    public WorkshopViewModel Workshop { get; }
    public ObservableCollection<MapViewModel> Subscribed { get; } = [];
    public ObservableCollection<MapViewModel> Official { get; } = [];

    /// <summary>The map being set up, or null while the list is shown.</summary>
    [ObservableProperty]
    private ConvertViewModel? _editor;

    /// <summary>0 is Installed, 1 is the Workshop.</summary>
    [ObservableProperty]
    private int _tab;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowSubscribed), nameof(Installed), nameof(InstalledEmptyText))]
    private bool _showOfficial;

    [ObservableProperty]
    private bool _showSettings;

    [ObservableProperty]
    private bool _showCredits;

    public bool ShowSubscribed
    {
        get => !ShowOfficial;
        set => ShowOfficial = !value;
    }

    public ObservableCollection<MapViewModel> Installed => ShowOfficial ? Official : Subscribed;
    public string SubscribedHeader => $"Subscribed ({Subscribed.Count})";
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
    public string? UncrashedProblem =>
        _paks is not null ? null
        : UncrashedFolder is null ? "Workshop maps only say which of Uncrashed's objects go where. The models and textures are in the game, so converting needs its files."
        : "There are no Uncrashed files in this folder. Choose the one that has Uncrashed.exe in it, or a copy of its Paks folder.";

    public string? InstalledEmptyText =>
        Installed.Count > 0 ? null
        : _paks is null ? NoGame
        : ShowOfficial ? _officialError ?? "Reading Uncrashed's maps"
        : "You aren't subscribed to any map. Get one from the Workshop tab.";

    [RelayCommand]
    private void Refresh()
    {
        DetectGames();
        if (Tab == 1)
            Workshop.Restart();
    }

    partial void OnTabChanged(int value)
    {
        if (value == 1)
            Workshop.Start();
    }

    private void DetectGames()
    {
        _paks = UncrashedLibrary.FindPaks(Settings.UncrashedFolder);
        _customMaps = ZoneLibrary.FindCustomMaps(Settings.ZoneFolder);

        Fill(Subscribed, UncrashedLibrary.SubscribedMaps());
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
        OnPropertyChanged(nameof(InstalledEmptyText));
    }

    private void Fill(ObservableCollection<MapViewModel> list, IReadOnlyList<UncrashedMap> maps)
    {
        var known = list.ToDictionary(m => m.Id);
        list.Clear();
        foreach (var map in maps)
        {
            if (!known.TryGetValue(map.Id, out var item))
            {
                item = new InstalledMapViewModel(this, map);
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
        Editor.Load(_paks);
    }

    public async Task CloseEditor()
    {
        if (Editor is not { } editor)
            return;
        Editor = null;
        (await editor.Close())?.Dispose();
    }

    public void Convert(MapViewModel map, string destination, ConversionOptions options)
    {
        var opened = Editor!.Close();
        Editor = null;
        _ = map.Run(_turn, opened, _paks!, destination, options);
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
            DetectGames();
        OnPropertyChanged(string.Empty);
    }
}
