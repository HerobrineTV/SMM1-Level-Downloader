using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>
/// Full-window course viewer that zooms out of the preview the user clicked.
/// The host passes a loader that turns an area file name (course_data.cdt / course_data_sub.cdt)
/// into a parsed course, so the overlay itself knows nothing about folders or tabs.
/// </summary>
public partial class CourseViewerOverlay : UserControl
{
    public const string MainArea = "course_data.cdt";
    public const string SubArea = "course_data_sub.cdt";

    private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(320);
    private static readonly TimeSpan CloseDuration = TimeSpan.FromMilliseconds(220);

    private Func<string, (CoursePreview? Course, string Info)>? _loader;
    private Func<string, string>? _areaSwitchText;
    private Control? _origin;
    private string _areaFile = MainArea;
    private int _animationId;
    private bool _isClosing;

    private const double MinZoom = 0.25;
    private const double MaxZoom = 4;
    private const double WheelZoomStep = 1.15;
    private double _zoom = 1;
    private bool _isPanning;
    private Point _panStart;
    private Vector _panStartOffset;

    public CourseViewerOverlay()
    {
        InitializeComponent();
        // Tunnel so the wheel zooms instead of the ScrollViewer scrolling.
        ViewerScroll.AddHandler(PointerWheelChangedEvent, ViewerScroll_OnPointerWheelChanged, RoutingStrategies.Tunnel);
        ViewerScroll.AddHandler(PointerPressedEvent, ViewerScroll_OnPointerPressed, RoutingStrategies.Tunnel);
        ViewerScroll.AddHandler(PointerMovedEvent, ViewerScroll_OnPointerMoved, RoutingStrategies.Tunnel);
        ViewerScroll.AddHandler(PointerReleasedEvent, ViewerScroll_OnPointerReleased, RoutingStrategies.Tunnel);
        ViewerScroll.AddHandler(PointerCaptureLostEvent, (_, _) => _isPanning = false, RoutingStrategies.Tunnel);
    }

    public event EventHandler? Closed;

    /// <summary>Raised when the user toggles a debug option inside the viewer: (tiles, tile regions, grid).</summary>
    public event Action<bool, bool, bool>? DebugOptionsChanged;

    private bool _syncingDebugOptions;

    /// <summary>Applies the debug overlays (from Settings) to the viewer and its checkboxes.</summary>
    public void SetDebugOptions(bool debugTiles, bool tileRegions, bool showGrid)
    {
        _syncingDebugOptions = true;
        try
        {
            Viewer.DebugLevelViewer = debugTiles;
            Viewer.DebugTileRegions = tileRegions;
            Viewer.ShowGrid = showGrid;
            DebugTilesCheckBox.IsChecked = debugTiles;
            DebugRegionsCheckBox.IsChecked = tileRegions;
            GridCheckBox.IsChecked = showGrid;
        }
        finally
        {
            _syncingDebugOptions = false;
        }
    }

    public void SetDebugTexts(string label, string tiles, string regions, string grid)
    {
        DebugLabel.Text = label;
        DebugTilesCheckBox.Content = tiles;
        DebugRegionsCheckBox.Content = regions;
        GridCheckBox.Content = grid;
    }

    private void DebugCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncingDebugOptions)
        {
            return;
        }

        var tiles = DebugTilesCheckBox.IsChecked == true;
        var regions = DebugRegionsCheckBox.IsChecked == true;
        var grid = GridCheckBox.IsChecked == true;
        Viewer.DebugLevelViewer = tiles;
        Viewer.DebugTileRegions = regions;
        Viewer.ShowGrid = grid;
        DebugOptionsChanged?.Invoke(tiles, regions, grid);
    }

    public bool IsOpen => IsVisible && !_isClosing;

    public string RevealHiddenBlocksText { get; set; } = "Reveal Hidden ? Blocks";
    public string HideHiddenBlocksText { get; set; } = "Hide Hidden ? Blocks";

    public string CloseText
    {
        get => ToolTip.GetTip(CloseButton) as string ?? "";
        set
        {
            ToolTip.SetTip(CloseButton, value);
            AutomationProperties.SetName(CloseButton, value);
        }
    }

    /// <summary>Opens the viewer, zooming out of <paramref name="origin"/> when it is on screen.</summary>
    public void Open(
        Control? origin,
        string title,
        bool hasUnderworld,
        string startArea,
        bool showHiddenBlocks,
        Func<string, (CoursePreview? Course, string Info)> loader,
        Func<string, string> areaSwitchText)
    {
        _origin = origin;
        _loader = loader;
        _areaSwitchText = areaSwitchText;
        _areaFile = hasUnderworld ? startArea : MainArea;
        _isClosing = false;

        TitleText.Text = title;
        AreaButton.IsVisible = hasUnderworld;
        Viewer.ShowHiddenBlocks = showHiddenBlocks;
        SetZoom(1);
        UpdateButtons();
        LoadArea();

        IsVisible = true;
        Focus();
        UpdateLayout();
        Animate(opening: true);
    }

    public void Close()
    {
        if (!IsVisible || _isClosing)
        {
            return;
        }

        _isClosing = true;
        Animate(opening: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsOpen)
        {
            Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void LoadArea()
    {
        if (_loader == null)
        {
            return;
        }

        var (course, info) = _loader(_areaFile);
        Viewer.Course = course;
        InfoText.Text = info;
        UpdateButtons();
        Dispatcher.UIThread.Post(() =>
        {
            var maxY = Math.Max(0, ViewerScroll.Extent.Height - ViewerScroll.Viewport.Height);
            ViewerScroll.Offset = new Vector(0, maxY);
        }, DispatcherPriority.Background);
    }

    private void UpdateButtons()
    {
        AreaButton.Content = _areaSwitchText?.Invoke(_areaFile) ?? "";
        HiddenBlocksButton.Content = Viewer.ShowHiddenBlocks ? HideHiddenBlocksText : RevealHiddenBlocksText;
    }

    private void AreaButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _areaFile = _areaFile == SubArea ? MainArea : SubArea;
        LoadArea();
    }

    private void HiddenBlocksButton_OnClick(object? sender, RoutedEventArgs e)
    {
        Viewer.ShowHiddenBlocks = !Viewer.ShowHiddenBlocks;
        UpdateButtons();
    }

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        ViewerZoom.LayoutTransform = new ScaleTransform(_zoom, _zoom);
    }

    /// <summary>Zooms so the course point under <paramref name="anchor"/> (viewport coordinates) stays put.</summary>
    private void ZoomAt(double zoom, Point anchor)
    {
        var target = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (Math.Abs(target - _zoom) < 0.0001)
        {
            return;
        }

        var coursePoint = ViewerScroll.TranslatePoint(anchor, Viewer);
        SetZoom(target);
        ViewerScroll.UpdateLayout();
        if (coursePoint is { } point && Viewer.TranslatePoint(point, ViewerScroll) is { } now)
        {
            ViewerScroll.Offset = ClampOffset(ViewerScroll.Offset + (now - anchor));
        }
    }

    private Vector ClampOffset(Vector offset)
    {
        var maxX = Math.Max(0, ViewerScroll.Extent.Width - ViewerScroll.Viewport.Width);
        var maxY = Math.Max(0, ViewerScroll.Extent.Height - ViewerScroll.Viewport.Height);
        return new Vector(Math.Clamp(offset.X, 0, maxX), Math.Clamp(offset.Y, 0, maxY));
    }

    private void ViewerScroll_OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0)
        {
            return;
        }

        var factor = Math.Pow(WheelZoomStep, e.Delta.Y);
        ZoomAt(_zoom * factor, e.GetPosition(ViewerScroll));
        e.Handled = true;
    }

    private void ViewerScroll_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Leave the scrollbars alone.
        if (e.Source is Visual source && source.FindAncestorOfType<global::Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) != null)
        {
            return;
        }

        var point = e.GetCurrentPoint(ViewerScroll);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 2 && point.Properties.IsLeftButtonPressed)
        {
            ZoomAt(1, point.Position);
            e.Handled = true;
            return;
        }

        _isPanning = true;
        _panStart = point.Position;
        _panStartOffset = ViewerScroll.Offset;
        e.Pointer.Capture(ViewerScroll);
        e.Handled = true;
    }

    private void ViewerScroll_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPanning)
        {
            return;
        }

        var delta = e.GetPosition(ViewerScroll) - _panStart;
        ViewerScroll.Offset = ClampOffset(_panStartOffset - delta);
        e.Handled = true;
    }

    private void ViewerScroll_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPanning)
        {
            return;
        }

        _isPanning = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void Scrim_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    /// <summary>
    /// Zoom between the origin's rectangle and the card's final rectangle, fading the scrim alongside.
    /// Runs as a compositor animation on the render thread, so it stays smooth even when the UI thread is busy.
    /// A scale around a computed center point maps the card exactly onto the origin rectangle.
    /// </summary>
    private void Animate(bool opening)
    {
        var id = ++_animationId;
        var target = Card.Bounds;
        var from = GetOriginRect(target);
        var duration = opening ? OpenDuration : CloseDuration;
        var cardVisual = ElementComposition.GetElementVisual(Card);
        var scrimVisual = ElementComposition.GetElementVisual(Scrim);

        if (cardVisual == null || scrimVisual == null || target.Width <= 0 || target.Height <= 0)
        {
            Scrim.Opacity = 1;
            Finish();
            return;
        }

        // The big blurred shadow is costly to redraw every frame while the card scales, so it only
        // comes back once the card is at rest.
        Card.BoxShadow = default;

        var scaleX = from.Width / target.Width;
        var scaleY = from.Height / target.Height;
        cardVisual.CenterPoint = new Vector3D(
            CenterFor(from.X - target.X, scaleX),
            CenterFor(from.Y - target.Y, scaleY),
            0);

        var compositor = cardVisual.Compositor;
        Easing easing = opening ? new CubicEaseOut() : new CubicEaseIn();
        var small = new Vector3D(scaleX, scaleY, 1);
        var full = new Vector3D(1, 1, 1);

        var scale = compositor.CreateVector3DKeyFrameAnimation();
        scale.InsertKeyFrame(0f, opening ? small : full);
        scale.InsertKeyFrame(1f, opening ? full : small, easing);
        scale.Duration = duration;

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, opening ? 0f : 1f);
        fade.InsertKeyFrame(1f, opening ? 1f : 0f, easing);
        fade.Duration = duration;

        Scrim.Opacity = 1;
        cardVisual.StartAnimation("Scale", scale);
        scrimVisual.StartAnimation("Opacity", fade);

        DispatcherTimer.RunOnce(() =>
        {
            if (id == _animationId)
            {
                Finish();
            }
        }, duration);

        void Finish()
        {
            if (opening)
            {
                // Re-bind to the theme resource so it still follows light/dark.
                Card.Bind(Border.BoxShadowProperty, Card.GetResourceObservable("DsShadowLarge"));
                return;
            }

            IsVisible = false;
            _isClosing = false;
            Viewer.Course = null;
            Card.Bind(Border.BoxShadowProperty, Card.GetResourceObservable("DsShadowLarge"));
            Closed?.Invoke(this, EventArgs.Empty);
            _origin?.Focus();
        }
    }

    /// <summary>Center c for which scaling by <paramref name="scale"/> around c moves local 0 by <paramref name="shift"/>.</summary>
    private static double CenterFor(double shift, double scale) =>
        Math.Abs(1 - scale) < 0.0001 ? 0 : shift / (1 - scale);
    private Rect GetOriginRect(Rect target)
    {
        if (_origin is { IsEffectivelyVisible: true } origin &&
            origin.TranslatePoint(new Point(0, 0), this) is { } topLeft &&
            origin.Bounds.Width > 1 &&
            origin.Bounds.Height > 1)
        {
            return new Rect(topLeft, origin.Bounds.Size);
        }

        // No visible origin: zoom slightly from the center.
        var width = target.Width * 0.9;
        var height = target.Height * 0.9;
        return new Rect(target.Center.X - width / 2, target.Center.Y - height / 2, width, height);
    }
}
