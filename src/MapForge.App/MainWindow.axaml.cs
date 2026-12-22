using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MapForge.App;

public sealed partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    private MainViewModel ViewModel => (MainViewModel)DataContext!;

    private async void ChooseUncrashed(object? sender, RoutedEventArgs e)
    {
        if (await Pick.Folder(this, "Uncrashed's install folder", ViewModel.UncrashedFolder) is { } folder)
            ViewModel.Change(ViewModel.Settings with { UncrashedFolder = folder });
    }

    private async void ChooseZone(object? sender, RoutedEventArgs e)
    {
        if (await Pick.Folder(this, "The Zone's install folder", ViewModel.ZoneFolder) is { } folder)
            ViewModel.Change(ViewModel.Settings with { ZoneFolder = folder });
    }

    private void DetectFolders(object? sender, RoutedEventArgs e) =>
        ViewModel.Change(ViewModel.Settings with { UncrashedFolder = null, ZoneFolder = null });
}
