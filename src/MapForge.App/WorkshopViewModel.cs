using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MapForge.Core;

namespace MapForge.App;

/// <summary>Searches the Workshop and keeps adding pages while the list is scrolled.</summary>
public sealed partial class WorkshopViewModel(MainViewModel owner) : ObservableObject
{
    private CancellationTokenSource? _search;
    private bool _isLoading;
    private int _nextPage;

    public ObservableCollection<MapViewModel> Maps { get; } = [];
    public string[] Sorts { get; } = ["Most popular", "Most subscribed", "Top rated", "Newest", "Recently updated"];

    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    private int _sort;

    /// <summary>How many maps there are, or what went wrong.</summary>
    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private string? _emptyText;

    partial void OnTextChanged(string value) => Restart();
    partial void OnSortChanged(int value) => Restart();

    public void Start()
    {
        if (_search is null)
            Restart();
    }

    public void Restart()
    {
        _search?.Cancel();
        _search = new CancellationTokenSource();
        Maps.Clear();
        (_nextPage, Status, EmptyText) = (1, "", "Searching the Workshop");
        _ = Load(_search.Token);
    }

    [RelayCommand]
    private void More()
    {
        if (_search is { } search && !_isLoading && _nextPage > 1)
            _ = Load(search.Token);
    }

    private async Task Load(CancellationToken cancel)
    {
        _isLoading = true;
        try
        {
            var page = await Workshop.Browse(Text, (WorkshopSort)Sort, _nextPage, cancel);
            cancel.ThrowIfCancellationRequested();

            // Maps move between pages when the ranking changes in the meantime.
            var known = Maps.Select(m => m.Id).ToHashSet();
            foreach (var item in page.Items.Where(i => known.Add(i.Id)))
            {
                var map = new WorkshopMapViewModel(owner, item);
                _ = map.LoadThumbnail();
                Maps.Add(map);
            }
            _nextPage = page.HasMore ? _nextPage + 1 : 0;
            Status = page.Total == 1 ? "1 map" : $"{page.Total.ToString("N0", CultureInfo.InvariantCulture)} maps";
            EmptyText = Maps.Count == 0 ? "No maps found" : null;
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // Another search took over.
        }
        catch (Exception e)
        {
            var problem = e is InvalidDataException ? e.Message : $"The Workshop can't be reached: {e.Message}";
            (Status, EmptyText) = Maps.Count == 0 ? ("", problem) : (problem, null);
        }
        if (!cancel.IsCancellationRequested)
            _isLoading = false;
    }
}
