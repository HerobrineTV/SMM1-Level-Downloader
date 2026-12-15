using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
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

    public CourseViewerOverlay()
    {
        InitializeComponent();
    }

    public event EventHandler? Closed;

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

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void Scrim_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    /// <summary>
    /// Zoom between the origin's rectangle and the card's final rectangle with a scale + translate
    /// transform (top-left origin), fading the scrim alongside.
    /// </summary>
    private void Animate(bool opening)
    {
        var id = ++_animationId;
        var target = Card.Bounds;
        var from = GetOriginRect(target);
        var duration = opening ? OpenDuration : CloseDuration;
        var clock = Stopwatch.StartNew();
        var topLevel = TopLevel.GetTopLevel(this);

        void Frame(TimeSpan _)
        {
            if (id != _animationId)
            {
                return;
            }

            var linear = Math.Clamp(clock.Elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
            // 0 = at origin, 1 = full card.
            var progress = opening ? EaseOutCubic(linear) : 1 - EaseInCubic(linear);
            ApplyFrame(from, target, progress);

            if (linear < 1)
            {
                topLevel?.RequestAnimationFrame(Frame);
                return;
            }

            if (!opening)
            {
                IsVisible = false;
                _isClosing = false;
                Viewer.Course = null;
                Closed?.Invoke(this, EventArgs.Empty);
                _origin?.Focus();
            }
        }

        ApplyFrame(from, target, opening ? 0 : 1);
        if (topLevel == null)
        {
            Frame(TimeSpan.Zero);
            return;
        }

        topLevel.RequestAnimationFrame(Frame);
    }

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

    private void ApplyFrame(Rect from, Rect target, double progress)
    {
        if (target.Width <= 0 || target.Height <= 0)
        {
            return;
        }

        var scaleX = Lerp(from.Width / target.Width, 1, progress);
        var scaleY = Lerp(from.Height / target.Height, 1, progress);
        var offsetX = Lerp(from.X - target.X, 0, progress);
        var offsetY = Lerp(from.Y - target.Y, 0, progress);
        Card.RenderTransform = new MatrixTransform(new Matrix(scaleX, 0, 0, scaleY, offsetX, offsetY));
        Card.Opacity = Lerp(0.35, 1, Math.Min(1, progress * 1.6));
        Scrim.Opacity = progress;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);
    private static double EaseInCubic(double t) => t * t * t;
}
