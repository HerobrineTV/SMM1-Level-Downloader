using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>Small overlay behind the "Donate" buttons: one tile each for Ko-fi and GitHub Sponsors.</summary>
public partial class DonateOverlay : UserControl
{
    public const string KofiUrl = "https://ko-fi.com/herobrinetvv";
    public const string SponsorsUrl = "https://github.com/sponsors/HerobrineTV";

    private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan CloseDuration = TimeSpan.FromMilliseconds(170);

    private Control? _origin;
    private bool _isClosing;
    private bool _settingContribute;
    private int _animationId;

    public DonateOverlay()
    {
        InitializeComponent();
    }

    public bool IsOpen => IsVisible && !_isClosing;

    /// <summary>The user flipped the "help fill the level database" switch (the opt-in from the settings).</summary>
    public event EventHandler<bool>? ContributeChanged;

    /// <summary>The user wants the full explanation in the settings.</summary>
    public event EventHandler? ContributeDetailsRequested;

    /// <summary>Mirrors the opt-in setting without raising <see cref="ContributeChanged"/>.</summary>
    public bool ContributeEnabled
    {
        get => ContributeToggle.IsChecked == true;
        set
        {
            _settingContribute = true;
            try
            {
                ContributeToggle.IsChecked = value;
            }
            finally
            {
                _settingContribute = false;
            }
        }
    }

    public void SetContributeTexts(string title, string hint, string more)
    {
        ContributeTitleText.Text = title;
        ContributeHintText.Text = hint;
        ContributeMoreText.Text = more;
        AutomationProperties.SetName(ContributeToggle, title);
    }

    /// <summary>Texts in the current app language.</summary>
    public void SetTexts(string title, string description, string kofiHint, string sponsorsHint, string note, string close)
    {
        TitleText.Text = title;
        DescriptionText.Text = description;
        KofiHintText.Text = kofiHint;
        SponsorsHintText.Text = sponsorsHint;
        NoteText.Text = note;
        ToolTip.SetTip(CloseButton, close);
        AutomationProperties.SetName(CloseButton, close);
    }

    /// <summary>Opens the overlay, zooming out of <paramref name="origin"/>.</summary>
    public void Open(Control? origin)
    {
        _origin = origin;
        _isClosing = false;
        IsVisible = true;
        UpdateLayout();
        Focus();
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

    private void KofiButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl(KofiUrl);
        Close();
    }

    private void SponsorsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl(SponsorsUrl);
        Close();
    }

    private void ContributeToggle_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!_settingContribute)
        {
            ContributeChanged?.Invoke(this, ContributeToggle.IsChecked == true);
        }
    }

    private void ContributeMoreButton_OnClick(object? sender, RoutedEventArgs e)
    {
        Close();
        ContributeDetailsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void Scrim_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    /// <summary>Same zoom-out-of-the-origin animation as the other overlays.</summary>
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
            Card.Bind(Border.BoxShadowProperty, Card.GetResourceObservable("DsShadowLarge"));
            if (opening)
            {
                return;
            }

            IsVisible = false;
            _isClosing = false;
            _origin?.Focus();
        }
    }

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

        var width = target.Width * 0.9;
        var height = target.Height * 0.9;
        return new Rect(target.Center.X - width / 2, target.Center.Y - height / 2, width, height);
    }
}
