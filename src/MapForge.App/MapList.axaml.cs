using Avalonia;
using Avalonia.Controls;

namespace MapForge.App;

public sealed partial class MapList : UserControl
{
    public static readonly StyledProperty<IEnumerable<MapViewModel>?> MapsProperty = AvaloniaProperty.Register<MapList, IEnumerable<MapViewModel>?>(nameof(Maps));
    public static readonly StyledProperty<string?> EmptyTextProperty = AvaloniaProperty.Register<MapList, string?>(nameof(EmptyText));
    public static readonly StyledProperty<bool> ShowGridProperty = AvaloniaProperty.Register<MapList, bool>(nameof(ShowGrid));

    public MapList() => InitializeComponent();

    public IEnumerable<MapViewModel>? Maps { get => GetValue(MapsProperty); set => SetValue(MapsProperty, value); }
    public string? EmptyText { get => GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
}
