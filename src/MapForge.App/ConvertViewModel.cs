using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MapForge.Core;

namespace MapForge.App;

public enum MapTool { Move, Keep, Remove }

/// <summary>Everything chosen about a map before it is converted.</summary>
public sealed partial class ConvertViewModel(MapViewModel map, MainViewModel owner) : ObservableObject
{
    private readonly CancellationTokenSource _closed = new();
    private List<MapArea> _areas = [];
    private Task<MapFiles?> _opened = Task.FromResult<MapFiles?>(null);

    public string Title => map.Title;
    public bool IsPlayerMade => map.IsPlayerMade;
    public Quality[] Qualities { get; } = Enum.GetValues<Quality>();
    public ObservableCollection<TextureViewModel> Textures { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FolderText))]
    private string _name = ZoneLibrary.FolderName(map.Title, map.Id);

    [ObservableProperty]
    private MapPreview? _preview;

    [ObservableProperty]
    private string? _previewStatus = "Opening the map";

    [ObservableProperty]
    private double _previewProgress;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMoving), nameof(IsKeeping), nameof(IsRemoving))]
    private MapTool _tool;

    [ObservableProperty]
    private TextureViewModel? _selectedTexture;

    [ObservableProperty]
    private int _tab;

    public bool IsMoving { get => Tool == MapTool.Move; set => Pick(value, MapTool.Move); }
    public bool IsKeeping { get => Tool == MapTool.Keep; set => Pick(value, MapTool.Keep); }
    public bool IsRemoving { get => Tool == MapTool.Remove; set => Pick(value, MapTool.Remove); }

    public Quality Quality
    {
        get => owner.Settings.Quality;
        set => Change(owner.Settings with { Quality = value });
    }

    public bool Decals
    {
        get => owner.Settings.Decals;
        set => Change(owner.Settings with { Decals = value });
    }

    public bool Scenery
    {
        get => owner.Settings.Scenery;
        set => Change(owner.Settings with { Scenery = value });
    }

    public bool RaceGates
    {
        get => owner.Settings.RaceGates;
        set => Change(owner.Settings with { RaceGates = value });
    }

    public bool RemoveVegetation
    {
        get => !owner.Settings.Vegetation;
        set => Change(owner.Settings with { Vegetation = !value });
    }

    public bool RemoveVegetationCollision
    {
        get => !owner.Settings.VegetationCollision;
        set => Change(owner.Settings with { VegetationCollision = !value });
    }

    public string? Destination => owner.Destination;
    public bool HasCustomDestination => owner.HasCustomDestination;

    public string FolderText => Destination is { } destination
        ? Path.Combine(destination, ZoneLibrary.FreeName(destination, ZoneLibrary.FolderName(Name, map.Id)))
        : "Choose a folder";

    public IReadOnlyList<MapArea> Areas => _areas;
    public bool HasAreas => _areas.Count > 0;
    public bool StartIsRemoved => Preview is { } preview && !Options.Keeps(preview.Spawn.X, preview.Spawn.Y);
    public string TexturesHeader => Textures.Count == 0 ? "Textures" : $"Textures ({Textures.Count})";

    public ConversionOptions Options => new(Quality, Decals, Scenery || !IsPlayerMade, !RemoveVegetation, !RemoveVegetationCollision, RaceGates)
    {
        Name = Name,
        Areas = _areas,
        Textures = Textures.Where(t => t.File is not null).DistinctBy(t => t.Name).ToDictionary(t => t.Name, t => t.File!),
    };

    /// <summary>The map has to be drawn again.</summary>
    public event Action? LookChanged;

    public void Load(string paks) => _opened = LoadPreview(paks);

    /// <summary>Stops looking at the map and hands over its files, if they were opened.</summary>
    public Task<MapFiles?> Close()
    {
        _closed.Cancel();
        return _opened;
    }

    private async Task<MapFiles?> LoadPreview(string paks)
    {
        MapFiles? files = null;
        var progress = new Progress<ConversionProgress>(p =>
        {
            if (IsLoading)
                (PreviewStatus, PreviewProgress) = (p.Stage, p.Fraction);
        });
        try
        {
            files = await map.Open(progress, _closed.Token);
            var (preview, textures) = await Task.Run(() =>
            {
                var loaded = MapPreview.Load(files.Map, paks, progress, _closed.Token);
                return (loaded, loaded.Textures.Select(t => new TextureViewModel(t, new Bitmap(new MemoryStream(t.Image)))).ToList());
            }, _closed.Token);
            foreach (var texture in textures)
                Textures.Add(texture);
            (Preview, PreviewStatus, IsLoading) = (preview, null, false);
            OnPropertyChanged(nameof(TexturesHeader));
            LookChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            IsLoading = false;
            PreviewStatus = $"This map can't be shown: {e.Message}";
        }
        return files;
    }

    public void AddArea(MapRect rect) => SetAreas([.. _areas, new MapArea(rect, Tool == MapTool.Keep)]);

    [RelayCommand]
    private void UndoArea() => SetAreas(_areas[..^1]);

    [RelayCommand]
    private void ClearAreas() => SetAreas([]);

    public void ShowTexture(int index)
    {
        SelectedTexture = Textures.ElementAtOrDefault(index);
        if (SelectedTexture is not null)
            Tab = 1;
    }

    public void ReplaceTexture(TextureViewModel texture, string file)
    {
        if (Preview?.Replace(texture.Texture, file) == true)
            texture.Use(file);
        LookChanged?.Invoke();
    }

    [RelayCommand]
    private void ResetTexture(TextureViewModel texture)
    {
        Preview?.Replace(texture.Texture, null);
        texture.Use(null);
        LookChanged?.Invoke();
    }

    public void SetDestination(string? folder) => Change(owner.Settings with { Destination = folder });

    [RelayCommand]
    private void ResetDestination() => SetDestination(null);

    [RelayCommand]
    private Task Back() => owner.CloseEditor();

    [RelayCommand]
    private void Convert()
    {
        if (Destination is { } destination)
            owner.Convert(map, destination, Options);
        else
            owner.ShowSettings = true;
    }

    private void Pick(bool chosen, MapTool tool)
    {
        if (chosen)
            Tool = tool;
    }

    private void SetAreas(List<MapArea> areas)
    {
        _areas = areas;
        OnPropertyChanged(nameof(HasAreas));
        OnPropertyChanged(nameof(StartIsRemoved));
        LookChanged?.Invoke();
    }

    private void Change(Settings settings)
    {
        owner.Change(settings);
        OnPropertyChanged(string.Empty);
        LookChanged?.Invoke();
    }
}

public sealed partial class TextureViewModel(MapTexture texture, Bitmap original) : ObservableObject
{
    private readonly Bitmap _original = original;

    public MapTexture Texture => texture;
    public string Name => texture.Name;

    [ObservableProperty]
    private Bitmap _image = original;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FileName), nameof(IsReplaced))]
    private string? _file;

    public string? FileName => Path.GetFileName(File);
    public bool IsReplaced => File is not null;

    public void Use(string? file)
    {
        if (file is null)
            Image = _original;
        else
            using (var stream = System.IO.File.OpenRead(file))
                Image = Bitmap.DecodeToWidth(stream, 128);
        File = file;
    }
}
