using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MapForge.App;

public sealed partial class ConvertView : UserControl
{
    public ConvertView() => InitializeComponent();

    private ConvertViewModel ViewModel => (ConvertViewModel)DataContext!;

    private async void ChangeDestination(object? sender, RoutedEventArgs e)
    {
        if (await Pick.Folder(this, "Where should this map go?", ViewModel.Destination) is { } folder)
            ViewModel.SetDestination(folder);
    }

    private async void ReplaceTexture(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TextureViewModel texture } && await Pick.Image(this, $"Replace {texture.Name}") is { } file)
            ViewModel.ReplaceTexture(texture, file);
    }
}
