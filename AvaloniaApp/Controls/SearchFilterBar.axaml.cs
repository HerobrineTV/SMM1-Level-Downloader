using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>
/// The search options of the Download tab in one row: a chip per filter topic (the inputs open in a
/// flyout below it) and the sorting on the right. A chip with active filters shows their values.
/// </summary>
public partial class SearchFilterBar : UserControl
{
    private const string DescendingIcon = "M12,4 L12,20 M6,14 L12,20 L18,14";
    private const string AscendingIcon = "M12,20 L12,4 M6,10 L12,4 L18,10";

    // Clear rate ranges in percent, close to how the game groups its 100 Mario Challenge.
    private static readonly (string Key, double Min, double Max)[] Difficulties =
    [
        ("DifficultyEasy", 35, 100), ("DifficultyNormal", 10, 35), ("DifficultyExpert", 1, 10), ("DifficultySuperExpert", 0, 1)
    ];

    /// <summary>
    /// API sort keys in display order; null starts a group. "firstclear" is left out on purpose: the database
    /// has no first clear time for any level.
    /// </summary>
    private static readonly (string? Tag, string TextKey)[] SortOptions =
    [
        (null, "SortGroupLevel"),
        ("entry", "OrderByNewest"), ("uploaddate", "OrderByUploadDate"),
        (null, "SortGroupStats"),
        ("stars", "OrderByStars"), ("clearrate", "OrderByClearRate"), ("attempts", "OrderByAttempts"),
        ("clears", "OrderByClears"), ("failures", "OrderByFailures"), ("downloads", "OrderByDownloads"),
        ("worldrecord", "OrderByWorldRecord"),
        (null, "SortGroupCourse"),
        ("gamestyle", "OrderByGameStyle"), ("theme", "OrderByTheme"), ("objcount", "OrderByObjectCount"),
        ("coursewidth", "OrderByCourseLength"), ("timelimit", "OrderByTimeLimit"),
        ("clearcheckdeaths", "OrderByClearCheckDeaths"), ("edittime", "OrderByEditTime")
    ];

    private readonly List<(Button Chip, string TextKey, Func<bool> IsSelected)> _presets = [];
    private Func<string, string> _text = key => key;
    private string _orderDirection = "desc";
    private string _reportedState = "";
    private bool _isLoading = true;

    /// <summary>The user changed the search options: a flyout with changes was closed, or sorting or reset was clicked.</summary>
    public event EventHandler? OptionsChanged;

    public SearchFilterBar()
    {
        InitializeComponent();

        foreach (var (tag, _) in SortOptions)
        {
            SortComboBox.Items.Add(tag == null
                ? new ComboBoxItem { IsEnabled = false, Classes = { "dsGroup" } }
                : new ComboBoxItem { Tag = tag });
        }

        AddDifficultyPresets();
        AddYearPresets();

        foreach (var box in NumberBoxes)
        {
            box.TextChanged += (_, _) => UpdateChips();
            box.KeyDown += NumberBox_OnKeyDown;
        }

        foreach (var checkBox in new[] { LevelNameCheckBox, LevelIdCheckBox, CreatorNameCheckBox, CreatorIdCheckBox })
        {
            checkBox.IsCheckedChanged += SearchInCheckBox_OnChanged;
        }

        CourseFileCheckBox.IsCheckedChanged += (_, _) => UpdateChips();
        StyleBar.FilterChanged += (_, _) => UpdateChips();
        UploadFromPicker.SelectedDateChanged += (_, _) => UpdateChips();
        UploadToPicker.SelectedDateChanged += (_, _) => UpdateChips();
        SortComboBox.SelectionChanged += SortComboBox_OnSelectionChanged;
        foreach (var flyout in Flyouts)
        {
            flyout.Closed += (_, _) => ReportChange();
        }

        Load(new SearchParams());
    }

    private TextBox[] NumberBoxes =>
    [
        MinStarsBox, MaxStarsBox, MinClearRateBox, MaxClearRateBox, MinAttemptsBox, MaxAttemptsBox, MinClearsBox, MaxClearsBox,
        MinObjectsBox, MaxObjectsBox, MinTimeLimitBox, MaxTimeLimitBox
    ];

    private IEnumerable<FlyoutBase> Flyouts =>
        new[] { SearchInChip, StyleChip, DifficultyChip, StatsChip, CourseChip, DateChip }.Select(chip => chip.Flyout!);

    /// <summary>Shows the given options without raising <see cref="OptionsChanged"/>.</summary>
    public void Load(SearchParams options)
    {
        _isLoading = true;
        try
        {
            // The API needs at least one place to search in.
            LevelNameCheckBox.IsChecked = options.LevelName || !(options.LevelID || options.CreatorName || options.CreatorID);
            LevelIdCheckBox.IsChecked = options.LevelID;
            CreatorNameCheckBox.IsChecked = options.CreatorName;
            CreatorIdCheckBox.IsChecked = options.CreatorID;

            var filters = options.Filters ?? new SearchFilters();
            LoadFilters(filters);
            _orderDirection = filters.OrderDirection == "asc" ? "asc" : "desc";
            // An option that no longer exists falls back to the default sorting.
            SelectSort(filters.OrderBy);
        }
        finally
        {
            _isLoading = false;
        }

        UpdateChips();
        UpdateSortDirection();
        _reportedState = State();
    }

    /// <summary>Writes the shown options into <paramref name="options"/>.</summary>
    public void Save(SearchParams options)
    {
        options.LevelName = LevelNameCheckBox.IsChecked == true;
        options.LevelID = LevelIdCheckBox.IsChecked == true;
        options.CreatorName = CreatorNameCheckBox.IsChecked == true;
        options.CreatorID = CreatorIdCheckBox.IsChecked == true;
        options.Filters = ReadFilters();
    }

    /// <summary>Sets all texts; call again when the UI language changes.</summary>
    public void ApplyTexts(Func<string, string> text)
    {
        _text = text;
        SearchInTitle.Text = text("SearchIn");
        LevelNameCheckBox.Content = text("LevelName");
        LevelIdCheckBox.Content = text("LevelId");
        CreatorNameCheckBox.Content = text("CreatorName");
        CreatorIdCheckBox.Content = text("CreatorId");
        StyleTitle.Text = text("FilterStyle");
        StyleBar.ClearToolTip = text("FilterStyleClear");
        DifficultyTitle.Text = text("FilterDifficulty");
        StatsTitle.Text = text("FilterStats");
        CourseTitle.Text = text("FilterCourse");
        DateTitle.Text = text("FilterDate");
        ClearRateLabel.Text = text("OrderByClearRate") + " (%)";
        StarsLabel.Text = text("OrderByStars");
        AttemptsLabel.Text = text("FilterAttempts");
        ClearsLabel.Text = text("OrderByClears");
        ObjectsLabel.Text = text("FilterObjects");
        TimeLimitLabel.Text = text("OrderByTimeLimit");
        CourseFileCheckBox.Content = text("FilterOnlyWithCourseFile");
        StyleHintText.Text = CourseHintText.Text = text("FilterDetailsHint");
        UploadFromPicker.Watermark = text("FilterFrom");
        UploadToPicker.Watermark = text("FilterTo");
        ToolTip.SetTip(ResetButton, text("FilterReset"));
        AutomationProperties.SetName(ResetButton, text("FilterReset"));
        ToolTip.SetTip(SortComboBox, text("SortBy"));
        AutomationProperties.SetName(SortComboBox, text("SortBy"));

        foreach (var box in NumberBoxes)
        {
            var isMin = box.Name!.StartsWith("Min", StringComparison.Ordinal);
            box.Watermark = text(isMin ? "FilterFrom" : "FilterTo");
        }

        foreach (var (chip, key, _) in _presets)
        {
            if (key.Length > 0)
            {
                chip.Content = text(key);
            }
        }

        for (var i = 0; i < SortOptions.Length; i++)
        {
            ((ComboBoxItem)SortComboBox.Items[i]!).Content = text(SortOptions[i].TextKey);
        }

        UpdateChips();
        UpdateSortDirection();
    }

    private void LoadFilters(SearchFilters filters)
    {
        MinStarsBox.Text = Number(filters.MinStars);
        MaxStarsBox.Text = Number(filters.MaxStars);
        MinClearRateBox.Text = Number(filters.MinClearRate);
        MaxClearRateBox.Text = Number(filters.MaxClearRate);
        MinAttemptsBox.Text = Number(filters.MinAttempts);
        MaxAttemptsBox.Text = Number(filters.MaxAttempts);
        MinClearsBox.Text = Number(filters.MinClears);
        MaxClearsBox.Text = Number(filters.MaxClears);
        MinObjectsBox.Text = Number(filters.MinObjects);
        MaxObjectsBox.Text = Number(filters.MaxObjects);
        MinTimeLimitBox.Text = Number(filters.MinTimeLimit);
        MaxTimeLimitBox.Text = Number(filters.MaxTimeLimit);
        UploadFromPicker.SelectedDate = ParseDate(filters.UploadFrom);
        UploadToPicker.SelectedDate = ParseDate(filters.UploadTo);
        StyleBar.SetSelection(
            filters.GameStyles.Select(CourseStyleInfo.ParseGameStyle),
            filters.Themes.Select(CourseStyleInfo.ParseTheme));
        CourseFileCheckBox.IsChecked = filters.OnlyWithCourseFile;
    }

    private SearchFilters ReadFilters()
    {
        // Swapped bounds (from 50 to 10) are read the way they were meant.
        var stars = Ordered(ParseInteger(MinStarsBox.Text), ParseInteger(MaxStarsBox.Text));
        var clearRate = Ordered(ParseNumber(MinClearRateBox.Text, 100), ParseNumber(MaxClearRateBox.Text, 100));
        var attempts = Ordered(ParseInteger(MinAttemptsBox.Text), ParseInteger(MaxAttemptsBox.Text));
        var clears = Ordered(ParseInteger(MinClearsBox.Text), ParseInteger(MaxClearsBox.Text));
        // The API rejects larger values for these two.
        var objects = Ordered(ParseInteger(MinObjectsBox.Text, 100000), ParseInteger(MaxObjectsBox.Text, 100000));
        var timeLimit = Ordered(ParseInteger(MinTimeLimitBox.Text, 1000), ParseInteger(MaxTimeLimitBox.Text, 1000));
        var upload = Ordered(UploadFromPicker.SelectedDate, UploadToPicker.SelectedDate);
        return new SearchFilters
        {
            MinStars = stars.Min,
            MaxStars = stars.Max,
            MinClearRate = clearRate.Min,
            MaxClearRate = clearRate.Max,
            MinAttempts = attempts.Min,
            MaxAttempts = attempts.Max,
            MinClears = clears.Min,
            MaxClears = clears.Max,
            MinObjects = objects.Min,
            MaxObjects = objects.Max,
            MinTimeLimit = timeLimit.Min,
            MaxTimeLimit = timeLimit.Max,
            UploadFrom = upload.Min?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            UploadTo = upload.Max?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            GameStyles = StyleBar.SelectedGameStyles.Select(GameStyleApiCode).OfType<string>().Order().ToList(),
            Themes = StyleBar.SelectedThemes.Select(theme => (int)theme - 1).Where(theme => theme >= 0).Order().ToList(),
            OnlyWithCourseFile = CourseFileCheckBox.IsChecked == true,
            OrderBy = SelectedSort,
            OrderDirection = _orderDirection
        };
    }

    // ---- Chips ----

    private void UpdateChips()
    {
        if (_isLoading)
        {
            return;
        }

        var filters = ReadFilters();
        var places = new[] { LevelNameCheckBox, LevelIdCheckBox, CreatorNameCheckBox, CreatorIdCheckBox }
            .Where(box => box.IsChecked == true)
            .Select(box => box.Content?.ToString());
        SearchInChipText.Text = $"{_text("SearchIn")}: {string.Join(", ", places)}";

        SetChip(DifficultyChip, DifficultyChipText, "FilterDifficulty",
            ClearRateSummary(filters.MinClearRate, filters.MaxClearRate));
        SetChip(StatsChip, StatsChipText, "FilterStats",
            Range(filters.MinStars, filters.MaxStars, _text("OrderByStars")),
            Range(filters.MinAttempts, filters.MaxAttempts, _text("FilterAttempts")),
            Range(filters.MinClears, filters.MaxClears, _text("OrderByClears")));
        SetChip(CourseChip, CourseChipText, "FilterCourse",
            Range(filters.MinObjects, filters.MaxObjects, _text("FilterObjects")),
            Range(filters.MinTimeLimit, filters.MaxTimeLimit, _text("OrderByTimeLimit")),
            filters.OnlyWithCourseFile ? _text("FilterCourseFileShort") : null);
        SetChip(DateChip, DateChipText, "FilterDate", DateSummary(ParseDate(filters.UploadFrom), ParseDate(filters.UploadTo)));
        UpdateStyleChip();

        foreach (var (chip, _, isSelected) in _presets)
        {
            chip.Classes.Set("selected", isSelected());
        }

        ResetButton.IsVisible = filters.HasRangeFilter;
    }

    private void SetChip(Button chip, TextBlock label, string titleKey, params string?[] values)
    {
        var summary = string.Join(" · ", values.Where(value => value != null));
        var isActive = summary.Length > 0;
        label.Text = isActive ? summary : _text(titleKey);
        chip.Classes.Set("selected", isActive);
        // The chip no longer shows its topic then, and long summaries are cut off.
        ToolTip.SetTip(chip, isActive ? $"{_text(titleKey)}: {summary}" : null);
        AutomationProperties.SetName(chip, isActive ? $"{_text(titleKey)}: {summary}" : _text(titleKey));
    }

    // Game styles and themes are quicker to recognize by their icons than by their names.
    private void UpdateStyleChip()
    {
        var styles = CourseStyleNames.AllGameStyles.Where(StyleBar.SelectedGameStyles.Contains).ToList();
        var themes = CourseStyleNames.AllThemes.Where(StyleBar.SelectedThemes.Contains).ToList();
        SetChip(StyleChip, StyleChipText, "FilterStyleShort",
            styles.Select(CourseStyleNames.GameStyleName).Concat(themes.Select(CourseStyleNames.ThemeName)).ToArray());
        StyleChipIcons.Children.Clear();
        StyleChipIcons.Children.AddRange(styles.Select(style => new GameStyleBadge { GameStyle = style, Height = 16 }));
        StyleChipIcons.Children.AddRange(themes.Select(theme => new CourseThemeBadge { Theme = theme, Width = 16, Height = 16 }));
        StyleChipIcons.IsVisible = StyleBar.IsActive;
        StyleChipText.IsVisible = !StyleBar.IsActive;
    }

    private string? ClearRateSummary(double? min, double? max)
    {
        if (min == null && max == null)
        {
            return null;
        }

        var preset = Difficulties.FirstOrDefault(difficulty => difficulty.Min == min && difficulty.Max == max);
        return preset.Key != null ? _text(preset.Key) : Range(min, max, _text("OrderByClearRate")) + " %";
    }

    private static string? DateSummary(DateTime? from, DateTime? to)
    {
        if (from is { Month: 1, Day: 1 } start && to is { Month: 12, Day: 31 } end && start.Year == end.Year)
        {
            return start.Year.ToString(CultureInfo.InvariantCulture);
        }

        return (from, to) switch
        {
            (null, null) => null,
            (not null, null) => $"≥ {from:d}",
            (null, not null) => $"≤ {to:d}",
            _ => $"{from:d} – {to:d}"
        };
    }

    private static string? Range<T>(T? min, T? max, string name) where T : struct, IFormattable
    {
        return (min, max) switch
        {
            (null, null) => null,
            (not null, null) => $"{name} ≥ {Number(min)}",
            (null, not null) => $"{name} ≤ {Number(max)}",
            _ when min.Equals(max) => $"{name} {Number(min)}",
            _ => $"{name} {Number(min)}–{Number(max)}"
        };
    }

    // ---- Presets ----

    private void AddDifficultyPresets()
    {
        foreach (var (key, min, max) in Difficulties)
        {
            AddPreset(DifficultyPresets, key, null,
                () => ParseNumber(MinClearRateBox.Text, 100) == min && ParseNumber(MaxClearRateBox.Text, 100) == max,
                selected =>
                {
                    MinClearRateBox.Text = selected ? Number<double>(min) : "";
                    MaxClearRateBox.Text = selected ? Number<double>(max) : "";
                });
        }
    }

    // The upload service was open from 2015 to 2021.
    private void AddYearPresets()
    {
        for (var year = 2015; year <= 2021; year++)
        {
            var from = new DateTime(year, 1, 1);
            var to = new DateTime(year, 12, 31);
            AddPreset(YearPresets, "", year.ToString(CultureInfo.InvariantCulture),
                () => UploadFromPicker.SelectedDate?.Date == from && UploadToPicker.SelectedDate?.Date == to,
                selected =>
                {
                    UploadFromPicker.SelectedDate = selected ? from : null;
                    UploadToPicker.SelectedDate = selected ? to : null;
                });
        }
    }

    private void AddPreset(Panel panel, string textKey, string? content, Func<bool> isSelected, Action<bool> apply)
    {
        var chip = new Button { Content = content, Classes = { "dsChip" }, Margin = default };
        chip.Click += (_, _) => apply(!isSelected());
        _presets.Add((chip, textKey, isSelected));
        panel.Children.Add(chip);
    }

    // ---- Input ----

    private void SearchInCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!_isLoading && sender is CheckBox { IsChecked: false } checkBox &&
            LevelNameCheckBox.IsChecked != true && LevelIdCheckBox.IsChecked != true &&
            CreatorNameCheckBox.IsChecked != true && CreatorIdCheckBox.IsChecked != true)
        {
            // Without any place to search in the API answers with an error.
            checkBox.IsChecked = true;
            return;
        }

        UpdateChips();
    }

    private void NumberBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return))
        {
            return;
        }

        e.Handled = true;
        foreach (var flyout in Flyouts.Where(flyout => flyout.IsOpen))
        {
            flyout.Hide();
        }
    }

    private void ResetButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _isLoading = true;
        LoadFilters(new SearchFilters());
        _isLoading = false;
        UpdateChips();
        ReportChange();
    }

    private void ReportChange()
    {
        var state = State();
        if (_isLoading || state == _reportedState)
        {
            return;
        }

        _reportedState = state;
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private string State() =>
        $"{LevelNameCheckBox.IsChecked}|{LevelIdCheckBox.IsChecked}|{CreatorNameCheckBox.IsChecked}|{CreatorIdCheckBox.IsChecked}|" +
        ReadFilters().ToQueryString();

    // ---- Sorting ----

    private string SelectedSort => (SortComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "entry";

    private void SelectSort(string? tag)
    {
        var items = SortComboBox.Items.OfType<ComboBoxItem>().ToList();
        SortComboBox.SelectedItem = items.FirstOrDefault(item => item.Tag != null && Equals(item.Tag, tag)) ??
                                    items.First(item => Equals(item.Tag, "entry"));
    }

    private void SortComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        // Start with the end people look for: the fastest world record, otherwise the highest or newest.
        _orderDirection = SelectedSort == "worldrecord" ? "asc" : "desc";
        UpdateSortDirection();
        ReportChange();
    }

    private void SortDirectionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _orderDirection = _orderDirection == "asc" ? "desc" : "asc";
        UpdateSortDirection();
        ReportChange();
    }

    private void UpdateSortDirection()
    {
        var ascending = _orderDirection == "asc";
        SortDirectionIcon.Data = StreamGeometry.Parse(ascending ? AscendingIcon : DescendingIcon);
        SortDirectionText.Text = _text(SelectedSort switch
        {
            "entry" or "uploaddate" or "edittime" => ascending ? "SortOldest" : "SortNewest",
            "worldrecord" => ascending ? "SortFastest" : "SortSlowest",
            "coursewidth" => ascending ? "SortShortest" : "SortLongest",
            "gamestyle" or "theme" => ascending ? "OrderAscending" : "OrderDescending",
            _ => ascending ? "SortLowest" : "SortHighest"
        });
    }

    // ---- Values ----

    private static string? GameStyleApiCode(GameStyle style) => style switch
    {
        GameStyle.Smb1 => "M1",
        GameStyle.Smb3 => "M3",
        GameStyle.Smw => "MW",
        GameStyle.Nsmbu => "WU",
        _ => null
    };

    private static (T? Min, T? Max) Ordered<T>(T? min, T? max) where T : struct, IComparable<T> =>
        min.HasValue && max.HasValue && min.Value.CompareTo(max.Value) > 0 ? (max, min) : (min, max);

    private static string Number<T>(T? value) where T : struct, IFormattable =>
        value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    // Whole-number filters (stars, attempts, clears); "1,000" and "1.000" are not accepted as thousands.
    private static int? ParseInteger(string? text, int max = int.MaxValue)
    {
        var value = ParseNumber(text, max);
        return value.HasValue ? (int)Math.Floor(value.Value) : null;
    }

    // Empty or invalid input means "no filter"; accepts "2.5", "2,5" and "2.5%".
    private static double? ParseNumber(string? text, double max)
    {
        var trimmed = text?.Trim().TrimEnd('%').Trim().Replace(',', '.');
        if (string.IsNullOrEmpty(trimmed) ||
            !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value))
        {
            return null;
        }

        return Math.Clamp(value, 0, max);
    }
}
