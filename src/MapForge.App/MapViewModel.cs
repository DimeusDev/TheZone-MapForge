using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MapForge.Core;

namespace MapForge.App;

public sealed partial class MapViewModel(UncrashedMap map, MainViewModel owner) : ObservableObject
{
    /// <summary>Hides something without moving what is around it.</summary>
    public static readonly IValueConverter Shown = new FuncValueConverter<bool, double>(shown => shown ? 1 : 0);

    private CancellationTokenSource? _cancellation;

    public UncrashedMap Map => map;
    public string Title => map.Title;

    [ObservableProperty]
    private Bitmap? _thumbnail;

    [ObservableProperty]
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
    private void Cancel()
    {
        Status = "Cancelling";
        _cancellation?.Cancel();
    }

    public async Task LoadThumbnail()
    {
        try
        {
            Thumbnail = await Task.Run(() =>
                map.ReadThumbnail() is { } image ? Bitmap.DecodeToWidth(new MemoryStream(image), 480) : null);
        }
        catch (Exception)
        {
            // A broken thumbnail just stays blank.
        }
    }

    public async Task Run(SemaphoreSlim turn, string paks, string destination, ConversionOptions options)
    {
        using var cancellation = _cancellation = new CancellationTokenSource();
        (IsBusy, HasFailed, Progress, Status) = (true, false, 0, "Waiting");
        try
        {
            await turn.WaitAsync(cancellation.Token);
            try
            {
                var progress = new Progress<ConversionProgress>(p =>
                {
                    if (IsBusy && !cancellation.IsCancellationRequested)
                        (Progress, Status) = (p.Fraction, p.Stage);
                });
                var result = await Task.Run(() => UncrashedConverter.Convert(map, paks, destination, options, progress, cancellation.Token));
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
