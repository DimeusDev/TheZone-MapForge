using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace MapForge.App;

public sealed partial class MapList : UserControl
{
    public static readonly StyledProperty<IEnumerable<MapViewModel>?> MapsProperty = AvaloniaProperty.Register<MapList, IEnumerable<MapViewModel>?>(nameof(Maps));
    public static readonly StyledProperty<string?> EmptyTextProperty = AvaloniaProperty.Register<MapList, string?>(nameof(EmptyText));
    public static readonly StyledProperty<bool> ShowGridProperty = AvaloniaProperty.Register<MapList, bool>(nameof(ShowGrid));
    public static readonly StyledProperty<ICommand?> MoreCommandProperty = AvaloniaProperty.Register<MapList, ICommand?>(nameof(MoreCommand));

    public MapList() => InitializeComponent();

    public IEnumerable<MapViewModel>? Maps { get => GetValue(MapsProperty); set => SetValue(MapsProperty, value); }
    public string? EmptyText { get => GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }

    /// <summary>Runs when the end of the list is near.</summary>
    public ICommand? MoreCommand { get => GetValue(MoreCommandProperty); set => SetValue(MoreCommandProperty, value); }

    private void Scrolled(object? sender, ScrollChangedEventArgs e)
    {
        var list = (ScrollViewer)sender!;
        if (list.IsEffectivelyVisible && list.Offset.Y + list.Viewport.Height > list.Extent.Height - 800)
            MoreCommand?.Execute(null);
    }
}
