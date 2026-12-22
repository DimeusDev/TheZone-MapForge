using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MapForge.Core;

namespace MapForge.App;

/// <summary>The map seen from above. Drag to move or draw an area, scroll to zoom, click to find a texture.</summary>
public sealed class MapCanvas : Control
{
    private const double ClickDistance = 4;

    private static readonly IBrush Background = new SolidColorBrush(Color.Parse("#121317"));
    private static readonly IBrush RemoveFill = new SolidColorBrush(Color.Parse("#30F0787A"));
    private static readonly IPen KeepPen = new Pen(Color.Parse("#3DDC84").ToUInt32(), 1.5), RemovePen = new Pen(Color.Parse("#F0787A").ToUInt32(), 1.5);
    private static readonly IPen StartPen = new Pen(Colors.White.ToUInt32(), 2);
    private static readonly IBrush StartFill = new SolidColorBrush(Color.Parse("#0078D7"));

    private ConvertViewModel? _model;
    private MapPreview? _shown;
    private TopView? _view;
    private WriteableBitmap? _bitmap;
    private bool _drawing, _drawAgain;

    private Point _centre;
    private double _metresPerPixel = 1;
    private Point? _pressed;
    private Point _pointer;
    private bool _panning, _dragged;

    public MapCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_model is not null)
            _model.LookChanged -= Redraw;
        _model = DataContext as ConvertViewModel;
        (_shown, _view, _bitmap) = (null, null, null);
        if (_model is not null)
            _model.LookChanged += Redraw;
        Redraw();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Redraw();
    }

    private async void Redraw()
    {
        InvalidateVisual();
        if (_drawing)
        {
            _drawAgain = true;
            return;
        }

        _drawing = true;
        do
        {
            _drawAgain = false;
            if (_model is not { Preview: { } preview } model || Bounds.Width < 1 || Bounds.Height < 1)
                break;
            if (_shown != preview)
            {
                _shown = preview;
                Fit(preview.Focus);
            }

            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var (topLeft, bottomRight) = (ToMap(default), ToMap(new Point(Bounds.Width, Bounds.Height)));
            var area = new MapRect((float)topLeft.X, (float)topLeft.Y, (float)bottomRight.X, (float)bottomRight.Y);
            var (width, height, options) = ((int)(Bounds.Width * scale), (int)(Bounds.Height * scale), model.Options);
            var view = await Task.Run(() => preview.Render(area, width, height, options));
            if (_model == model)
                Show(view);
        } while (_drawAgain);
        _drawing = false;
    }

    private void Show(TopView view)
    {
        var bitmap = new WriteableBitmap(new PixelSize(view.Width, view.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
            for (var y = 0; y < view.Height; y++)
                Marshal.Copy(view.Pixels, y * view.Width * 4, buffer.Address + y * buffer.RowBytes, view.Width * 4);
        _bitmap?.Dispose();
        (_view, _bitmap) = (view, bitmap);
        InvalidateVisual();
    }

    private void Fit(MapRect area)
    {
        _centre = new Point((area.MinX + area.MaxX) / 2, (area.MinZ + area.MaxZ) / 2);
        _metresPerPixel = Math.Max((area.MaxX - area.MinX) / Bounds.Width, (area.MaxZ - area.MinZ) / Bounds.Height);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background, new Rect(Bounds.Size));
        if (_model?.Preview is not { } preview || _view is null || _bitmap is null)
            return;

        context.DrawImage(_bitmap, ToScreen(_view.Area));
        foreach (var area in _model.Areas)
            DrawArea(ToScreen(area.Rect), area.Keep);
        if (_pressed is { } start && !_panning && _dragged)
            DrawArea(new Rect(start, _pointer).Normalize(), _model.Tool == MapTool.Keep);
        context.DrawEllipse(StartFill, StartPen, ToScreen(new Point(preview.Spawn.X, preview.Spawn.Y)), 6, 6);

        void DrawArea(Rect rect, bool keep) => context.DrawRectangle(keep ? null : RemoveFill, keep ? KeepPen : RemovePen, rect);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_model?.Preview is null || _pressed is not null)
            return;
        _pressed = _pointer = e.GetPosition(this);
        _panning = _model.Tool == MapTool.Move || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        _dragged = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressed is not { } start)
            return;
        var position = e.GetPosition(this);
        _dragged |= Point.Distance(start, position) > ClickDistance;
        if (_panning && _dragged)
        {
            _centre -= (position - _pointer) * _metresPerPixel;
            Redraw();
        }
        _pointer = position;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed is not { } start || _model is null)
            return;
        _pressed = null;
        if (!_dragged)
        {
            if (TextureAt(_pointer) is { } texture)
                _model.ShowTexture(texture);
        }
        else if (!_panning)
        {
            var rect = new Rect(start, _pointer).Normalize();
            var (min, max) = (ToMap(rect.TopLeft), ToMap(rect.BottomRight));
            _model.AddArea(new MapRect((float)min.X, (float)min.Y, (float)max.X, (float)max.Y));
        }
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _pressed = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var position = e.GetPosition(this);
        var under = ToMap(position);
        _metresPerPixel = Math.Clamp(_metresPerPixel * Math.Pow(1.2, -e.Delta.Y), 0.01, 50);
        _centre += under - ToMap(position);
        e.Handled = true;
        Redraw();
    }

    private int? TextureAt(Point point)
    {
        if (_view is null)
            return null;
        var shown = ToScreen(_view.Area);
        var x = (int)((point.X - shown.X) / shown.Width * _view.Width);
        var y = (int)((point.Y - shown.Y) / shown.Height * _view.Height);
        return x >= 0 && y >= 0 && x < _view.Width && y < _view.Height && _view.Textures[y * _view.Width + x] is >= 0 and var index ? index : null;
    }

    private Point ToMap(Point screen) => _centre + (screen - new Point(Bounds.Width / 2, Bounds.Height / 2)) * _metresPerPixel;

    private Point ToScreen(Point map) => (map - _centre) / _metresPerPixel + new Point(Bounds.Width / 2, Bounds.Height / 2);

    private Rect ToScreen(MapRect area) => new(ToScreen(new Point(area.MinX, area.MinZ)), ToScreen(new Point(area.MaxX, area.MaxZ)));
}
