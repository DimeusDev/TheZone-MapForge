using System.Diagnostics;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MapForge.Core;

namespace MapForge.App;

public abstract partial class MapViewModel(MainViewModel owner, string id, string title, string details) : ObservableObject
{
    /// <summary>Hides something without moving what is around it.</summary>
    public static readonly IValueConverter Shown = new FuncValueConverter<bool, double>(shown => shown ? 1 : 0);

    private CancellationTokenSource? _cancellation;

    public string Id => id;
    public string Title => title;
    public virtual string Tip => title;
    public virtual bool IsPlayerMade => true;
    public virtual string? Page => null;
    public bool HasPage => Page is not null;
    public string Subtitle => Status.Length > 0 ? Status : details;

    [ObservableProperty]
    private Bitmap? _thumbnail;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Subtitle))]
    private string _status = "";

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _hasFailed;

    [RelayCommand]
    private void Convert() => owner.Open(this);

    [RelayCommand]
    private void OpenPage() => Process.Start(new ProcessStartInfo(Page!) { UseShellExecute = true });

    public abstract Task<MapFiles> Open(IProgress<ConversionProgress> progress, CancellationToken cancel);

    protected abstract Task<Bitmap?> ReadThumbnail();

    [RelayCommand]
    private void Cancel()
    {
        Status = "Cancelling";
        _cancellation?.Cancel();
    }

    public async Task LoadThumbnail()
    {
        try
        {
            Thumbnail = await ReadThumbnail();
        }
        catch (Exception)
        {
            // A broken thumbnail just stays blank.
        }
    }

    /// <param name="opened">The files, if they were already opened to look at the map.</param>
    public async Task Run(SemaphoreSlim turn, Task<MapFiles?> opened, string paks, string destination, ConversionOptions options)
    {
        using var cancellation = _cancellation = new CancellationTokenSource();
        (IsBusy, HasFailed, Progress, Status) = (true, false, 0, "Waiting");
        try
        {
            using var ready = await opened;
            await turn.WaitAsync(cancellation.Token);
            try
            {
                var progress = new Progress<ConversionProgress>(p =>
                {
                    if (IsBusy && !cancellation.IsCancellationRequested)
                        (Progress, Status) = (p.Fraction, p.Stage);
                });
                using var files = ready ?? await Open(progress, cancellation.Token);
                var result = await Task.Run(() => UncrashedConverter.Convert(files.Map, paks, destination, options, progress, cancellation.Token));
                var missing = result.MissingItems > 0 ? $", {result.MissingItems} items are no longer in Uncrashed" : "";
                Status = $"Added as {Path.GetFileName(result.Folder)}{missing}";
            }
            finally
            {
                turn.Release();
            }
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled";
        }
        catch (Exception e)
        {
            HasFailed = true;
            Status = Explain(e);
        }
        finally
        {
            IsBusy = false;
            _cancellation = null;
        }
    }

    private static string Explain(Exception e) => e switch
    {
        IOException { HResult: unchecked((int)0x80070070) } => "Not enough disk space in the destination.",
        UnauthorizedAccessException => "Can't write to the destination folder. Choose another one.",
        OutOfMemoryException => "Not enough memory. Try a lower quality.",
        InvalidDataException => e.Message,
        _ => $"Failed: {e.Message}",
    };
}

public sealed class InstalledMapViewModel(MainViewModel owner, UncrashedMap map) : MapViewModel(owner, map.Id, map.Title, "")
{
    public override bool IsPlayerMade => !map.IsOfficial;

    public override Task<MapFiles> Open(IProgress<ConversionProgress> progress, CancellationToken cancel) => Task.FromResult(new MapFiles(map));

    protected override Task<Bitmap?> ReadThumbnail() =>
        Task.Run(() => map.ReadThumbnail() is { } image ? Bitmap.DecodeToWidth(new MemoryStream(image), 480) : null);
}

public sealed class WorkshopMapViewModel(MainViewModel owner, WorkshopItem item) : MapViewModel(owner, item.Id, item.Title, Describe(item))
{
    public override string Tip => item.Description.Length > 0 ? $"{item.Title}\n\n{item.Description}" : item.Title;
    public override string? Page => item.Page;

    public override Task<MapFiles> Open(IProgress<ConversionProgress> progress, CancellationToken cancel) =>
        Task.Run(() => MapFiles.Download(item, progress, cancel), cancel);

    protected override async Task<Bitmap?> ReadThumbnail() =>
        await Workshop.Picture(item) is { } image ? await Task.Run(() => new Bitmap(new MemoryStream(image))) : null;

    private static string Describe(WorkshopItem item)
    {
        var subscribers = $"{item.Subscribers.ToString("N0", CultureInfo.InvariantCulture)} subscriber{(item.Subscribers == 1 ? "" : "s")}";
        return item.Author.Length > 0 ? $"{subscribers}, by {item.Author}" : subscribers;
    }
}
