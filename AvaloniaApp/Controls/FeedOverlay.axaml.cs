using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>
/// Overlay listing notifications or log entries with a search box and level filter chips.
/// The host gives it the source collection (newest first) and decides which actions rows offer.
/// </summary>
public partial class FeedOverlay : UserControl
{
    public static readonly StyledProperty<string> OpenLogTextProperty =
        AvaloniaProperty.Register<FeedOverlay, string>(nameof(OpenLogText), "Open Log");

    public static readonly StyledProperty<string> DeleteTextProperty =
        AvaloniaProperty.Register<FeedOverlay, string>(nameof(DeleteText), "Delete");

    private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(260);
    private static readonly TimeSpan CloseDuration = TimeSpan.FromMilliseconds(180);

    private readonly ObservableCollection<FeedEntry> _visible = [];
    private ObservableCollection<FeedEntry>? _source;
    private Control? _origin;
    private string _filter = "all";
    private bool _isClosing;
    private bool _refreshQueued;
    private int _animationId;
    private Func<int, int, string>? _countText;

    public FeedOverlay()
    {
        InitializeComponent();
        EntriesListBox.ItemsSource = _visible;
    }

    public event EventHandler<FeedEntry>? EntryDeleted;
    public event EventHandler<FeedEntry>? OpenLogRequested;
    public event EventHandler? ClearRequested;
    public event EventHandler? OpenFolderRequested;
    public event EventHandler? Closed;

    public string OpenLogText
    {
        get => GetValue(OpenLogTextProperty);
        set => SetValue(OpenLogTextProperty, value);
    }

    public string DeleteText
    {
        get => GetValue(DeleteTextProperty);
        set => SetValue(DeleteTextProperty, value);
    }

    /// <summary>Label of the "API Server" filter; null hides it (the notifications have no such entries).</summary>
    public string? ApiFilterText
    {
        get => FilterApiButton.Content as string;
        set
        {
            FilterApiButton.Content = value;
            FilterApiButton.IsVisible = value != null;
        }
    }

    /// <summary>Rows get a delete button.</summary>
    public bool AllowDelete { get; set; }

    /// <summary>Error rows get an "Open Log" button.</summary>
    public bool AllowOpenLog { get; set; }

    public bool ShowCopyButton
    {
        get => CopyButton.IsVisible;
        set => CopyButton.IsVisible = value;
    }

    public bool ShowOpenFolderButton
    {
        get => OpenFolderButton.IsVisible;
        set => OpenFolderButton.IsVisible = value;
    }

    public bool IsOpen => IsVisible && !_isClosing;

    public void SetSource(ObservableCollection<FeedEntry> source)
    {
        if (_source != null)
        {
            _source.CollectionChanged -= Source_OnCollectionChanged;
        }

        _source = source;
        _source.CollectionChanged += Source_OnCollectionChanged;
        Refresh();
    }

    /// <summary>Texts in the current app language. <paramref name="countText"/> gets (shown, total).</summary>
    public void SetTexts(
        string title,
        string searchWatermark,
        string all,
        string info,
        string warnings,
        string errors,
        string clear,
        string close,
        string copy,
        string openFolder,
        string empty,
        Func<int, int, string> countText)
    {
        TitleText.Text = title;
        SearchTextBox.Watermark = searchWatermark;
        FilterAllButton.Content = all;
        FilterInfoButton.Content = info;
        FilterWarningButton.Content = warnings;
        FilterErrorButton.Content = errors;
        ClearButton.Content = clear;
        CopyButton.Content = copy;
        OpenFolderButton.Content = openFolder;
        EmptyText.Text = empty;
        ToolTip.SetTip(CloseButton, close);
        AutomationProperties.SetName(CloseButton, close);
        _countText = countText;
        UpdateInfo();
    }

    /// <summary>Opens the overlay from <paramref name="origin"/>, optionally preset to one level filter.</summary>
    public void Open(Control? origin, string? filter = null)
    {
        _origin = origin;
        _isClosing = false;
        if (filter != null)
        {
            SetFilter(filter);
        }

        Refresh();
        IsVisible = true;
        UpdateLayout();
        SearchTextBox.Focus();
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

    private void Source_OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsVisible || _refreshQueued)
        {
            return;
        }

        // Many entries can arrive at once (a refresh run); rebuild the list once per batch.
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshQueued = false;
            Refresh();
        }, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        if (_source == null)
        {
            return;
        }

        var search = SearchTextBox.Text?.Trim() ?? "";
        _visible.Clear();
        foreach (var entry in _source)
        {
            if (!MatchesFilter(entry) || !entry.Matches(search))
            {
                continue;
            }

            entry.CanDelete = AllowDelete;
            entry.CanOpenLog = AllowOpenLog;
            _visible.Add(entry);
        }

        EmptyText.IsVisible = _visible.Count == 0;
        UpdateInfo();
    }

    private bool MatchesFilter(FeedEntry entry) => _filter switch
    {
        "info" => entry.IsInfo,
        "warning" => entry.IsWarning,
        "error" => entry.IsError,
        "api" => entry.Source == SMMDownloader.Avalonia.Services.AppLog.ApiServerSource,
        _ => true
    };

    private void UpdateInfo()
    {
        var total = _source?.Count ?? 0;
        InfoText.Text = _countText?.Invoke(_visible.Count, total) ??
                        string.Format(CultureInfo.InvariantCulture, "{0} / {1}", _visible.Count, total);
        var errors = _source?.Count(entry => entry.IsError) ?? 0;
        var warnings = _source?.Count(entry => entry.IsWarning) ?? 0;
        FilterErrorButton.IsVisible = true;
        FilterWarningButton.IsVisible = warnings > 0 || _filter == "warning";
        ToolTip.SetTip(FilterErrorButton, errors.ToString(CultureInfo.InvariantCulture));
    }

    private void SetFilter(string filter)
    {
        _filter = filter;
        foreach (var button in new[] { FilterAllButton, FilterInfoButton, FilterWarningButton, FilterErrorButton, FilterApiButton })
        {
            button.Classes.Set("selected", string.Equals(button.Tag as string, filter, StringComparison.Ordinal));
        }
    }

    private void FilterButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string filter })
        {
            SetFilter(filter);
            Refresh();
        }
    }

    private void SearchTextBox_OnTextChanged(object? sender, TextChangedEventArgs e) => Refresh();

    private void DeleteButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is FeedEntry entry)
        {
            EntryDeleted?.Invoke(this, entry);
        }
    }

    private void OpenLogButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is FeedEntry entry)
        {
            OpenLogRequested?.Invoke(this, entry);
        }
    }

    private void ClearButton_OnClick(object? sender, RoutedEventArgs e) => ClearRequested?.Invoke(this, EventArgs.Empty);

    private void OpenFolderButton_OnClick(object? sender, RoutedEventArgs e) =>
        OpenFolderRequested?.Invoke(this, EventArgs.Empty);

    private async void CopyButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null)
        {
            return;
        }

        var text = string.Join(Environment.NewLine, _visible.Reverse().Select(entry => entry.ToLogLine()));
        await clipboard.SetTextAsync(text);
    }

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void Scrim_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    /// <summary>Same zoom-out-of-the-origin animation as the course viewer overlay.</summary>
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
            _visible.Clear();
            Closed?.Invoke(this, EventArgs.Empty);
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
