using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace MapForge.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MapFiles.DeleteOldDownloads();
            desktop.Exit += (_, _) => MapFiles.DeleteDownloads();
            desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(Settings.Load()) };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
