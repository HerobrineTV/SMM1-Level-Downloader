using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>
/// Pan and zoom for a course viewer: drag to pan, the mouse wheel zooms towards the cursor, a double-click
/// goes back to 100 %. Expects the viewer inside a LayoutTransformControl inside the ScrollViewer.
/// </summary>
public sealed class CoursePanZoom
{
    public const double MinZoom = 0.25;
    public const double MaxZoom = 4;
    private const double WheelZoomStep = 1.15;
    private const double ClickTolerance = 4;

    private readonly ScrollViewer _scroll;
    private readonly LayoutTransformControl _zoomHost;
    private readonly CoursePreviewControl _viewer;
    private bool _isPanning;
    private bool _hasMoved;
    private Point _panStart;
    private Vector _panStartOffset;

    public CoursePanZoom(ScrollViewer scroll, LayoutTransformControl zoomHost, CoursePreviewControl viewer)
    {
        _scroll = scroll;
        _zoomHost = zoomHost;
        _viewer = viewer;

        // Tunnel so the wheel zooms instead of the ScrollViewer scrolling.
        scroll.AddHandler(InputElement.PointerWheelChangedEvent, OnPointerWheelChanged, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => _isPanning = false,
            RoutingStrategies.Direct | RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
    }

    public double Zoom { get; private set; } = 1;

    public void Reset() => SetZoom(1);

    /// <summary>Scrolls to the course start (bottom left) once the new course is laid out.</summary>
    public void ScrollToStart() =>
        Dispatcher.UIThread.Post(
            () => _scroll.Offset = ClampOffset(new Vector(0, double.MaxValue)),
            DispatcherPriority.Background);

    private void SetZoom(double zoom)
    {
        Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _zoomHost.LayoutTransform = new ScaleTransform(Zoom, Zoom);
    }

    /// <summary>Zooms so the course point under <paramref name="anchor"/> (viewport coordinates) stays put.</summary>
    private void ZoomAt(double zoom, Point anchor)
    {
        var target = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (Math.Abs(target - Zoom) < 0.0001)
        {
            return;
        }

        var coursePoint = _scroll.TranslatePoint(anchor, _viewer);
        SetZoom(target);
        _scroll.UpdateLayout();
        if (coursePoint is { } point && _viewer.TranslatePoint(point, _scroll) is { } now)
        {
            _scroll.Offset = ClampOffset(_scroll.Offset + (now - anchor));
        }
    }

    private Vector ClampOffset(Vector offset)
    {
        var maxX = Math.Max(0, _scroll.Extent.Width - _scroll.Viewport.Width);
        var maxY = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        return new Vector(Math.Clamp(offset.X, 0, maxX), Math.Clamp(offset.Y, 0, maxY));
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0)
        {
            return;
        }

        ZoomAt(Zoom * Math.Pow(WheelZoomStep, e.Delta.Y), e.GetPosition(_scroll));
        e.Handled = true;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Leave the scrollbars alone.
        if (e.Source is Visual source && source.FindAncestorOfType<ScrollBar>(includeSelf: true) != null)
        {
            return;
        }

        var point = e.GetCurrentPoint(_scroll);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed)
        {
            return;
        }

        e.Handled = true;
        if (e.ClickCount == 2 && point.Properties.IsLeftButtonPressed)
        {
            ZoomAt(1, point.Position);
            return;
        }

        _isPanning = true;
        _hasMoved = false;
        _panStart = point.Position;
        _panStartOffset = _scroll.Offset;
        e.Pointer.Capture(_scroll);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPanning)
        {
            return;
        }

        var delta = e.GetPosition(_scroll) - _panStart;
        _hasMoved |= Math.Abs(delta.X) > ClickTolerance || Math.Abs(delta.Y) > ClickTolerance;
        if (_hasMoved)
        {
            _scroll.Offset = ClampOffset(_panStartOffset - delta);
        }

        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPanning)
        {
            return;
        }

        _isPanning = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        // The press never reaches the viewer, so a plain click pins the debug tile from here.
        if (!_hasMoved && e.InitialPressMouseButton == MouseButton.Left)
        {
            _viewer.ToggleDebugAnchor(e.GetPosition(_viewer));
        }
    }
}
