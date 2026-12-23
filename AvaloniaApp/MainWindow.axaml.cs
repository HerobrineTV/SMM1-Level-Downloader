using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

public sealed partial class MainWindow : Window
{
    private const string ApiPingUrl = "https://api.bobac-analytics.com/smm1/ping";
    private const string ArchivePingUrl = "https://web.archive.org/__wb/sparkline?output=json&url=https%3A%2F%2Fexample.com&collection=web";
    private const string GithubReleasesUrl = "https://api.github.com/repos/HerobrineTV/SMM1-Level-Downloader/releases";
    private const string CurrentReleaseTag = "RC2_V2.0.0";
    private const string LevelBackupsFolderName = "LevelBackups";
    private const string SavedMovePlaceholderTag = "__move_placeholder";

    private readonly ProjectPaths _paths = new();
    private readonly AppThemeService _themeService = new();
    private readonly JsonStore _store;
    private readonly DataMigrationService _dataMigrationService;
    private readonly LevelApiClient _apiClient = new();
    private readonly LevelDownloadService _downloadService;
    private readonly SmmCourseParser _courseParser = new();
    private readonly CemuSaveService _cemuSaveService;
    private readonly StandardSoundService _standardSoundService;
    private readonly ThumbnailLoader _thumbnailLoader = new();
    private readonly MiiImageLoader _miiImageLoader = new();
    private readonly HttpClient _statusHttpClient = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly ObservableCollection<object> _searchResults = [];
    private readonly LoadMoreSearchResultsItem _loadMoreSearchResultsItem = new();
    private readonly ObservableCollection<LevelInfo> _profileLevels = [];
    private readonly ObservableCollection<LevelInfo> _profileWorldRecordLevels = [];
    private readonly Dictionary<long, LevelInfo?> _cemuApiLevelCache = [];
    private readonly ObservableCollection<CoursebotCell> _coursebotCells = [];
    private readonly ObservableCollection<CoursebotCell> _coursebotHiddenCells = [];
    private SmmSaveFile? _saveFile;
    private CoursebotCell? _selectedCoursebotCell;
    private CancellationTokenSource? _cemuDetailsCts;
    private string? _profileWorldRecordsLoadedFor;
    private bool _profileShowingWorldRecords;
    private readonly ObservableCollection<SavedLevelNode> _savedNodes = [];
    private readonly ObservableCollection<SavedLevelNode> _cemuNodes = [];
    private readonly ObservableCollection<LevelInfo> _cemuReplaceResults = [];
    private readonly ObservableCollection<FeedEntry> _notifications = [];
    private readonly ObservableCollection<ReleaseNoteEntry> _changeNotes = [];
    private readonly Dictionary<long, DownloadState> _downloadStates = [];
    private IReadOnlyList<LevelInfo> _allSavedLevels = [];
    private IReadOnlyList<SavedLevelNode> _allSavedNodes = [];
    private IReadOnlyList<ReleaseNoteEntry> _allChangeNotes = [];
    private AppSettings _settings = new();
    private CancellationTokenSource? _workCts;
    private string _currentSearchPhrase = "";
    private SearchFilters? _currentSearchFilters;
    private int _currentSearchPage = 1;
    private bool _isLoadingSearchPage;
    private bool _hasMoreSearchPages;
    private LevelInfo? _selectedSearchResult;
    private LevelInfo? _lastMultiSelectedSearchResult;
    private string _currentProfileUserName = "";
    private LevelInfo? _selectedPreviewLevel;
    private SavedLevelNode? _selectedSavedNode;
    private SavedLevelNode? _selectedPackNode;
    private SavedLevelNode? _lastMultiSelectedSavedNode;
    private SavedLevelNode? _selectedCemuNode;
    private LevelInfo? _selectedCemuReplacementLevel;
    private string _selectedPreviewFile = "course_data.cdt";
    private string _selectedCemuPreviewFile = "course_data.cdt";
    private LevelInfo? _largeViewerLevel;
    private string _largeViewerFile = "course_data.cdt";
    private bool _returnToProfilePageFromViewer;
    private bool _returnToCemuLevelPageFromProfile;
    private bool? _isApiOnline;
    private long? _apiLatencyMs;
    private bool? _isArchiveOnline;
    private long? _archiveLatencyMs;
    private string? _availableUpdateVersion;
    private string? _availableUpdateUrl;
    private string? _availableUpdateAssetName;
    private string? _availableUpdateAssetDownloadUrl;
    private string? _availableUpdateSha256;
    private bool _isUpdating;
    private bool _startupInitialized;
    private bool _isApplyingPackNameSuggestion;
    private bool _isRefreshingAllDownloadedData;
    private bool _isLoadingCemuProfiles;
    private bool _isLoadingSettings;
    private bool _isUpdatingSavedMovePackComboBox;
    private bool _isSavedMultiSelectMode;
    private bool _isDownloadMultiSelectMode;
    private int _notificationSequence;

    public MainWindow()
    {
        ArchiveUserAgent.Value = $"SMM1-Level-Downloader/{CurrentReleaseTag} (+{ArchiveUserAgent.ProjectUrl})";
        InitializeComponent();
        AppLog.Initialize(Path.Combine(_paths.DataDirectory, "Logs"));

        _restoreOutcome = new RestoreService(_paths.DataDirectory).ApplyPending();
        _store = new JsonStore(_paths);
        _dataMigrationService = new DataMigrationService(_paths);
        _downloadService = new LevelDownloadService(_paths, _store);
        _previewPolicy = new SMMDownloader.Avalonia.Services.Thumbnails.PreviewPolicy(statePath: Path.Combine(_paths.DataDirectory, "wayback-limits.json"));
        _downloadService.ArchivePolicy = _previewPolicy;
        _cemuSaveService = new CemuSaveService(_paths, _courseParser);
        _standardSoundService = new StandardSoundService(_paths, _cemuSaveService);
        InitializeThumbnailPreview();
        SearchResultsListBox.ItemsSource = _searchResults;
        ProfileLevelsListBox.ItemsSource = _profileLevels;
        SavedLevelsTreeView.ItemsSource = _savedNodes;
        SavedStyleFilterBar.FilterChanged += (_, _) => ApplySavedFilter();
        _themeService.Register(RootThemeScope);
        _themeService.Register(SavedThemeScope);
        _themeService.Register(OverlayThemeScope);

        CemuReplaceResultsListBox.ItemsSource = _cemuReplaceResults;
        InitializeFeedOverlays();
        ChangeNotesItemsControl.ItemsSource = _changeNotes;
        CourseViewerOverlay.DebugOptionsChanged += (tiles, regions, grid) =>
        {
            _settings.Debug.LevelViewer = tiles;
            _settings.Debug.TileRegions = regions;
            _settings.Debug.ShowGrid = grid;
            _isLoadingSettings = true;
            try
            {
                DebugLevelViewerCheckBox.IsChecked = tiles;
                DebugTileRegionsCheckBox.IsChecked = regions;
                ShowGridCheckBox.IsChecked = grid;
            }
            finally
            {
                _isLoadingSettings = false;
            }

            ApplyDebugSettings();
            _store.SaveSettings(_settings);
        };
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (_startupInitialized)
        {
            return;
        }

        _startupInitialized = true;
        await RunStartupMigrationAsync();
        _store.EnsureInitialized();
        _settings = _store.LoadSettings();
        EnsureStartupCourseSounds();
        InitializeDataBackedUi();
        InitializeSettingsCategories();
        InitializeContribution();
        InitializeDonateContributeSwitch();
        Dispatcher.UIThread.Post(PrewarmTabs, DispatcherPriority.Background);
        ResetPrereleaseWarningOptOutIfStableRelease();
        await ShowPrereleaseWarningIfNeededAsync();
        await AskForContributionIfNeededAsync();
        ReportRestoreOutcome();
        await RunStartupBackupCheckAsync();
    }

    /// <summary>
    /// Builds every tab (and its dropdown lists) once in the background right after startup, so the
    /// first visit doesn't stall. All of it runs inside one dispatcher job, so no frame is drawn in
    /// between and the user never sees the tabs switch.
    /// </summary>
    private void PrewarmTabs()
    {
        if (!MainTabs.IsVisible)
        {
            return;
        }

        var original = MainTabs.SelectedItem;
        try
        {
            foreach (var tab in MainTabs.Items.OfType<TabItem>())
            {
                if (ReferenceEquals(tab, original))
                {
                    continue;
                }

                MainTabs.SelectedItem = tab;
                UpdateLayout();
                PrewarmDropDowns(tab);
            }
        }
        finally
        {
            MainTabs.SelectedItem = original;
            UpdateLayout();
        }
    }

    /// <summary>Opens and closes every dropdown of a tab once, so its item list is built ahead of time.</summary>
    private void PrewarmDropDowns(Control root)
    {
        foreach (var comboBox in root.GetVisualDescendants().OfType<ComboBox>().Where(box => box.IsEffectivelyVisible && box.ItemCount > 0).ToList())
        {
            comboBox.IsDropDownOpen = true;
            UpdateLayout();
            comboBox.IsDropDownOpen = false;
        }
    }
    private void EnsureStartupCourseSounds()
    {
        try
        {
            var updated = _standardSoundService.EnsureExistingCourseSounds(_cemuSaveService.ResolveCemuDirectory());
            if (updated > 0)
            {
                SetStatus($"Added missing sound.bwv to {updated} course folder(s).");
            }
        }
        catch (Exception ex)
        {
            ReportError($"Could not prepare standard sound file: {ex.Message}", ex);
        }
    }

    private void InitializeDataBackedUi()
    {
        LoadSettingsIntoUi();
        ApplyLanguage();
        RefreshPackNameSuggestions();
        ResetSearchSelectedLevelDetails();
        ResetProfileSelectedLevelDetails();
        LoadSavedLevels();
        RefreshCemuLevels();
        _ = LoadCreditImagesAsync(_lifetimeCts.Token);
        _ = LoadChangeNotesAsync(_lifetimeCts.Token);
        _ = RunApiStatusLoopAsync(_lifetimeCts.Token);
        _ = CheckForUpdatesAsync(_lifetimeCts.Token);
        _ = RegisterFirstStartIfNeededAsync(_lifetimeCts.Token);
        _ = RunStartupCourseTasksAsync(_lifetimeCts.Token);
    }

    private async Task RegisterFirstStartIfNeededAsync(CancellationToken cancellationToken)
    {
        if (_settings.FirstStartRegistered)
        {
            return;
        }

        try
        {
            await _apiClient.RegisterFirstStartAsync(_settings, cancellationToken);
            _settings.FirstStartRegistered = true;
            _store.SaveSettings(_settings);
        }
        catch
        {
            // Analytics must not block startup. A failed registration is retried on the next start.
        }
    }

    private async Task QueueStartupDownloadedDataRefreshAsync(CancellationToken cancellationToken)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (string.Equals(_settings.LastFullRefresh, today, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            await RefreshAllDownloadedDataAsync(cancellationToken, isStartupRefresh: true);
            _settings.LastFullRefresh = today;
            _store.SaveSettings(_settings);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportError($"Startup metadata refresh failed: {ex.Message}", ex);
        }
    }

    private async Task RunStartupMigrationAsync()
    {
        if (!_dataMigrationService.NeedsLegacyDataMigration())
        {
            return;
        }

        await ShowLegacyDataMigrationPromptAsync();

        try
        {
            SetBusy("Moving legacy data...");
            await _dataMigrationService.MigrateLegacyDataAsync(_lifetimeCts.Token);
            SetStatus($"Data moved to {_paths.DataDirectory}.");
        }
        catch (Exception ex)
        {
            ReportError($"Legacy data migration failed: {ex.Message}", ex);
        }
    }

    private Task ShowLegacyDataMigrationPromptAsync()
    {
        var okButton = new Button { Content = "OK" };
        var dialog = DsDialog.Create(
            "Data Migration",
            460,
            [DsDialog.Text("Old Data Path Detected! Migrating the Data now!")],
            okButton);
        okButton.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog(this);
    }
    private async Task ShowPrereleaseWarningIfNeededAsync()
    {
        var warningTextKeys = GetReleaseWarningTextKeys();
        if (warningTextKeys == null || _settings.HidePrereleaseWarning)
        {
            return;
        }

        var dontShowAgainCheckBox = new CheckBox { Content = T("DontShowAgain") };
        var okButton = new Button { Content = T("Ok") };
        var dialog = DsDialog.Create(
            T(warningTextKeys.Value.TitleKey),
            520,
            [DsDialog.Text(T(warningTextKeys.Value.MessageKey)), dontShowAgainCheckBox],
            okButton);
        okButton.Click += (_, _) => dialog.Close(dontShowAgainCheckBox.IsChecked == true);
        var hideWarning = await dialog.ShowDialog<bool>(this);
        if (hideWarning)
        {
            _settings.HidePrereleaseWarning = true;
            _store.SaveSettings(_settings);
        }
    }

    private void ResetPrereleaseWarningOptOutIfStableRelease()
    {
        if (GetReleaseWarningTextKeys() != null || !_settings.HidePrereleaseWarning)
        {
            return;
        }

        _settings.HidePrereleaseWarning = false;
        _store.SaveSettings(_settings);
    }

    private static (string TitleKey, string MessageKey)? GetReleaseWarningTextKeys()
    {
        if (CurrentReleaseTag.Contains("Pre", StringComparison.OrdinalIgnoreCase))
        {
            return ("PrereleaseWarningTitle", "PrereleaseWarningMessage");
        }

        if (CurrentReleaseTag.Contains("RC", StringComparison.OrdinalIgnoreCase))
        {
            return ("ReleaseCandidateWarningTitle", "ReleaseCandidateWarningMessage");
        }

        return null;
    }

    private async Task<bool> ShowConfirmDialogAsync(string title, string message, string confirmText, string cancelText)
    {
        var cancelButton = new Button { Content = cancelText };
        var confirmButton = new Button { Content = confirmText };
        var dialog = DsDialog.Create(title, 500, [DsDialog.Text(message)], cancelButton, confirmButton);
        cancelButton.Click += (_, _) => dialog.Close(false);
        confirmButton.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
        StopLocalServer();
        DisposeContribution();
        DisposeThumbnailPreview();
        _drive?.Dispose();
        _statusHttpClient.Dispose();
        base.OnClosed(e);
    }

    private void SearchTextBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return) || !SearchButton.IsEnabled) return;
        e.Handled = true;
        SearchButton_OnClick(SearchButton, new RoutedEventArgs(Button.ClickEvent));
    }

    private async void SearchButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SetSearchRunning(true);
        try
        {
            await SearchAsync();
        }
        finally
        {
            SetSearchRunning(false);
        }
    }

    private void SetSearchRunning(bool running)
    {
        SearchSpinner.IsVisible = running;
        SearchButton.IsEnabled = !running;
    }

    private async Task SearchAsync()
    {
        await RunSafeAsync(async token =>
        {
            SaveSettingsFromUi();
            var phrase = SearchTextBox.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(phrase))
            {
                SetStatus("Enter a search phrase.");
                return;
            }

            SetBusy("Searching courses...");
            var filters = _settings.SearchParams.Filters.Clone();
            var results = await _apiClient.SearchAsync(_settings, phrase, 1, token, filters);
            _isDownloadMultiSelectMode = false;
            _lastMultiSelectedSearchResult = null;
            SelectAllDownloadButton.IsVisible = false;
            BeginNewSearchGeneration();
            _searchResults.Clear();
            foreach (var level in results)
            {
                AddSearchResult(level);
            }

            _currentSearchPhrase = phrase;
            _currentSearchFilters = filters;
            _currentSearchPage = 1;
            _hasMoreSearchPages = results.Count > 0;
            UpdateLoadMoreSearchResultsButton();
            UpdateDownloadMultiSelectUi();
            _settings.LastSearchPhrase = phrase;
            _settings.RecentFoundLevels = results.ToDictionary(level => level.LevelId.ToString());
            _store.SaveSettings(_settings);
            SetStatus($"Found {SearchResultCount} courses.");
        });
    }

    private async void RandomButton_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunSafeAsync(async token =>
        {
            SaveSettingsFromUi();
            SetBusy("Loading random course...");
            var results = await _apiClient.RandomAsync(_settings, token, _settings.SearchParams.Filters);
            _isDownloadMultiSelectMode = false;
            _lastMultiSelectedSearchResult = null;
            SelectAllDownloadButton.IsVisible = false;
            BeginNewSearchGeneration();
            _searchResults.Clear();
            foreach (var level in results)
            {
                AddSearchResult(level);
            }

            _currentSearchPhrase = "";
            _currentSearchPage = 1;
            _hasMoreSearchPages = false;
            UpdateLoadMoreSearchResultsButton();
            UpdateDownloadMultiSelectUi();
            SetStatus($"Loaded {SearchResultCount} random result(s).");
        });
    }

    private async void SearchResultsListBox_OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (!_hasMoreSearchPages || _isLoadingSearchPage || string.IsNullOrWhiteSpace(_currentSearchPhrase))
        {
            return;
        }

        if (e.ExtentDelta.Y == 0 && e.OffsetDelta.Y <= 0)
        {
            return;
        }

        var scrollViewer = (e.Source as ScrollViewer) ??
                           SearchResultsListBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (scrollViewer == null)
        {
            return;
        }

        if (scrollViewer.Offset.Y + scrollViewer.Viewport.Height < scrollViewer.Extent.Height - 180)
        {
            return;
        }

        await LoadNextSearchPageAsync();
    }

    private async void LoadMoreSearchResultsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await LoadNextSearchPageAsync();
    }

    private async Task LoadNextSearchPageAsync()
    {
        if (!_hasMoreSearchPages || _isLoadingSearchPage || string.IsNullOrWhiteSpace(_currentSearchPhrase))
        {
            UpdateLoadMoreSearchResultsButton();
            return;
        }

        try
        {
            _isLoadingSearchPage = true;
            UpdateLoadMoreSearchResultsButton();
            SaveSettingsFromUi();
            var nextPage = _currentSearchPage + 1;
            SetStatus($"Loading search page {nextPage}...");
            var results = await _apiClient.SearchAsync(_settings, _currentSearchPhrase, nextPage, CancellationToken.None, _currentSearchFilters);
            if (results.Count == 0)
            {
                _hasMoreSearchPages = false;
                SetStatus($"Loaded all {SearchResultCount} search results.");
                return;
            }

            var existingIds = SearchResultLevels.Select(level => level.LevelId).ToHashSet();
            var added = 0;
            foreach (var level in results.Where(level => existingIds.Add(level.LevelId)))
            {
                AddSearchResult(level);
                added++;
            }

            if (added == 0)
            {
                _hasMoreSearchPages = false;
                SetStatus($"Loaded all {SearchResultCount} search results.");
                return;
            }

            _currentSearchPage = nextPage;
            SetStatus($"Loaded {SearchResultCount} courses.");
        }
        catch (Exception ex)
        {
            _hasMoreSearchPages = false;
            ReportError(ex.Message, ex);
        }
        finally
        {
            _isLoadingSearchPage = false;
            UpdateLoadMoreSearchResultsButton();
        }
    }

    private void UpdateLoadMoreSearchResultsButton()
    {
        var shouldShow = _hasMoreSearchPages && !string.IsNullOrWhiteSpace(_currentSearchPhrase);
        _loadMoreSearchResultsItem.Text = T("LoadMore");
        _loadMoreSearchResultsItem.IsEnabled = shouldShow && !_isLoadingSearchPage;

        if (shouldShow)
        {
            if (!_searchResults.Contains(_loadMoreSearchResultsItem))
            {
                _searchResults.Add(_loadMoreSearchResultsItem);
            }
        }
        else
        {
            _searchResults.Remove(_loadMoreSearchResultsItem);
        }
    }

    private async Task OpenProfileAsync(string? userName, IImage? miiImage, bool returnToCemuLevelPage = false)
    {
        userName = userName?.Trim();
        if (string.IsNullOrWhiteSpace(userName))
        {
            return;
        }

        await RunSafeAsync(async token =>
        {
            SetBusy($"Loading profile for {userName}...");
            _returnToCemuLevelPageFromProfile = returnToCemuLevelPage ||
                                                (_returnToCemuLevelPageFromProfile && ProfilePage.IsVisible);
            MainTabs.IsVisible = false;
            CemuLevelPage.IsVisible = false;
            LevelViewerPage.IsVisible = false;
            ProfilePage.IsVisible = true;
            _currentProfileUserName = userName;
            ProfileUserNameText.Text = userName;
            ProfileHeaderMiiImage.Source = miiImage;
            ProfileSummaryText.Text = $"Loading levels for {userName}...";
            ResetProfileStats();
            _profileLevels.Clear();
            _profileWorldRecordLevels.Clear();
            _profileWorldRecordsLoadedFor = null;
            ShowProfileLevelList(worldRecords: false);

            var existingIds = new HashSet<long>();
            var page = 1;
            while (true)
            {
                SetStatus($"Loading profile page {page} for {userName}...");
                var results = await _apiClient.SearchCreatorAsync(_settings, userName, page, token);
                if (results.Count == 0)
                {
                    break;
                }

                var added = 0;
                foreach (var level in results.Where(level => existingIds.Add(level.LevelId)))
                {
                    AddProfileLevel(level);
                    added++;
                }

                ProfileSummaryText.Text = $"{userName}: {_profileLevels.Count} level(s) loaded.";
                if (added == 0)
                {
                    break;
                }

                page++;
            }

            ProfileSummaryText.Text = _profileLevels.Count == 0
                ? $"No levels found for {userName}."
                : $"{userName}: {_profileLevels.Count} level(s) loaded.";
            UpdateProfileStats();
            SetStatus($"Loaded {_profileLevels.Count} profile level(s).");
        });
    }

    private void ProfileCreatedTabButton_OnClick(object? sender, RoutedEventArgs e) =>
        ShowProfileLevelList(worldRecords: false);

    private async void ProfileWorldRecordsTabButton_OnClick(object? sender, RoutedEventArgs e)
    {
        ShowProfileLevelList(worldRecords: true);
        await LoadProfileWorldRecordsAsync();
    }

    /// <summary>Switches the profile list between "Levels Created" and "World Record at".</summary>
    private void ShowProfileLevelList(bool worldRecords)
    {
        _profileShowingWorldRecords = worldRecords;
        ProfileCreatedTabButton.Classes.Set("dsPrimary", !worldRecords);
        ProfileWorldRecordsTabButton.Classes.Set("dsPrimary", worldRecords);
        ProfileLevelsListBox.SelectedItem = null;
        ProfileLevelsListBox.ItemsSource = worldRecords ? _profileWorldRecordLevels : _profileLevels;
        UpdateProfileSummary();
    }

    private void UpdateProfileSummary(string? overrideText = null)
    {
        if (overrideText != null)
        {
            ProfileSummaryText.Text = overrideText;
            return;
        }

        var userName = _currentProfileUserName;
        ProfileSummaryText.Text = _profileShowingWorldRecords
            ? _profileWorldRecordsLoadedFor == userName
                ? _profileWorldRecordLevels.Count == 0
                    ? $"{userName} holds no world records in the archive."
                    : $"{userName}: world record on {_profileWorldRecordLevels.Count} level(s)."
                : $"Loading world records for {userName}..."
            : _profileLevels.Count == 0
                ? $"No levels found for {userName}."
                : $"{userName}: {_profileLevels.Count} level(s) loaded.";
    }

    /// <summary>Loads the world records of the open profile once, on the first visit of that tab.</summary>
    private async Task LoadProfileWorldRecordsAsync()
    {
        var userName = _currentProfileUserName;
        if (string.IsNullOrWhiteSpace(userName) || _profileWorldRecordsLoadedFor == userName)
        {
            return;
        }

        await RunSafeAsync(async token =>
        {
            SetBusy($"Loading world records for {userName}...");
            _profileWorldRecordLevels.Clear();
            UpdateProfileSummary();
            var existingIds = new HashSet<long>();
            for (var page = 1; page < 500; page++)
            {
                var results = await _apiClient.SearchWorldRecordsAsync(_settings, userName, page, token);
                if (results == null)
                {
                    UpdateProfileSummary("World records need the new /worldRecords endpoint on the API server.");
                    SetStatus("API endpoint /worldRecords is not available yet.");
                    return;
                }

                if (_currentProfileUserName != userName)
                {
                    return;
                }

                var added = 0;
                foreach (var level in results.Where(level => existingIds.Add(level.LevelId)))
                {
                    MarkDownloadState(level);
                    _profileWorldRecordLevels.Add(level);
                    _ = LoadProfileLevelMiiImagesAsync(level);
                    added++;
                }

                if (results.Count < 20 || added == 0)
                {
                    break;
                }
            }

            _profileWorldRecordsLoadedFor = userName;
            if (_profileShowingWorldRecords)
            {
                UpdateProfileSummary();
            }

            SetStatus($"Loaded {_profileWorldRecordLevels.Count} world record level(s).");
        });
    }
    private async void CreatorMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is LevelInfo level)
        {
            await OpenProfileAsync(level.Creator, level.CreatorMiiImage);
            e.Handled = true;
        }
    }

    private async void WorldRecordMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is LevelInfo level)
        {
            await OpenProfileAsync(level.WorldRecordHolderNnid, level.WorldRecordMiiImage);
            e.Handled = true;
        }
    }

    private async void SelectedCreatorMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (SearchResultsListBox.SelectedItem is LevelInfo level)
        {
            await OpenProfileAsync(level.Creator, level.CreatorMiiImage);
            e.Handled = true;
        }
    }

    private async void SelectedWorldRecordMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (SearchResultsListBox.SelectedItem is LevelInfo level)
        {
            await OpenProfileAsync(level.WorldRecordHolderNnid, level.WorldRecordMiiImage);
            e.Handled = true;
        }
    }

    private async void SavedCreatorMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selectedPreviewLevel is { } level)
        {
            await OpenProfileAsync(level.Creator, level.CreatorMiiImage);
            e.Handled = true;
        }
    }

    private async void SavedWorldRecordMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selectedPreviewLevel is { } level)
        {
            await OpenProfileAsync(level.WorldRecordHolderNnid, level.WorldRecordMiiImage);
            e.Handled = true;
        }
    }

    private async void ProfileSelectedCreatorMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ProfileLevelsListBox.SelectedItem is LevelInfo level)
        {
            await OpenProfileAsync(level.Creator, level.CreatorMiiImage);
            e.Handled = true;
        }
    }

    private async void ProfileSelectedWorldRecordMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ProfileLevelsListBox.SelectedItem is LevelInfo level)
        {
            await OpenProfileAsync(level.WorldRecordHolderNnid, level.WorldRecordMiiImage);
            e.Handled = true;
        }
    }

    private async void CemuCreatorMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selectedCemuNode?.Level is { } level)
        {
            await OpenProfileAsync(level.Creator, level.CreatorMiiImage, returnToCemuLevelPage: true);
            e.Handled = true;
        }
    }

    private async void CemuWorldRecordMii_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selectedCemuNode?.Level is { } level)
        {
            await OpenProfileAsync(level.WorldRecordHolderNnid, level.WorldRecordMiiImage, returnToCemuLevelPage: true);
            e.Handled = true;
        }
    }

    private void SearchThumbnail_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is LevelInfo level)
        {
            SearchResultsListBox.SelectedItem = level;
            OpenLargeLevelViewer(level, false);
            e.Handled = true;
        }
    }

    private void ProfileThumbnail_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is LevelInfo level)
        {
            ProfileLevelsListBox.SelectedItem = level;
            OpenLargeLevelViewer(level, true);
            e.Handled = true;
        }
    }

    private void SearchSelectedPreviewPanel_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (SearchResultsListBox.SelectedItem is LevelInfo level)
        {
            OpenLargeLevelViewer(level, false);
            e.Handled = true;
        }
    }

    private void ProfileSelectedPreviewPanel_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ProfileLevelsListBox.SelectedItem is LevelInfo level)
        {
            OpenLargeLevelViewer(level, true);
            e.Handled = true;
        }
    }

    private void BackFromProfileButton_OnClick(object? sender, RoutedEventArgs e)
    {
        ProfilePage.IsVisible = false;
        if (_returnToCemuLevelPageFromProfile)
        {
            CemuLevelPage.IsVisible = true;
            _returnToCemuLevelPageFromProfile = false;
        }
        else
        {
            MainTabs.IsVisible = true;
        }
    }

    private void BackFromCemuLevelButton_OnClick(object? sender, RoutedEventArgs e)
    {
        CemuLevelPage.IsVisible = false;
        MainTabs.IsVisible = true;
        MainTabs.SelectedItem = CemuTab;
    }

    private void BackFromViewerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        LevelViewerPage.IsVisible = false;
        if (_returnToProfilePageFromViewer)
        {
            ProfilePage.IsVisible = true;
        }
        else
        {
            MainTabs.IsVisible = true;
        }
    }

    private void LevelViewerUnderworldButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_largeViewerLevel == null)
        {
            return;
        }

        if (!HasUnderworld(_largeViewerLevel, ResolveDownloadedCourseFolder))
        {
            LevelViewerUnderworldButton.IsVisible = false;
            _largeViewerFile = "course_data.cdt";
            LoadLargeLevelViewer(_largeViewerLevel, _largeViewerFile);
            return;
        }

        _largeViewerFile = _largeViewerFile == "course_data_sub.cdt"
            ? "course_data.cdt"
            : "course_data_sub.cdt";
        LoadLargeLevelViewer(_largeViewerLevel, _largeViewerFile);
    }

    private void LevelViewerHiddenBlocksButton_OnClick(object? sender, RoutedEventArgs e)
    {
        LevelViewerCanvas.ShowHiddenBlocks = !LevelViewerCanvas.ShowHiddenBlocks;
        LevelViewerHiddenBlocksButton.Content = LevelViewerCanvas.ShowHiddenBlocks
            ? T("HideHiddenBlocks")
            : T("RevealHiddenBlocks");
    }

    private void CemuPageUnderworldButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedCemuNode?.Level == null)
        {
            return;
        }

        if (!HasUnderworld(_selectedCemuNode.Level, selected => selected.Folder))
        {
            CemuPageUnderworldButton.IsVisible = false;
            _selectedCemuPreviewFile = "course_data.cdt";
            LoadCemuPagePreview(_selectedCemuNode.Level, _selectedCemuPreviewFile);
            return;
        }

        _selectedCemuPreviewFile = _selectedCemuPreviewFile == "course_data_sub.cdt"
            ? "course_data.cdt"
            : "course_data_sub.cdt";
        LoadCemuPagePreview(_selectedCemuNode.Level, _selectedCemuPreviewFile);
    }

    private void CemuPageHiddenBlocksButton_OnClick(object? sender, RoutedEventArgs e)
    {
        CemuPagePreviewCanvas.ShowHiddenBlocks = !CemuPagePreviewCanvas.ShowHiddenBlocks;
        CemuPageHiddenBlocksButton.Content = CemuPagePreviewCanvas.ShowHiddenBlocks
            ? T("HideHiddenBlocks")
            : T("RevealHiddenBlocks");
    }

    private void ProfileLevelsListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ProfileLevelsListBox.SelectedItem is not LevelInfo level)
        {
            ResetProfileSelectedLevelDetails();
            return;
        }

        ShowProfileSelectedLevelContainer();
        ProfileSelectedDetailsPanel.IsVisible = true;
        ProfileSelectedLevelTitle.Text = $"{level.Name} | {level.DisplayCode}";
        ProfileSelectedCreatorNameText.Text = FormatName(level.Creator);
        ProfileSelectedWorldRecordText.Text = level.WorldRecordMs > 0
            ? $"{FormatTime(level.WorldRecordMs)} by {FormatName(level.WorldRecordHolderNnid)}"
            : "n/a";
        ProfileSelectedLevelDetails.Text =
            $"Upload: {FormatUploadTime(level.UploadTime)}";
        SetProfileSelectedStats(level);
        ShowInlineCoursePreview(level, ProfileSelectedPreviewCanvas, ProfileSelectedPreviewPanel);
        ShowSelectedProfileMiiImages(level);
        _ = LoadProfileLevelMiiImagesAsync(level);
    }

    private void ResetProfileStats()
    {
        ProfileTotalLevelsText.Text = "Levels: 0";
        ProfileTotalStarsText.Text = "Stars: 0";
        ProfileTotalDownloadsText.Text = "Downloads: 0";
        ProfileTotalAttemptsText.Text = "Attempts: 0";
        ProfileTotalClearsText.Text = "Clears: 0";
        ProfileAverageClearRateText.Text = "Clear Rate: n/a";
        ProfileSelectedLevelTitle.Text = T("NoLevelSelected");
        ResetProfileSelectedLevelDetails();
    }

    private void ResetProfileSelectedLevelDetails()
    {
        CollapseProfileSelectedLevelContainer();
        ProfileSelectedLevelContainer.IsVisible = false;
        ProfileSelectedLevelTitle.Text = T("NoLevelSelected");
        ProfileSelectedDetailsPanel.IsVisible = false;
        ProfileSelectedLevelDetails.Text = "";
        ProfileSelectedCreatorRow.IsVisible = false;
        ProfileSelectedWorldRecordRow.IsVisible = false;
        ProfileSelectedPreviewPanel.IsVisible = false;
    }

    private void ResetSearchSelectedLevelDetails()
    {
        CollapseSearchSelectedLevelContainer();
        SearchSelectedLevelContainer.IsVisible = false;
        SelectedCourseTitle.IsVisible = false;
        SelectedCourseDetailsPanel.IsVisible = false;
        SelectedDownloadStatusPanel.IsVisible = false;
        SelectedLevelTitle.Text = T("NoCourseSelected");
        SelectedCreatorRow.IsVisible = false;
        SelectedWorldRecordRow.IsVisible = false;
        SearchSelectedPreviewPanel.IsVisible = false;
        RetireSearchThumbnails();
    }

    private void ResetSavedSelectedLevelDetails()
    {
        _selectedPreviewLevel = null;
        SetSelectedSavedNode(null);
        SetSavedStatsHidden(false);
        CollapseSavedSelectedLevelContainer();
        SavedSelectedLevelContainer.IsVisible = false;
        RefreshSavedMetadataButton.IsVisible = false;
        OpenSelectedLevelFolderButton.IsVisible = false;
        RemoveSelectedPackButton.IsVisible = false;
        UpdateSavedMovePackUi();
        SavedLevelTitle.Text = T("SelectSavedCourse");
        SavedLevelStyleRow.IsVisible = false;
        SavedLevelDetailsPanel.IsVisible = false;
        SavedLongThumbnail.Source = null;
        if (!_isSavedMultiSelectMode)
        {
            ClearSavedMultiSelection();
        }
    }

    private void SetSelectedSavedNode(SavedLevelNode? node)
    {
        if (_selectedSavedNode == node)
        {
            return;
        }

        if (_selectedSavedNode != null)
        {
            _selectedSavedNode.IsSelected = false;
        }

        _selectedSavedNode = node;
        if (_selectedSavedNode != null)
        {
            _selectedSavedNode.IsSelected = true;
        }
    }

    private void SetSavedStatsHidden(bool hidden)
    {
        foreach (var node in EnumerateSavedNodes(_savedNodes))
        {
            node.StatsHidden = hidden;
        }
    }

    private static IEnumerable<SavedLevelNode> EnumerateSavedNodes(IEnumerable<SavedLevelNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in EnumerateSavedNodes(node.Children))
            {
                yield return child;
            }
        }
    }

    private static IEnumerable<SavedLevelNode> EnumerateSelectableSavedNodes(IEnumerable<SavedLevelNode> nodes)
    {
        return EnumerateSavedNodes(nodes).Where(node => node.CanMultiSelect);
    }

    private List<SavedLevelNode> GetVisibleSelectableSavedNodes()
    {
        return EnumerateSelectableSavedNodes(_savedNodes).ToList();
    }

    private IReadOnlyList<SavedLevelNode> GetMultiSelectedSavedNodes()
    {
        return EnumerateSelectableSavedNodes(_savedNodes)
            .Where(node => node.IsMultiSelected)
            .ToList();
    }

    private void SetSavedMultiSelectMode(bool enabled)
    {
        _isSavedMultiSelectMode = enabled;
        SelectAllSavedButton.IsVisible = enabled;
        SavedLevelsTreeView.SelectedItem = null;
        ResetSavedSelectedLevelDetails();
        ClearSavedMultiSelection();
        foreach (var node in EnumerateSavedNodes(_savedNodes))
        {
            node.IsMultiSelectMode = enabled;
        }

        UpdateSavedMultiSelectUi();
    }

    private void ClearSavedMultiSelection()
    {
        foreach (var node in EnumerateSelectableSavedNodes(_savedNodes))
        {
            node.IsMultiSelected = false;
        }

        _lastMultiSelectedSavedNode = null;
        UpdateSavedMultiSelectUi();
    }

    private void UpdateSavedMultiSelectUi()
    {
        if (!_isSavedMultiSelectMode)
        {
            MultiSelectSavedButton.Content = T("MultiSelect");
            DeleteSavedButton.Content = T("DeleteSelected");
            UpdateSavedMovePackUi();
            return;
        }

        var selectedCount = GetMultiSelectedSavedNodes().Count;
        MultiSelectSavedButton.Content = T("ExitMultiSelect");
        DeleteSavedButton.Content = selectedCount > 0
            ? string.Format(CultureInfo.InvariantCulture, T("DeleteSelectedCount"), selectedCount)
            : T("DeleteSelected");
        UpdateSavedMovePackUi();
    }

    private void UpdateSavedMovePackUi()
    {
        var isDownloadedSource = GetSavedSource() == "downloaded";
        var selectedCount = _isSavedMultiSelectMode
            ? GetMultiSelectedSavedNodes().Count
            : _selectedPreviewLevel == null ? 0 : 1;
        SavedMovePackComboBox.IsVisible = isDownloadedSource && (_isSavedMultiSelectMode || _selectedPreviewLevel != null);
        SavedMovePackComboBox.IsEnabled = isDownloadedSource && selectedCount > 0;
    }

    private void ToggleSavedNodeMultiSelection(SavedLevelNode node, bool selected, bool selectRange)
    {
        if (!node.CanMultiSelect)
        {
            return;
        }

        var visibleNodes = GetVisibleSelectableSavedNodes();
        if (selectRange && _lastMultiSelectedSavedNode != null)
        {
            var start = visibleNodes.IndexOf(_lastMultiSelectedSavedNode);
            var end = visibleNodes.IndexOf(node);
            if (start >= 0 && end >= 0)
            {
                if (start > end)
                {
                    (start, end) = (end, start);
                }

                for (var i = start; i <= end; i++)
                {
                    visibleNodes[i].IsMultiSelected = selected;
                }
            }
            else
            {
                node.IsMultiSelected = selected;
            }
        }
        else
        {
            node.IsMultiSelected = selected;
        }

        _lastMultiSelectedSavedNode = node;
        UpdateSavedMultiSelectUi();
    }

    private void ShowSearchSelectedLevelContainer()
    {
        SearchResultsLayout.ColumnDefinitions = new ColumnDefinitions("2*,*");
        SearchResultsLayout.ColumnSpacing = 12;
        SearchSelectedLevelContainer.IsVisible = true;
    }

    private void CollapseSearchSelectedLevelContainer()
    {
        SearchResultsLayout.ColumnDefinitions = new ColumnDefinitions("*,0");
        SearchResultsLayout.ColumnSpacing = 0;
    }

    private List<LevelInfo> GetVisibleDownloadSelectableLevels()
    {
        return SearchResultLevels.ToList();
    }

    private IReadOnlyList<LevelInfo> GetMultiSelectedDownloadLevels()
    {
        return SearchResultLevels.Where(level => level.IsMultiSelected).ToList();
    }

    private void SetDownloadMultiSelectMode(bool enabled)
    {
        _isDownloadMultiSelectMode = enabled;
        SelectAllDownloadButton.IsVisible = enabled;
        SearchResultsListBox.SelectedItem = null;
        ResetSearchSelectedLevelDetails();
        ClearDownloadMultiSelection();
        foreach (var level in SearchResultLevels)
        {
            level.IsMultiSelectMode = enabled;
        }

        UpdateDownloadMultiSelectUi();
    }

    private void ClearDownloadMultiSelection()
    {
        foreach (var level in SearchResultLevels)
        {
            level.IsMultiSelected = false;
        }

        _lastMultiSelectedSearchResult = null;
        UpdateDownloadMultiSelectUi();
    }

    private void UpdateDownloadMultiSelectUi()
    {
        if (!_isDownloadMultiSelectMode)
        {
            MultiSelectDownloadButton.Content = T("MultiSelect");
            DownloadAllButton.Content = T("DownloadAllResults");
            return;
        }

        var selectedCount = GetMultiSelectedDownloadLevels().Count;
        MultiSelectDownloadButton.Content = T("ExitMultiSelect");
        DownloadAllButton.Content = selectedCount > 0
            ? string.Format(CultureInfo.InvariantCulture, T("DownloadSelectedCount"), selectedCount)
            : T("DownloadSelected");
    }

    private void ToggleDownloadLevelMultiSelection(LevelInfo level, bool selected, bool selectRange)
    {
        var visibleLevels = GetVisibleDownloadSelectableLevels();
        if (selectRange && _lastMultiSelectedSearchResult != null)
        {
            var start = visibleLevels.IndexOf(_lastMultiSelectedSearchResult);
            var end = visibleLevels.IndexOf(level);
            if (start >= 0 && end >= 0)
            {
                if (start > end)
                {
                    (start, end) = (end, start);
                }

                for (var i = start; i <= end; i++)
                {
                    visibleLevels[i].IsMultiSelected = selected;
                }
            }
            else
            {
                level.IsMultiSelected = selected;
            }
        }
        else
        {
            level.IsMultiSelected = selected;
        }

        _lastMultiSelectedSearchResult = level;
        UpdateDownloadMultiSelectUi();
    }

    private void ShowSavedSelectedLevelContainer()
    {
        SavedLevelsLayout.ColumnDefinitions = new ColumnDefinitions("420,*");
        SavedLevelsLayout.ColumnSpacing = 12;
        SavedSelectedLevelContainer.IsVisible = true;
    }

    private void CollapseSavedSelectedLevelContainer()
    {
        SavedLevelsLayout.ColumnDefinitions = new ColumnDefinitions("*,0");
        SavedLevelsLayout.ColumnSpacing = 0;
    }

    private void ShowProfileSelectedLevelContainer()
    {
        ProfileLevelsLayout.ColumnDefinitions = new ColumnDefinitions("2*,*");
        ProfileLevelsLayout.ColumnSpacing = 12;
        ProfileSelectedLevelContainer.IsVisible = true;
    }

    private void CollapseProfileSelectedLevelContainer()
    {
        ProfileLevelsLayout.ColumnDefinitions = new ColumnDefinitions("*,0");
        ProfileLevelsLayout.ColumnSpacing = 0;
    }

    private void UpdateProfileStats()
    {
        var levels = _profileLevels.ToList();
        var totalAttempts = levels.Sum(level => level.TotalAttempts);
        var totalClears = levels.Sum(level => level.Clears);
        var clearRate = totalAttempts > 0
            ? $"{(double)totalClears / totalAttempts * 100:0.##}%"
            : "n/a";

        ProfileTotalLevelsText.Text = $"Levels: {levels.Count}";
        ProfileTotalStarsText.Text = $"Stars: {levels.Sum(level => level.Stars)}";
        ProfileTotalDownloadsText.Text = $"Downloads: {levels.Sum(level => level.Downloads)}";
        ProfileTotalAttemptsText.Text = $"Attempts: {totalAttempts}";
        ProfileTotalClearsText.Text = $"Clears: {totalClears}";
        ProfileAverageClearRateText.Text = $"Clear Rate: {clearRate}";
    }

    private void SetSelectedStats(LevelInfo level)
    {
        SelectedDownloadsText.Text = $"DL Downloads: {level.DownloadsText}";
        SelectedStarsText.Text = $"★ Stars: {level.StarsText}";
        SelectedTotalRunsText.Text = $"▶ Total Runs: {level.TotalAttemptsText}";
        SelectedClearsText.Text = $"✓ Clears: {level.ClearsText}";
        SelectedClearRateText.Text = $"% Clear Rate: {level.ClearRateText}";
    }

    private void SetProfileSelectedStats(LevelInfo level)
    {
        ProfileSelectedDownloadsText.Text = $"DL Downloads: {level.DownloadsText}";
        ProfileSelectedStarsText.Text = $"★ Stars: {level.StarsText}";
        ProfileSelectedTotalRunsText.Text = $"▶ Total Runs: {level.TotalAttemptsText}";
        ProfileSelectedClearsText.Text = $"✓ Clears: {level.ClearsText}";
        ProfileSelectedClearRateText.Text = $"% Clear Rate: {level.ClearRateText}";
    }

    private void SetSavedStats(LevelInfo level)
    {
        // Labels live in the stat tiles (see ApplyLanguage); these hold only the values.
        SavedDownloadsText.Text = level.DownloadsText;
        SavedStarsText.Text = level.StarsText;
        SavedTotalRunsText.Text = level.TotalAttemptsText;
        SavedClearsText.Text = level.Clears.ToString("N0", CultureInfo.InvariantCulture);
    }

    private void UpdateSavedPreviewAreaButtons(LevelInfo level)
    {
        if (!HasUnderworld(level, ResolveCourseFolder) && _selectedPreviewFile == "course_data_sub.cdt")
        {
            _selectedPreviewFile = "course_data.cdt";
        }
    }

    private void UpdateLargeViewerAreaButtons(LevelInfo level)
    {
        var hasUnderworld = HasUnderworld(level, ResolveDownloadedCourseFolder);
        LevelViewerUnderworldButton.IsVisible = hasUnderworld;
        if (!hasUnderworld && _largeViewerFile == "course_data_sub.cdt")
        {
            _largeViewerFile = "course_data.cdt";
        }

        LevelViewerUnderworldButton.Content = GetAreaSwitchText(_largeViewerFile);
    }

    private void UpdateCemuPageAreaButtons(LevelInfo level)
    {
        var hasUnderworld = HasUnderworld(level, selected => selected.Folder);
        CemuPageUnderworldButton.IsVisible = hasUnderworld;
        if (!hasUnderworld && _selectedCemuPreviewFile == "course_data_sub.cdt")
        {
            _selectedCemuPreviewFile = "course_data.cdt";
        }

        CemuPageUnderworldButton.Content = GetAreaSwitchText(_selectedCemuPreviewFile);
    }

    private string GetAreaSwitchText(string currentCourseFileName)
    {
        return currentCourseFileName == "course_data_sub.cdt" ? T("Overworld") : T("Underworld");
    }

    private async void DownloadLevelButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is LevelInfo level)
        {
            await DownloadLevelAsync(level);
        }
    }

    private async void DownloadAllButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var levels = _isDownloadMultiSelectMode
            ? GetMultiSelectedDownloadLevels().ToList()
            : SearchResultLevels.ToList();

        // one popup is enough if many downloads fail in a row (no connection)
        var showErrorPopup = true;
        foreach (var level in levels)
        {
            if (CanStartDownload(level) && !await DownloadLevelAsync(level, showErrorPopup))
            {
                showErrorPopup = false;
            }
        }
    }

    private void SearchResultsListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isDownloadMultiSelectMode)
        {
            SearchResultsListBox.SelectedItem = null;
            return;
        }

        if (SearchResultsListBox.SelectedItem is LoadMoreSearchResultsItem)
        {
            SearchResultsListBox.SelectedItem = _selectedSearchResult;
            return;
        }

        if (SearchResultsListBox.SelectedItem is not LevelInfo level)
        {
            _selectedSearchResult = null;
            ResetSearchSelectedLevelDetails();
            return;
        }

        _selectedSearchResult = level;
        ShowSearchSelectedLevelContainer();
        SelectedCourseTitle.IsVisible = true;
        SelectedCourseDetailsPanel.IsVisible = true;
        SelectedDownloadStatusPanel.IsVisible = true;
        SelectedLevelTitle.Text = $"{level.Name} | {level.DisplayCode}";
        SelectedCreatorNameText.Text = string.IsNullOrWhiteSpace(level.Creator) ? "n/a" : level.Creator;
        SelectedWorldRecordText.Text = level.WorldRecordMs > 0
            ? $"{FormatTime(level.WorldRecordMs)} by {FormatName(level.WorldRecordHolderNnid)}"
            : "n/a";
        SelectedUploadText.Text = $"Upload: {FormatUploadTime(level.UploadTime)}";
        SetSelectedStats(level);
        ShowInlineCoursePreview(level, SearchSelectedPreviewCanvas, SearchSelectedPreviewPanel);
        ShowSearchThumbnails(level);
        ShowSelectedSearchMiiImages(level);
        _ = LoadSearchResultMiiImagesAsync(level);
    }

    private void SearchResultLevel_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<Button>() != null ||
            (e.Source as Control)?.FindAncestorOfType<CheckBox>() != null)
        {
            return;
        }

        if (!_isDownloadMultiSelectMode ||
            (sender as Control)?.DataContext is not LevelInfo level)
        {
            return;
        }

        ToggleDownloadLevelMultiSelection(level, !level.IsMultiSelected, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        SearchResultsListBox.SelectedItem = null;
        e.Handled = true;
    }

    private void SearchResultMultiSelectCheckBox_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not LevelInfo level)
        {
            return;
        }

        ToggleDownloadLevelMultiSelection(level, level.IsMultiSelected, false);
        e.Handled = true;
    }

    private void MultiSelectDownloadButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SetDownloadMultiSelectMode(!_isDownloadMultiSelectMode);
    }

    private void SelectAllDownloadButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var visibleLevels = GetVisibleDownloadSelectableLevels();
        if (visibleLevels.Count == 0)
        {
            return;
        }

        var selectAll = visibleLevels.Any(level => !level.IsMultiSelected);
        foreach (var level in visibleLevels)
        {
            level.IsMultiSelected = selectAll;
        }

        _lastMultiSelectedSearchResult = selectAll ? visibleLevels.LastOrDefault() : null;
        UpdateDownloadMultiSelectUi();
    }

    private void SavedLevelsTreeView_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSavedMultiSelectMode)
        {
            SavedLevelsTreeView.SelectedItem = null;
            return;
        }

        if (SavedLevelsTreeView.SelectedItem is SavedLevelNode { Level: { } level } node)
        {
            SetSavedStatsHidden(true);
            SetSelectedSavedNode(node);
            _selectedPackNode = null;
            _selectedPreviewLevel = level;
            _selectedPreviewFile = "course_data.cdt";
            UpdateSavedPreviewAreaButtons(level);
            SetStatus($"{level.Name} selected.");
            RefreshSavedMetadataButton.IsVisible = CanRefreshSavedMetadata();
            OpenSelectedLevelFolderButton.IsVisible = true;
            RemoveSelectedPackButton.IsVisible = false;
            UpdateSavedMovePackUi();
            ShowSavedSelectedLevelContainer();
            SavedLevelDetailsPanel.IsVisible = true;
            ShowSavedLevelDetails(level);
            _ = LoadSavedLevelMiiImagesAsync(level);
            LoadCoursePreview(level, _selectedPreviewFile);
            return;
        }

        ResetSavedSelectedLevelDetails();
    }

    private void SavedLevelNode_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<Button>() != null ||
            (e.Source as Control)?.FindAncestorOfType<CheckBox>() != null)
        {
            return;
        }

        if ((sender as Control)?.DataContext is not SavedLevelNode node)
        {
            return;
        }

        if (_isSavedMultiSelectMode)
        {
            if (node.CanMultiSelect)
            {
                var modifiers = e.KeyModifiers;
                ToggleSavedNodeMultiSelection(node, !node.IsMultiSelected, modifiers.HasFlag(KeyModifiers.Shift));
            }

            SavedLevelsTreeView.SelectedItem = null;
            e.Handled = true;
            return;
        }

        if (node.Level != null && IsSameSavedLevel(node.Level, _selectedPreviewLevel))
        {
            SavedLevelsTreeView.SelectedItem = null;
            ResetSavedSelectedLevelDetails();
            e.Handled = true;
        }
    }

    private void SavedLevelNode_OnTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<Button>() != null ||
            (e.Source as Control)?.FindAncestorOfType<CheckBox>() != null)
        {
            return;
        }

        if ((sender as Control)?.DataContext is not SavedLevelNode { IsFolder: true } node)
        {
            return;
        }

        SavedLevelsTreeView.SelectedItem = null;
        ResetSavedSelectedLevelDetails();
        _selectedPackNode = node;
        RemoveSelectedPackButton.IsVisible = false;

        var treeViewItem = (sender as Control)?.FindAncestorOfType<TreeViewItem>();
        if (treeViewItem != null)
        {
            treeViewItem.IsExpanded = !treeViewItem.IsExpanded;
        }

        e.Handled = true;
    }

    private void SavedNodeMultiSelectCheckBox_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not SavedLevelNode node)
        {
            return;
        }

        ToggleSavedNodeMultiSelection(node, node.IsMultiSelected, false);
        e.Handled = true;
    }

    private void MultiSelectSavedButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SetSavedMultiSelectMode(!_isSavedMultiSelectMode);
    }

    private void SelectAllSavedButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var visibleNodes = GetVisibleSelectableSavedNodes();
        if (visibleNodes.Count == 0)
        {
            return;
        }

        var selectAll = visibleNodes.Any(node => !node.IsMultiSelected);
        foreach (var node in visibleNodes)
        {
            node.IsMultiSelected = selectAll;
        }

        _lastMultiSelectedSavedNode = selectAll ? visibleNodes.LastOrDefault() : null;
        UpdateSavedMultiSelectUi();
    }

    private void RefreshSavedButton_OnClick(object? sender, RoutedEventArgs e)
    {
        LoadSavedLevels();
    }

    private void SavedSearchTextBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        ApplySavedFilter();
    }

    private void SavedSourceComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents)
        {
            return;
        }

        LoadSavedLevels();
    }

    private bool _suppressComboEvents;

    /// <summary>
    /// A ComboBox does not redraw its closed box when the selected item's text changes,
    /// so after a language switch the box stayed empty. Reselecting refreshes it.
    /// </summary>
    private void RefreshComboBoxSelectionBox(ComboBox comboBox)
    {
        var index = comboBox.SelectedIndex;
        _suppressComboEvents = true;
        try
        {
            comboBox.SelectedIndex = -1;
            comboBox.SelectedIndex = index < 0 ? 0 : index;
        }
        finally
        {
            _suppressComboEvents = false;
        }
    }

    private void SavedPreviewFrame_OnTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source &&
            (source.FindAncestorOfType<Button>(includeSelf: true) != null ||
             source.FindAncestorOfType<global::Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) != null))
        {
            return;
        }

        OpenSavedCourseViewer();
        e.Handled = true;
    }

    private void ExpandSavedPreviewButton_OnClick(object? sender, RoutedEventArgs e)
    {
        OpenSavedCourseViewer();
    }

    private void OpenSavedCourseViewer()
    {
        if (_selectedPreviewLevel is not { } level || CourseViewerOverlay.IsOpen)
        {
            return;
        }

        OpenCourseViewerOverlay(level, SavedPreviewFrame, ResolveCourseFolder, _selectedPreviewFile, showHiddenBlocks: false);
    }

    /// <summary>Opens the zooming course viewer overlay for any tab; origin is the preview it grows out of.</summary>
    private void OpenCourseViewerOverlay(
        LevelInfo level,
        Control origin,
        Func<LevelInfo, string?> resolveFolder,
        string startArea,
        bool showHiddenBlocks)
    {
        var title = string.IsNullOrWhiteSpace(level.Name) ? level.LevelId.ToString() : level.Name;
        if (level.LevelId > 0)
        {
            title = $"{title}  ·  {level.DisplayCode}";
        }

        CourseViewerOverlay.Open(
            origin,
            title,
            HasUnderworld(level, resolveFolder),
            startArea,
            showHiddenBlocks,
            areaFile =>
            {
                var folder = resolveFolder(level);
                var courseData = folder == null ? "" : Path.Combine(folder, areaFile);
                if (string.IsNullOrWhiteSpace(courseData) || !File.Exists(courseData))
                {
                    return (null, $"No {areaFile} found for this entry.");
                }

                try
                {
                    var preview = _courseParser.Read(courseData);
                    var areaName = areaFile == CourseViewerOverlay.SubArea ? "Underworld" : "Overworld";
                    return (preview, $"{areaName} - {preview.Summary}");
                }
                catch (Exception ex)
                {
                    return (null, $"Preview could not be loaded: {ex.Message}");
                }
            },
            GetAreaSwitchText);
    }

    private async void SavedMovePackComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSavedMovePackComboBox ||
            SavedMovePackComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var tag = item.Tag?.ToString();
        if (string.Equals(tag, SavedMovePlaceholderTag, StringComparison.Ordinal))
        {
            return;
        }

        var levels = _isSavedMultiSelectMode
            ? GetMultiSelectedSavedNodes().Select(node => node.Level).OfType<LevelInfo>().ToList()
            : _selectedPreviewLevel == null ? new List<LevelInfo>() : new List<LevelInfo> { _selectedPreviewLevel };
        if (levels.Count == 0)
        {
            ResetSavedMovePackSelection();
            return;
        }

        var targetPackName = string.IsNullOrWhiteSpace(tag) ? null : tag;
        await RunSafeAsync(_ =>
        {
            foreach (var level in levels)
            {
                _downloadService.MoveToPack(level, targetPackName);
            }

            var targetName = string.IsNullOrWhiteSpace(targetPackName) ? T("NoLevelPack") : targetPackName;
            SetSavedMultiSelectMode(false);
            LoadSavedLevels();
            SetStatus($"Moved {levels.Count} saved course(s) to {targetName}.");
            return Task.CompletedTask;
        });
        ResetSavedMovePackSelection();
    }

    private void ResetSavedMovePackSelection()
    {
        _isUpdatingSavedMovePackComboBox = true;
        try
        {
            SavedMovePackComboBox.SelectedIndex = SavedMovePackComboBox.Items.Count > 0 ? 0 : -1;
        }
        finally
        {
            _isUpdatingSavedMovePackComboBox = false;
        }
    }

    private void ProfileComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingCemuProfiles)
        {
            return;
        }

        if (IsFtpSource)
        {
            if (ProfileComboBox.SelectedItem is WiiUSaveProfile ftpProfile)
            {
                _settings.WiiUFtp.Profile = ftpProfile.Key;
                _store.SaveSettings(_settings);
                Dispatcher.UIThread.Post(RefreshCemuLevels); // not inside SelectionChanged, see below
            }

            return;
        }

        SaveSettingsFromUi();
        _store.SaveSettings(_settings);

        // RefreshCemuLevels rebuilds this combo box's items. Doing that inside its own SelectionChanged makes
        // Avalonia throw (Items.Clear during a selection commit), which crashed the app on every profile switch.
        Dispatcher.UIThread.Post(() =>
        {
            RefreshCemuLevels();
            if (GetSavedSource() == "cemu")
            {
                LoadSavedLevels();
            }
        });
    }

    private void RefreshCemuButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
        RefreshCemuLevels();
    }

    private void OpenCemuFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenPath(string.IsNullOrWhiteSpace(_coursebotProfilePath) ? GetCemuProfilePath() : _coursebotProfilePath);
    }

    /// <summary>Opens the course page with the replace list for a Coursebot slot.</summary>
    private void OpenCemuReplacePage(SavedLevelNode node)
    {
        if (node.Level is not { } level)
        {
            return;
        }

        _selectedCemuNode = node;
        _selectedCemuReplacementLevel = null;
        CemuReplaceResultsListBox.SelectedItem = null;
        CemuReplaceSearchTextBox.Text = "";
        OpenCemuLevelPage(level);
        LoadCemuReplaceResults("");
    }

    private void CemuReplaceSearchTextBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        LoadCemuReplaceResults(CemuReplaceSearchTextBox.Text?.Trim() ?? "");
    }

    private void CemuReplaceResultsListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selectedCemuReplacementLevel = CemuReplaceResultsListBox.SelectedItem as LevelInfo;
        UpdateReplaceCemuLevelButtonState();
    }

    private async void ReplaceCemuLevelButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedCemuNode?.Level is not { } cemuLevel || _selectedCemuReplacementLevel == null)
        {
            return;
        }

        var replacementFolder = ResolveDownloadedCourseFolder(_selectedCemuReplacementLevel);
        if (replacementFolder == null)
        {
            SetStatus("Selected replacement level is no longer available.");
            return;
        }

        if (_pendingNewSlotPosition is { } newSlotPosition)
        {
            await AddCourseToEmptySlotAsync(cemuLevel, newSlotPosition, replacementFolder);
            return;
        }

        var confirmed = await ShowConfirmDialogAsync(
            T("ReplaceCemuLevelTitle"),
            string.Format(CultureInfo.InvariantCulture, T("ReplaceCemuLevelWarning"), cemuLevel.Name, _selectedCemuReplacementLevel.Name) + FtpGameRunningNote(),
            T("Replace"),
            T("Cancel"));
        if (!confirmed)
        {
            return;
        }

        if (IsFtpSource)
        {
            await ReplaceFtpCourseAsync(cemuLevel, _selectedCemuReplacementLevel, replacementFolder);
            return;
        }

        await RunSafeAsync(_ =>
        {
            var cemuFolder = cemuLevel.Folder;
            _standardSoundService.EnsureCourseSoundFile(replacementFolder);
            var backupFolder = _cemuSaveService.BackupAndReplace(cemuLevel, _selectedCemuReplacementLevel, replacementFolder);
            _thumbnailLoader.InvalidateCourseThumbnail(cemuFolder);
            _thumbnailLoader.InvalidateCourseThumbnail(backupFolder);
            RefreshCemuLevels();
            LoadSavedLevels();
            var refreshedNode = _cemuNodes.FirstOrDefault(node =>
                node.Level != null &&
                string.Equals(node.Level.Folder, cemuFolder, StringComparison.OrdinalIgnoreCase));
            if (refreshedNode?.Level != null)
            {
                _selectedCemuNode = refreshedNode;
                OpenCemuLevelPage(refreshedNode.Level);
                LoadCemuReplaceResults(CemuReplaceSearchTextBox.Text?.Trim() ?? "");
            }

            SetStatus($"Replaced CEMU level. Backup: {backupFolder}");
            return Task.CompletedTask;
        });
    }

    private void OpenSavedFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenPath(GetSelectedSavedRoot());
    }

    private void OpenSelectedLevelFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedPreviewLevel == null)
        {
            return;
        }

        DesktopIntegration.OpenPath(ResolveCourseFolder(_selectedPreviewLevel));
    }

    private async void DeleteSavedButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_isSavedMultiSelectMode)
        {
            var selectedLevels = GetMultiSelectedSavedNodes()
                .Select(node => node.Level)
                .OfType<LevelInfo>()
                .ToList();
            if (selectedLevels.Count == 0)
            {
                return;
            }

            await RunSafeAsync(token =>
            {
                foreach (var level in selectedLevels)
                {
                    _downloadService.Delete(level);
                }

                SetSavedMultiSelectMode(false);
                LoadSavedLevels();
                SetStatus($"Deleted {selectedLevels.Count} saved course(s).");
                return Task.CompletedTask;
            });
            return;
        }

        if (_selectedPackNode is { PackName: { } packName, PackFolder: { } packFolder })
        {
            await RemovePackFolderAsync(packName, packFolder);
            return;
        }

        if (SavedLevelsTreeView.SelectedItem is not SavedLevelNode { Level: { } level })
        {
            return;
        }

        await RunSafeAsync(token =>
        {
            _downloadService.Delete(level);
            LoadSavedLevels();
            SetStatus($"Deleted {level.LevelId}.");
            return Task.CompletedTask;
        });
    }

    private async void RemoveSelectedPackButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedPackNode is not { PackName: { } packName, PackFolder: { } packFolder })
        {
            return;
        }

        await RemovePackFolderAsync(packName, packFolder);
    }

    private async void DeletePackButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not SavedLevelNode { PackName: { } packName, PackFolder: { } packFolder })
        {
            return;
        }

        e.Handled = true;
        var confirmed = await ShowConfirmDialogAsync(
            T("RemovePackTitle"),
            string.Format(CultureInfo.InvariantCulture, T("RemovePackWarning"), packName),
            T("Delete"),
            T("Cancel"));
        if (!confirmed)
        {
            return;
        }

        await RemovePackFolderAsync(packName, packFolder);
    }

    private async Task RemovePackFolderAsync(string packName, string packFolder)
    {
        await RunSafeAsync(_ =>
        {
            _downloadService.RemovePackFolder(packName, packFolder);
            _selectedPackNode = null;
            RefreshPackNameSuggestions();
            LoadSavedLevels();
            SetStatus($"Removed level pack '{packName}' and moved its courses back.");
            return Task.CompletedTask;
        });
    }

    private async void ResetOfficialButton_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunSafeAsync(async token =>
        {
            SetBusy("Resetting official courses...");
            await _downloadService.ResetOfficialCoursesAsync(new Progress<string>(SetStatus), token);
            LoadSavedLevels();
            SetStatus("Official courses reset.");
        });
    }

    private async void RefreshSavedMetadataButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedPreviewLevel == null)
        {
            return;
        }

        await RunSafeAsync(async token =>
        {
            SaveSettingsFromUi();
            var oldLevel = _selectedPreviewLevel;
            SetBusy($"Refreshing metadata for {oldLevel.LevelId}...");
            var fresh = await _apiClient.GetLevelAsync(_settings, oldLevel.LevelId, token);
            if (fresh == null)
            {
                SetStatus($"No API metadata found for {oldLevel.LevelId}.");
                return;
            }

            fresh.Folder = oldLevel.Folder;
            fresh.Pack = oldLevel.Pack;
            SaveRefreshedSavedLevel(oldLevel, fresh);
            LoadSavedLevels();
            _selectedPreviewLevel = fresh;
            ShowSavedLevelDetails(fresh);
            _ = LoadSavedLevelMiiImagesAsync(fresh);
            LoadCoursePreview(fresh, _selectedPreviewFile);
            SetStatus($"Refreshed metadata for {fresh.LevelId}.");
        });
    }

    private async void RefreshAllDownloadedDataButton_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunSafeAsync(token => RefreshAllDownloadedDataAsync(token, isStartupRefresh: false));
    }

    private async Task RefreshAllDownloadedDataAsync(CancellationToken token, bool isStartupRefresh)
    {
        if (_isRefreshingAllDownloadedData)
        {
            if (!isStartupRefresh)
            {
                SetStatus("Downloaded metadata refresh is already running.");
            }

            return;
        }

        SaveSettingsFromUi();
        var downloaded = _store.LoadDownloaded();
        var entries = downloaded.ToList();
        if (entries.Count == 0)
        {
            if (!isStartupRefresh)
            {
                SetStatus("No downloaded courses to refresh.");
            }

            return;
        }

        _isRefreshingAllDownloadedData = true;
        RefreshAllDownloadedDataButton.IsEnabled = false;
        try
        {
            var refreshed = 0;
            var failed = 0;
            var prefix = isStartupRefresh ? "Startup refresh" : "Refreshing";
            for (var i = 0; i < entries.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var (key, oldLevel) = entries[i];
                SetStatus($"{prefix} {i + 1}/{entries.Count}: {oldLevel.LevelId}...");

                var fresh = await FetchLevelWithQueueRetryAsync(oldLevel.LevelId, token);
                if (fresh == null)
                {
                    failed++;
                    continue;
                }

                fresh.Folder = oldLevel.Folder;
                fresh.Pack = oldLevel.Pack;
                downloaded[key] = fresh;
                _store.SaveDownloaded(downloaded);
                refreshed++;

                if (i + 1 < entries.Count)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(900), token);
                }
            }

            LoadSavedLevels();
            SetStatus($"Downloaded metadata refresh complete: {refreshed} refreshed, {failed} failed.");
        }
        finally
        {
            _isRefreshingAllDownloadedData = false;
            RefreshAllDownloadedDataButton.IsEnabled = true;
        }
    }

    private async Task<LevelInfo?> FetchLevelWithQueueRetryAsync(long levelId, CancellationToken token)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return await _apiClient.GetLevelAsync(_settings, levelId, token);
            }
            catch (HttpRequestException) when (attempt < 3)
            {
                SetStatus($"API throttled or failed for {levelId}; retrying...");
                await Task.Delay(TimeSpan.FromSeconds(4 * attempt), token);
            }
        }

        SetStatus($"Could not refresh {levelId}.");
        return null;
    }

    private void SaveSettingsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
        _store.SaveSettings(_settings);
        ApplyLanguage();
        RefreshCemuLevels();
        SetStatus(T("SettingsSaved"));
    }

    private void ResetSettingsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _settings = new AppSettings();
        LoadSettingsIntoUi();
        _store.SaveSettings(_settings);
        ApplyLanguage();
        RefreshCemuLevels();
        SetStatus(T("SettingsReset"));
    }

    private void LanguageComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        // While the settings are put into the UI, the other fields still hold their old values: reading them back
        // here would overwrite the loaded settings (this lost the Wii U FTP host on every start).
        if (_isLoadingSettings)
        {
            ApplyLanguage();
            return;
        }

        SaveSettingsFromUi();
        ApplyLanguage();
        _store.SaveSettings(_settings);
    }

    private void ThemeComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings || _suppressComboEvents)
        {
            return;
        }

        SaveSettingsFromUi();
        _themeService.SetMode(_settings.Theme);
        _store.SaveSettings(_settings);
    }

    private void ReleaseChannelComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        SaveSettingsFromUi();
        _store.SaveSettings(_settings);
        ClearAvailableUpdate();
        UpdateReleaseStatusUi();
        ApplyChangeNotesFilter();
        _ = CheckForUpdatesAsync(_lifetimeCts.Token, TimeSpan.Zero);
    }

    private void ShowPrereleaseChangeNotesCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        ApplyChangeNotesFilter();
    }

    private async void RefreshChangeNotesButton_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunSafeAsync(LoadChangeNotesAsync);
    }

    private void HideViewerInfoCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        _settings.HideViewerInfo = HideViewerInfoCheckBox.IsChecked == true;
        ApplyViewerInfoVisibility();
        _store.SaveSettings(_settings);
    }

    private void DebugSettingsCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        SaveDebugSettingsFromUi();
        ApplyDebugSettings();
        _store.SaveSettings(_settings);
    }

    private void OpenProxyFileButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!File.Exists(_paths.ProxyFile))
        {
            File.WriteAllText(_paths.ProxyFile, "");
        }

        DesktopIntegration.OpenPath(_paths.ProxyFile);
    }

    private async void UpdateButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_isUpdating)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_availableUpdateAssetDownloadUrl) ||
            string.IsNullOrWhiteSpace(_availableUpdateSha256))
        {
            if (!string.IsNullOrWhiteSpace(_availableUpdateUrl))
            {
                DesktopIntegration.OpenUrl(_availableUpdateUrl);
            }

            return;
        }

        await RunSafeAsync(DownloadAndStartUpdaterAsync);
    }

    private async Task DownloadAndStartUpdaterAsync(CancellationToken token)
    {
        var updateAssetDownloadUrl = _availableUpdateAssetDownloadUrl;
        var expectedSha256 = _availableUpdateSha256;
        if (string.IsNullOrWhiteSpace(updateAssetDownloadUrl) || string.IsNullOrWhiteSpace(expectedSha256))
        {
            throw new InvalidOperationException(T("OpenReleasePage"));
        }

        _isUpdating = true;
        UpdateButton.IsEnabled = false;
        try
        {
            SetBusy(string.Format(CultureInfo.InvariantCulture, T("DownloadingUpdate"), _availableUpdateVersion));
            var updateDirectory = Path.Combine(_paths.DataDirectory, "UpdateCache");
            Directory.CreateDirectory(updateDirectory);
            var packageName = string.IsNullOrWhiteSpace(_availableUpdateAssetName)
                ? "update-package"
                : SanitizeDownloadFileName(_availableUpdateAssetName);
            var packagePath = Path.Combine(updateDirectory, packageName);

            using var request = new HttpRequestMessage(HttpMethod.Get, updateAssetDownloadUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", "SMM1-Level-Downloader-Avalonia");
            using var response = await _statusHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();

            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = File.Create(packagePath))
            {
                await input.CopyToAsync(output, token);
            }

            var actualHash = UpdateInstaller.ComputeSha256(packagePath);
            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(T("UpdateHashMismatch"));
            }

            var executablePath = Environment.ProcessPath ?? throw new InvalidOperationException(T("UpdateExecutableMissing"));
            var installDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory;
            UpdateInstaller.Start(new UpdatePlan
            {
                ParentProcessId = Environment.ProcessId,
                PackagePath = packagePath,
                ExpectedSha256 = expectedSha256,
                InstallDirectory = installDirectory,
                AppExecutablePath = executablePath
            });

            SetStatus(T("UpdateRestarting"));
            Close();
        }
        finally
        {
            _isUpdating = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private void HerobrineGithubButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://github.com/HerobrineTV");
    }

    private void HerobrineDiscordButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://discord.com/invite/5bbpH2SpGN");
    }

    private void HerobrineTwitterButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://twitter.com/HerobrineTVv");
    }

    private void DonateButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DonateOverlay.Open(sender as Control);
    }

    private void SnoozbusterGithubButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://github.com/snoozbuster");
    }

    private void LeoMauroGithubButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://github.com/leomaurodesenv");
    }

    private void PalmettoGithubButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://github.com/ThePalmetto");
    }

    private void NobleD4GithubButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://github.com/NobleD4/MARIO-MAKER-D4TA-EDITOR");
    }

    private void SpritersResourceButton_OnClick(object? sender, RoutedEventArgs e)
    {
        DesktopIntegration.OpenUrl("https://www.spriters-resource.com/wii_u/supermariomaker/");
    }

    private void RefreshPackNameSuggestions()
    {
        PackNameTextBox.ItemsSource = _store.LoadLevelPacks()
            .Keys
            .Where(name => !string.Equals(name, LevelBackupsFolderName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        RefreshSavedMovePackOptions();
    }

    private void RefreshSavedMovePackOptions()
    {
        _isUpdatingSavedMovePackComboBox = true;
        try
        {
            SavedMovePackComboBox.Items.Clear();
            SavedMovePackComboBox.Items.Add(new ComboBoxItem
            {
                Content = T("MoveToLevelPack"),
                Tag = SavedMovePlaceholderTag,
                IsEnabled = false
            });
            SavedMovePackComboBox.Items.Add(new ComboBoxItem
            {
                Content = T("NoLevelPack"),
                Tag = ""
            });

            foreach (var packName in _store.LoadLevelPacks()
                         .Keys
                         .Where(name => !string.Equals(name, LevelBackupsFolderName, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                SavedMovePackComboBox.Items.Add(new ComboBoxItem
                {
                    Content = packName,
                    Tag = packName
                });
            }

            SavedMovePackComboBox.SelectedIndex = 0;
        }
        finally
        {
            _isUpdatingSavedMovePackComboBox = false;
        }
    }

    private void PackNameTextBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isApplyingPackNameSuggestion)
        {
            return;
        }

        var text = PackNameTextBox.Text?.Trim() ?? "";
        var hasMatch = !string.IsNullOrWhiteSpace(text) &&
                       _store.LoadLevelPacks().Keys.Any(name =>
                           name.Contains(text, StringComparison.OrdinalIgnoreCase));
        PackNameTextBox.IsDropDownOpen = hasMatch;
    }

    private async void PackNameTextBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var packName = e.AddedItems.OfType<string>().FirstOrDefault() ??
                       PackNameTextBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(packName))
        {
            return;
        }

        _isApplyingPackNameSuggestion = true;
        try
        {
            ApplyPackNameSuggestion(packName);
            await Dispatcher.UIThread.InvokeAsync(() => ApplyPackNameSuggestion(packName), DispatcherPriority.Loaded);
            await Task.Delay(50);
            ApplyPackNameSuggestion(packName);
        }
        finally
        {
            _isApplyingPackNameSuggestion = false;
        }
    }

    private void ApplyPackNameSuggestion(string packName)
    {
        PackNameTextBox.Text = packName;
        PackNameTextBox.IsDropDownOpen = false;
        PackNameTextBox.SelectedItem = null;
    }

    /// <summary>Returns false if the download failed.</summary>
    private async Task<bool> DownloadLevelAsync(LevelInfo level, bool showErrorPopup = true)
    {
        if (IsLevelDownloaded(level))
        {
            MarkDownloadState(level);
            return true;
        }

        var state = GetDownloadState(level.LevelId);
        if (state.IsDownloading)
        {
            ApplyDownloadState(level);
            return true;
        }

        using var cts = new CancellationTokenSource();
        string? packFolder = null;
        try
        {
            SaveSettingsFromUi();
            DownloadProgressBar.Value = 0;
            state.IsDownloaded = false;
            state.IsDownloading = true;
            state.ProgressText = "Starting download...";
            ApplyDownloadStateToSearchResults(level.LevelId);
            var progress = new Progress<string>(message =>
            {
                SetStatus(message);
                DownloadStatusText.Text = message;
                DownloadProgressBar.Value = Math.Min(100, DownloadProgressBar.Value + 18);
                state.ProgressText = $"{DownloadProgressBar.Value:0}% - {message}";
                ApplyDownloadStateToSearchResults(level.LevelId);
            });

            packFolder = GetPackFolderIfEnabled();
            _standardSoundService.EnsureStandardSoundFile();
            await EnsureCreatorMiiDataAsync(level, cts.Token);
            await DownloadWithPreviewCacheAsync(level, packFolder, progress, cts.Token);
            _standardSoundService.EnsureCourseSoundFile(level.Folder);
            await RegisterLevelDownloadAsync(level.LevelId, cts.Token);
            DownloadProgressBar.Value = 100;
            state.ProgressText = "100% - Download complete.";
            state.IsDownloaded = true;
            LoadDownloadedThumbnail(level);
            LoadSavedLevels();
            return true;
        }
        catch (Exception ex)
        {
            _downloadService.CleanupFailedDownload(level, packFolder);
            state.IsDownloaded = false;
            state.IsDownloading = false;
            state.ProgressText = "";
            level.IsDownloaded = false;
            level.IsDownloading = false;
            level.DownloadProgressText = "";
            level.Folder = "";
            ApplyDownloadStateToSearchResults(level.LevelId);
            LoadSavedLevels();
            var message = GetDownloadErrorMessage(ex);
            state.ProgressText = message;
            if (showErrorPopup)
            {
                ShowDownloadError(level, message, ex);
            }

            ReportError(message, ex);
            DownloadStatusText.Text = message;
            return false;
        }
        finally
        {
            state.IsDownloading = false;
            ApplyDownloadStateToSearchResults(level.LevelId);
        }
    }

    // The creator's Mii is written into the downloaded course files. Search results normally carry it;
    // if not, ask the API for the level. Without it the course is still patched, only without a Mii.
    private async Task EnsureCreatorMiiDataAsync(LevelInfo level, CancellationToken cancellationToken)
    {
        if (CourseFilePatcher.TryDecodeMiiStoreData(level.CreatorMiiData) != null)
        {
            return;
        }

        try
        {
            var fresh = await _apiClient.GetLevelAsync(_settings, level.LevelId, cancellationToken);
            if (!string.IsNullOrWhiteSpace(fresh?.CreatorMiiData))
            {
                level.CreatorMiiData = fresh.CreatorMiiData;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            ReportWarning($"Could not load creator Mii for {level.LevelId}: {ex.Message}", ex);
        }
    }

    private async Task RegisterLevelDownloadAsync(long levelId, CancellationToken cancellationToken)
    {
        try
        {
            await _apiClient.RegisterLevelDownloadAsync(_settings, levelId, cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
        }
        catch
        {
            // Analytics must not block or fail the actual level download.
        }
    }

    private void LoadSettingsIntoUi()
    {
        _settings = _store.LoadSettings();
        var cemuDirectory = _cemuSaveService.ResolveCemuDirectory();

        _isLoadingSettings = true;
        try
        {
            SearchTextBox.Text = _settings.LastSearchPhrase;
            SearchLevelNameCheckBox.IsChecked = _settings.SearchParams.LevelName;
            SearchLevelIdCheckBox.IsChecked = _settings.SearchParams.LevelID;
            SearchCreatorNameCheckBox.IsChecked = _settings.SearchParams.CreatorName;
            SearchCreatorIdCheckBox.IsChecked = _settings.SearchParams.CreatorID;
            LoadSearchFiltersIntoUi(_settings.SearchParams.Filters);
            HideViewerInfoCheckBox.IsChecked = _settings.HideViewerInfo;
            DebugLevelViewerCheckBox.IsChecked = _settings.Debug.LevelViewer;
            DebugTileRegionsCheckBox.IsChecked = _settings.Debug.TileRegions;
            ShowGridCheckBox.IsChecked = _settings.Debug.ShowGrid;
            UseProxyCheckBox.IsChecked = _settings.UseProxy;
            DownloadThumbnailsOnSearchCheckBox.IsChecked = _settings.DownloadThumbnailsOnSearch;
            ThumbnailCacheLimitUpDown.Value = _settings.ThumbnailCacheLimitMb;
            UpscaleThumbnailsCheckBox.IsChecked = _settings.UpscaleThumbnails;
            LoadContributionSettingsIntoUi();
            LoadAutostartIntoUi();
            ApiLinkTextBox.Text = _settings.ApiLink;
            SelectComboBoxItemByTag(LanguageComboBox, _settings.Language);
            SelectComboBoxItemByTag(ReleaseChannelComboBox, ReleaseChannel.Normalize(_settings.ReleaseChannel));
            SelectComboBoxItemByTag(ThemeComboBox, AppThemeService.Normalize(_settings.Theme));
        }
        finally
        {
            _isLoadingSettings = false;
        }

        _themeService.SetMode(_settings.Theme);

        InitializeCoursebot();
        InitializeBackupUi();
        InitializeLocalServerUi();
        LoadProfiles(cemuDirectory);
        ApplyDebugSettings();
    }

    private void SaveSettingsFromUi()
    {
        _settings.LastSearchPhrase = SearchTextBox.Text?.Trim() ?? "";
        _settings.SearchParams.LevelName = SearchLevelNameCheckBox.IsChecked == true;
        _settings.SearchParams.LevelID = SearchLevelIdCheckBox.IsChecked == true;
        _settings.SearchParams.CreatorName = SearchCreatorNameCheckBox.IsChecked == true;
        _settings.SearchParams.CreatorID = SearchCreatorIdCheckBox.IsChecked == true;
        _settings.SearchParams.Filters = ReadSearchFiltersFromUi();
        _settings.HideViewerInfo = HideViewerInfoCheckBox.IsChecked == true;
        SaveDebugSettingsFromUi();
        _settings.UseProxy = UseProxyCheckBox.IsChecked == true;
        _settings.DownloadThumbnailsOnSearch = DownloadThumbnailsOnSearchCheckBox.IsChecked == true;
        _settings.ThumbnailCacheLimitMb = ReadThumbnailCacheLimitFromUi();
        _settings.UpscaleThumbnails = UpscaleThumbnailsCheckBox.IsChecked == true;
        _settings.ApiLink = string.IsNullOrWhiteSpace(ApiLinkTextBox.Text)
            ? "https://api.bobac-analytics.com/smm1"
            : ApiLinkTextBox.Text.Trim();
        if (!IsFtpSource)
        {
            _settings.SelectedProfile = ProfileComboBox.SelectedItem?.ToString() ?? _settings.SelectedProfile;
        }

        SaveCoursebotSettingsFromUi();
        _settings.Language = (LanguageComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "en";
        _settings.ReleaseChannel =
            ReleaseChannel.Normalize((ReleaseChannelComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString());
        _settings.Theme = AppThemeService.Normalize((ThemeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString());
    }

    private void LoadSearchFiltersIntoUi(SearchFilters filters)
    {
        FilterMinStarsTextBox.Text = filters.MinStars?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMaxStarsTextBox.Text = filters.MaxStars?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMinClearRateTextBox.Text = filters.MinClearRate?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        FilterMaxClearRateTextBox.Text = filters.MaxClearRate?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        FilterMinAttemptsTextBox.Text = filters.MinAttempts?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMaxAttemptsTextBox.Text = filters.MaxAttempts?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMinClearsTextBox.Text = filters.MinClears?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMaxClearsTextBox.Text = filters.MaxClears?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMinObjectsTextBox.Text = filters.MinObjects?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMaxObjectsTextBox.Text = filters.MaxObjects?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMinTimeLimitTextBox.Text = filters.MinTimeLimit?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterMaxTimeLimitTextBox.Text = filters.MaxTimeLimit?.ToString(CultureInfo.InvariantCulture) ?? "";
        FilterUploadFromPicker.SelectedDate = ParseFilterDate(filters.UploadFrom);
        FilterUploadToPicker.SelectedDate = ParseFilterDate(filters.UploadTo);
        SearchStyleFilterBar.SetSelection(
            filters.GameStyles.Select(CourseStyleInfo.ParseGameStyle),
            filters.Themes.Select(CourseStyleInfo.ParseTheme));
        FilterOnlyWithCourseFileCheckBox.IsChecked = filters.OnlyWithCourseFile;
        SelectComboBoxItemByTag(SearchOrderByComboBox, filters.OrderBy);
        SelectComboBoxItemByTag(SearchOrderDirectionComboBox, filters.OrderDirection);
        UpdateSearchFilterButton();
    }

    private void SearchFilterButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SearchFilterPanel.IsVisible = !SearchFilterPanel.IsVisible;
        SearchFilterButton.Classes.Set("open", SearchFilterPanel.IsVisible);
        UpdateSearchFilterButton();
    }

    /// <summary>"Filter" plus the number of active filters, so hidden filters are not forgotten.</summary>
    private void UpdateSearchFilterButton()
    {
        var filters = ReadSearchFiltersFromUi();
        var active = filters.ActiveRangeFilterCount +
                     (filters.OrderBy != "entry" || filters.OrderDirection != "desc" ? 1 : 0);
        SearchFilterButtonText.Text = active > 0 ? $"{T("Filter")} ({active})" : T("Filter");
        SearchFilterButton.Classes.Set("active", active > 0);
        SearchInLabel.Text = T("SearchIn");
        FilterAndSortLabel.Text = T("Filter");
        SortByLabel.Text = T("SortBy");
        FilterStyleLabel.Text = T("FilterStyle");
    }
    private SearchFilters ReadSearchFiltersFromUi()
    {
        return new SearchFilters
        {
            MinStars = ParseFilterInteger(FilterMinStarsTextBox.Text),
            MaxStars = ParseFilterInteger(FilterMaxStarsTextBox.Text),
            MinClearRate = ParseFilterNumber(FilterMinClearRateTextBox.Text, 0, 100),
            MaxClearRate = ParseFilterNumber(FilterMaxClearRateTextBox.Text, 0, 100),
            MinAttempts = ParseFilterInteger(FilterMinAttemptsTextBox.Text),
            MaxAttempts = ParseFilterInteger(FilterMaxAttemptsTextBox.Text),
            MinClears = ParseFilterInteger(FilterMinClearsTextBox.Text),
            MaxClears = ParseFilterInteger(FilterMaxClearsTextBox.Text),
            MinObjects = ParseFilterInteger(FilterMinObjectsTextBox.Text),
            MaxObjects = ParseFilterInteger(FilterMaxObjectsTextBox.Text),
            MinTimeLimit = ParseFilterInteger(FilterMinTimeLimitTextBox.Text),
            MaxTimeLimit = ParseFilterInteger(FilterMaxTimeLimitTextBox.Text),
            UploadFrom = FormatFilterDate(FilterUploadFromPicker.SelectedDate),
            UploadTo = FormatFilterDate(FilterUploadToPicker.SelectedDate),
            GameStyles = SearchStyleFilterBar.SelectedGameStyles.Select(GameStyleApiCode).OfType<string>().Order().ToList(),
            Themes = SearchStyleFilterBar.SelectedThemes.Select(theme => (int)theme - 1).Where(theme => theme >= 0).Order().ToList(),
            OnlyWithCourseFile = FilterOnlyWithCourseFileCheckBox.IsChecked == true,
            OrderBy = (SearchOrderByComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "entry",
            OrderDirection = (SearchOrderDirectionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "desc"
        };
    }

    private static string? GameStyleApiCode(GameStyle style) => style switch
    {
        GameStyle.Smb1 => "M1",
        GameStyle.Smb3 => "M3",
        GameStyle.Smw => "MW",
        GameStyle.Nsmbu => "WU",
        _ => null
    };

    private static DateTime? ParseFilterDate(string? text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static string? FormatFilterDate(DateTime? date) =>
        date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // Whole-number filters (stars, attempts, clears); "1,000" and "1.000" are not accepted as thousands.
    private static int? ParseFilterInteger(string? text)
    {
        var value = ParseFilterNumber(text, 0, int.MaxValue);
        return value.HasValue ? (int)Math.Floor(value.Value) : null;
    }

    // Empty or invalid input means "no filter"; accepts "2.5", "2,5" and "2.5%".
    private static double? ParseFilterNumber(string? text, double min, double max)
    {
        var trimmed = text?.Trim().TrimEnd('%').Trim().Replace(',', '.');
        if (string.IsNullOrEmpty(trimmed) ||
            !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value))
        {
            return null;
        }

        return Math.Clamp(value, min, max);
    }

    private void SaveDebugSettingsFromUi()
    {
        _settings.Debug.LevelViewer = DebugLevelViewerCheckBox.IsChecked == true;
        _settings.Debug.TileRegions = DebugTileRegionsCheckBox.IsChecked == true;
        _settings.Debug.ShowGrid = ShowGridCheckBox.IsChecked == true;
    }

    private void ApplyLanguage()
    {
        VersionText.Text = $"{T("Version")}: {CurrentReleaseTag}";
        UpdateNotificationButtonText();
        ApplyFeedTexts();
        DownloadTab.Header = T("DownloadTab");
        SavedCoursesTab.Header = T("SavedCoursesTab");
        CemuTab.Header = T("CemuTab");
        SettingsTab.Header = T("SettingsTab");
        ChangeNotesTab.Header = T("ChangeNotesTab");
        CreditsTab.Header = T("CreditsTab");

        SearchCoursesTitle.Text = T("SearchCourses");
        SearchTextBox.Watermark = T("SearchWatermark");
        SearchButtonText.Text = T("Search");
        RandomButton.Content = T("Random");
        SearchLevelNameCheckBox.Content = T("LevelName");
        SearchLevelIdCheckBox.Content = T("LevelId");
        SearchCreatorNameCheckBox.Content = T("CreatorName");
        SearchCreatorIdCheckBox.Content = T("CreatorId");
        FilterMinStarsTextBox.Watermark = T("FilterMinStars");
        UpdateSearchFilterButton();
        FilterMaxStarsTextBox.Watermark = T("FilterMaxStars");
        FilterMinClearRateTextBox.Watermark = T("FilterMinClearRate");
        FilterMaxClearRateTextBox.Watermark = T("FilterMaxClearRate");
        FilterMinAttemptsTextBox.Watermark = T("FilterMinAttempts");
        FilterMaxAttemptsTextBox.Watermark = T("FilterMaxAttempts");
        FilterMinClearsTextBox.Watermark = T("FilterMinClears");
        FilterMaxClearsTextBox.Watermark = T("FilterMaxClears");
        FilterMinObjectsTextBox.Watermark = T("FilterMinObjects");
        FilterMaxObjectsTextBox.Watermark = T("FilterMaxObjects");
        FilterMinTimeLimitTextBox.Watermark = T("FilterMinTimeLimit");
        FilterMaxTimeLimitTextBox.Watermark = T("FilterMaxTimeLimit");
        FilterUploadFromPicker.Watermark = T("FilterUploadFrom");
        FilterUploadToPicker.Watermark = T("FilterUploadTo");
        FilterOnlyWithCourseFileCheckBox.Content = T("FilterOnlyWithCourseFile");
        FilterDetailsHintText.Text = T("FilterDetailsHint");
        SearchStyleFilterBar.ClearToolTip = T("FilterStyleClear");
        OrderByNewestItem.Content = T("OrderByNewest");
        OrderByUploadDateItem.Content = T("OrderByUploadDate");
        OrderByClearRateItem.Content = T("OrderByClearRate");
        OrderByStarsItem.Content = T("OrderByStars");
        OrderByAttemptsItem.Content = T("OrderByAttempts");
        OrderByClearsItem.Content = T("OrderByClears");
        OrderByFailuresItem.Content = T("OrderByFailures");
        OrderByFirstClearItem.Content = T("OrderByFirstClear");
        OrderByClearCheckDeathsItem.Content = T("OrderByClearCheckDeaths");
        OrderByDownloadsItem.Content = T("OrderByDownloads");
        OrderByWorldRecordItem.Content = T("OrderByWorldRecord");
        OrderByObjectCountItem.Content = T("OrderByObjectCount");
        OrderByCourseLengthItem.Content = T("OrderByCourseLength");
        OrderByTimeLimitItem.Content = T("OrderByTimeLimit");
        OrderByGameStyleItem.Content = T("OrderByGameStyle");
        OrderByThemeItem.Content = T("OrderByTheme");
        OrderByEditTimeItem.Content = T("OrderByEditTime");
        OrderDescendingItem.Content = T("OrderDescending");
        OrderAscendingItem.Content = T("OrderAscending");
        DownloadToPackCheckBox.Content = T("SaveInLevelPack");
        PackNameTextBox.Watermark = T("LevelPackName");
        MultiSelectDownloadButton.Content = _isDownloadMultiSelectMode ? T("ExitMultiSelect") : T("MultiSelect");
        SelectAllDownloadButton.Content = T("SelectAll");
        DownloadAllButton.Content = T("DownloadAllResults");
        UpdateDownloadMultiSelectUi();
        _loadMoreSearchResultsItem.Text = T("LoadMore");
        SelectedCourseTitle.Text = T("SelectedCourse");
        SelectedLevelTitle.Text = T("NoCourseSelected");
        SelectedCreatorHeader.Text = T("Creator");
        SelectedWorldRecordHeader.Text = T("WorldRecord");
        BackFromProfileButton.Content = T("Back");
        BackFromCemuLevelButton.Content = T("Back");
        BackFromViewerButton.Content = T("Back");
        ProfileTitle.Text = T("UserProfile");
        ProfileSelectedLevelTitle.Text = T("NoLevelSelected");
        ProfileSelectedCreatorHeader.Text = T("Creator");
        ProfileSelectedWorldRecordHeader.Text = T("WorldRecord");

        foreach (var item in SavedSourceComboBox.Items.OfType<ComboBoxItem>())
        {
            item.Content = item.Tag?.ToString() switch
            {
                "downloaded" => T("SavedCourses"),
                "official" => T("OfficialTestingCourses"),
                "cemu" => T("CemuProfileCourses"),
                "backupped" => T("BackuppedCourses"),
                _ => item.Content
            };
        }

        RefreshComboBoxSelectionBox(SavedSourceComboBox);
        ThemeLabel.Text = T("Appearance");
        foreach (var item in ThemeComboBox.Items.OfType<ComboBoxItem>())
        {
            item.Content = item.Tag?.ToString() switch
            {
                AppThemeService.Light => T("ThemeLight"),
                AppThemeService.Dark => T("ThemeDark"),
                _ => T("ThemeSystem")
            };
        }

        RefreshComboBoxSelectionBox(ThemeComboBox);
        CourseViewerOverlay.RevealHiddenBlocksText = T("RevealHiddenBlocks");
        CourseViewerOverlay.HideHiddenBlocksText = T("HideHiddenBlocks");
        CourseViewerOverlay.CloseText = T("Close");
        CourseStyleNames.UseGerman =string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
        SavedSearchTextBox.Watermark = T("FilterSavedCourses");
        SavedStyleFilterLabel.Text = T("StyleFilter");
        SavedStyleFilterBar.ClearToolTip = T("ClearStyleFilter");
        SavedHeaderTitle.Text = T("SavedCoursesTab");
        ToolTip.SetTip(RefreshSavedButton, T("Refresh"));
        SavedClearsLabel.Text = T("Clears");
        SavedTotalRunsLabel.Text = T("Attempts");
        SavedStarsLabel.Text = T("Stars");
        SavedDownloadsLabel.Text = T("Downloads");
        ToolTip.SetTip(RefreshSavedMetadataButton, T("RefreshData"));
        ToolTip.SetTip(OpenSelectedLevelFolderButton, T("OpenLevelFolder"));
        ToolTip.SetTip(OpenSavedFolderButton, T("OpenFolder"));
        RefreshSavedMovePackOptions();
        MultiSelectSavedButton.Content = _isSavedMultiSelectMode ? T("ExitMultiSelect") : T("MultiSelect");
        SelectAllSavedButton.Content = T("SelectAll");
        DeleteSavedButton.Content = T("DeleteSelected");
        RemoveSelectedPackButton.Content = T("RemoveCoursePackFolder");
        ResetOfficialButton.Content = T("ResetOfficialCourses");
        UpdateSavedMultiSelectUi();
        SavedLevelTitle.Text = T("SelectSavedCourse");
        CoursePreviewInfo.Text = T("CoursePreviewHint");
        OpenSavedCourseViewerText.Text = T("OpenCourseViewer");
        SaveEditorTab.Header = T("SaveEditorTab");
        SaveEditorHint.Text = T("SaveEditorHint");
        SaveEditorRemoveButton.Content = T("SaveEditorRemove");
        SaveEditorSaveButton.Content = T("SaveEditorSave");
        SaveEditorDiscardButton.Content = T("SaveEditorDiscard");
        SaveEditorSearchTextBox.Watermark = T("SaveEditorSearch");
        CoursebotSwapToggle.OnContent = T("CoursebotSwap");
        CoursebotSwapToggle.OffContent = T("CoursebotSwap");
        WiiUFtpTitle.Text = "Wii U FTP";
        WiiUFtpHostLabel.Text = T("WiiUFtpHost");
        WiiUFtpPortLabel.Text = T("WiiUFtpPort");
        WiiUFtpUserLabel.Text = T("WiiUFtpUser");
        WiiUFtpPasswordLabel.Text = T("WiiUFtpPassword");
        WiiUFtpHint.Text = T("WiiUFtpHint");
        WiiUFtpConnectButton.Content = T("WiiUFtpConnect");
        ApplyBackupTexts();
        ApplyLocalServerTexts();
        SaveEditorCostumesTab.Content = T("SaveEditorCostumes");
        SaveEditorPartsTab.Content = T("SaveEditorParts");
        SaveEditorOptionsTab.Content = T("SaveEditorOptions");
        SaveEditorControlsLabel.Text = T("SaveEditorControls");
        SaveEditor3DAudioCheckBox.Content = T("SaveEditor3DAudio");
        SaveEditorNotifyOthersCheckBox.Content = T("SaveEditorNotifyOthers");
        SaveEditorNotifyMineCheckBox.Content = T("SaveEditorNotifyMine");
        SaveEditorUnlockButton.Content = T("SaveEditorUnlockAll");
        SaveEditorLockButton.Content = T("SaveEditorLockAll");
        CoursebotHiddenTitle.Text = T("SaveEditorNotInCoursebot");
        ToolTip.SetTip(SavedPreviewFrame, T("OpenCourseViewer"));
        CourseViewerOverlay.SetDebugTexts(T("DebugMode"), T("DebugLevelViewer"), T("DebugTileRegions"), T("ShowGrid"));
        LevelViewerUnderworldButton.Content = GetAreaSwitchText(_largeViewerFile);
        LevelViewerUnderworldButton.IsVisible = _largeViewerLevel == null ||
                                                HasUnderworld(_largeViewerLevel, ResolveDownloadedCourseFolder);
        LevelViewerHiddenBlocksButton.Content = LevelViewerCanvas.ShowHiddenBlocks
            ? T("HideHiddenBlocks")
            : T("RevealHiddenBlocks");
        SavedCreatorHeader.Text = T("Creator");
        SavedClearRateHeader.Text = T("ClearRate");
        SavedWorldRecordHeader.Text = T("WorldRecord");
        CemuStatusText.Text = _cemuNodes.Count > 0 ? T("CemuSaveFound") : T("CemuSaveNotFound");
        RefreshCemuButton.Content = T("Refresh");
        OpenCemuFolderButton.Content = T("OpenFolder");
        if (IsFtpSource)
        {
            CemuStatusText.Text = T("WiiUFtpSaveNotFound");
            CemuEmptyTitle.Text = T("WiiUFtpSaveNotFound");
            CemuEmptyMessage.Text = T("WiiUFtpSetupInstructions");
            CemuEmptyPathText.Text = string.IsNullOrWhiteSpace(_settings.WiiUFtp.Host)
                ? T("WiiUFtpNoHost")
                : $"ftp://{_settings.WiiUFtp.Host}:{_settings.WiiUFtp.Port}";
            return;
        }

        CemuEmptyTitle.Text = T("CemuSaveNotFound");
        CemuEmptyMessage.Text = T("CemuSetupInstructions");
        CemuPageCreatorHeader.Text = T("Creator");
        CemuPageClearRateHeader.Text = T("ClearRate");
        CemuPageWorldRecordHeader.Text = T("WorldRecord");
        CemuPagePreviewInfo.Text = T("CoursePreviewHint");
        CemuPageUnderworldButton.Content = GetAreaSwitchText(_selectedCemuPreviewFile);
        CemuPageUnderworldButton.IsVisible = _selectedCemuNode?.Level == null ||
                                             HasUnderworld(_selectedCemuNode.Level, selected => selected.Folder);
        CemuPageHiddenBlocksButton.Content = CemuPagePreviewCanvas.ShowHiddenBlocks
            ? T("HideHiddenBlocks")
            : T("RevealHiddenBlocks");
        CemuReplaceTitle.Text = T("ReplaceWithDownloadedLevel");
        CemuReplaceSearchTextBox.Watermark = T("SearchDownloadedLevels");
        ReplaceCemuLevelButton.Content = T("Replace");

        SettingsTitle.Text = T("Settings");
        SettingsDescriptionText.Text = T("SettingsDescription");
        GeneralSettingsTitle.Text = T("GeneralSettings");
        LanguageLabel.Text = T("Language");
        ReleaseChannelLabel.Text = T("ReleaseChannel");
        foreach (var item in ReleaseChannelComboBox.Items.OfType<ComboBoxItem>())
        {
            item.Content = item.Tag?.ToString() switch
            {
                ReleaseChannel.Stable => T("ReleaseChannelStable"),
                ReleaseChannel.Prerelease => T("ReleaseChannelPrerelease"),
                _ => item.Content
            };
        }

        HideViewerInfoCheckBox.Content = T("HideViewerInfo");
        DownloadSettingsTitle.Text = T("DownloadSettings");
        DebugSettingsTitle.Text = T("DebugMode");
        DebugLevelViewerTitle.Text = T("LevelViewer");
        DebugLevelViewerCheckBox.Content = T("DebugLevelViewer");
        DebugTileRegionsCheckBox.Content = T("DebugTileRegions");
        ShowGridCheckBox.Content = T("ShowGrid");
        UseProxyCheckBox.Content = T("UseProxy");
        ApplyThumbnailPreviewTexts();
        ApplyContributionTexts();
        ApplyAutostartTexts();
        ApplySettingsSearchTexts();
        OpenProxyFileButton.Content = T("OpenProxyFile");
        AdvancedSettingsTitle.Text = T("AdvancedSettings");
        ApiEndpointLabel.Text = T("ApiEndpoint");
        SaveSettingsButton.Content = T("SaveSettings");
        ResetSettingsButton.Content = T("ResetSettings");
        RefreshAllDownloadedDataButton.Content = T("RefreshAllDownloadedData");
        ChangeNotesTitle.Text = T("ChangeNotes");
        ChangeNotesDescriptionText.Text = T("ChangeNotesDescription");
        ShowPrereleaseChangeNotesCheckBox.Content = T("ShowPrereleaseChangeNotes");
        RefreshChangeNotesButton.Content = T("Refresh");
        ApplyChangeNotesFilter();
        CreditsTitle.Text = T("CreditsTitle");
        CreditsDescriptionText.Text = T("CreditsDescription");
        CreditsArchiveText.Text = T("CreditsArchive");
        CreditsDatabaseText.Text = T("CreditsDatabase");
        CreditsNintendoText.Text = T("CreditsNintendo");
        CreditsAboutTitle.Text = T("CreditsAbout");
        HerobrineRoleText.Text = T("ToolCreator");
        SupportTitle.Text = T("SupportTitle");
        SupportDescriptionText.Text = T("SupportDescription");
        SupportNoBenefitsText.Text = T("SupportNoBenefits");
        DonateButtonText.Text = T("Donate");
        FloatingDonateButtonText.Text = T("Donate");
        ToolTip.SetTip(FloatingDonateButton, T("Donate"));
        AutomationProperties.SetName(FloatingDonateButton, T("Donate"));
        AutomationProperties.SetName(DonateButton, T("Donate"));
        DonateOverlay.SetTexts(
            T("SupportTitle"), T("SupportDescription"), T("DonateKofiHint"), T("DonateSponsorsHint"),
            T("SupportNoBenefits"), T("Close"));
        SnoozbusterCreditText.Text = T("CourseViewerCredit");
        LeoMauroCreditText.Text = T("CourseViewerCredit");
        PalmettoCreditText.Text = T("PalmettoCredit");
        NobleD4CreditText.Text = T("NobleD4Credit");
        CreditsContributorsTitle.Text = T("CreditsContributors");
        SpriteRipsTitle.Text = T("SpriteRipsTitle");
        SpriteRipsDescriptionText.Text = T("SpriteRipsDescription");
        SpriteRipsBackgroundsText.Text = string.Format(CultureInfo.InvariantCulture, T("SpriteRipLine"), T("SpriteRipBackgrounds"), "Random Talking Bush");
        SpriteRipsCourseStyleText.Text = string.Format(CultureInfo.InvariantCulture, T("SpriteRipLine"), T("SpriteRipCourseStyles"), "Hiccup, NWPlayer123");
        SpriteRipsGameStyleText.Text = string.Format(CultureInfo.InvariantCulture, T("SpriteRipLine"), T("SpriteRipGameStyles"), "tixchris486");
        SpecialThanksTitle.Text = T("SpecialThanksTitle");
        SpecialThanksText.Text = T("SpecialThanks");
        CreditsFeedbackText.Text = T("CreditsFeedback");
        UpdateApiStatusUi();
        UpdateReleaseStatusUi();
        ApplyViewerInfoVisibility();
    }

    private string T(string key)
    {
        var de = string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
        return de ? GermanText.GetValueOrDefault(key, EnglishText[key]) : EnglishText[key];
    }

    private static void SelectComboBoxItemByTag(ComboBox comboBox, string? tag)
    {
        comboBox.SelectedItem = comboBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase)) ??
            comboBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private void LoadProfiles(string? cemuPath)
    {
        _isLoadingCemuProfiles = true;
        try
        {
            var profiles = _cemuSaveService.LoadProfiles(cemuPath);
            var unchanged = ProfileComboBox.Items.OfType<string>().SequenceEqual(profiles) &&
                            ProfileComboBox.Items.Count == profiles.Count;
            if (unchanged)
            {
                // Same profiles: only fix the selection, so the open list is not rebuilt under the user.
                if (profiles.Contains(_settings.SelectedProfile) && !Equals(ProfileComboBox.SelectedItem, _settings.SelectedProfile))
                {
                    ProfileComboBox.SelectedItem = _settings.SelectedProfile;
                }
            }
            else
            {
                ProfileComboBox.Items.Clear();
                foreach (var directory in profiles)
                {
                    ProfileComboBox.Items.Add(directory);
                    if (directory == _settings.SelectedProfile)
                    {
                        ProfileComboBox.SelectedItem = directory;
                    }
                }
            }

            if (ProfileComboBox.SelectedItem == null)
            {
                ProfileComboBox.SelectedItem = ProfileComboBox.Items.OfType<string>().FirstOrDefault();
            }
        }
        finally
        {
            _isLoadingCemuProfiles = false;
        }
    }

    private void LoadSavedLevels()
    {
        var source = GetSavedSource();
        _allSavedLevels = source switch
        {
            "official" => LoadLevelsFromFolders(Path.Combine(_paths.OfficialCoursesDirectory, "CourseFiles")),
            "cemu" => LoadLevelsFromFolders(GetCemuProfilePath()),
            "backupped" => JsonStore.ToLevelList(LoadLevelFile(_paths.BackuppedFile)),
            _ => JsonStore.ToLevelList(_store.LoadDownloaded())
        };
        _allSavedNodes = source == "downloaded"
            ? LoadDownloadedSavedCourseNodes()
            : _allSavedLevels.Select(ToLevelNode).ToList();

        ResetOfficialButton.IsVisible = source == "official";
        _isSavedMultiSelectMode = false;
        _lastMultiSelectedSavedNode = null;
        SelectAllSavedButton.IsVisible = false;
        ResetSavedSelectedLevelDetails();
        ApplySavedFilter();
        UpdateSavedMultiSelectUi();
        SetStatus($"Loaded {_allSavedLevels.Count} saved course(s).");
    }

    private void RefreshCemuLevels()
    {
        if (IsFtpSource)
        {
            _ = RefreshFtpCoursebotAsync();
            return;
        }

        var cemuDirectory = _cemuSaveService.ResolveCemuDirectory();
        LoadProfiles(cemuDirectory);
        ShowCoursebotFolder(GetCemuProfilePath(cemuDirectory), cemuDirectory);
        SetStatus(_cemuNodes.Count == 0 ? T("CemuSaveNotFound") : $"Loaded {_cemuNodes.Count} CEMU level(s).");
        QueueCemuCourseRepatch();
    }

    private void UpdateCemuTabEmptyState(string? resolvedCemuDirectory)
    {
        var hasLevels = _cemuNodes.Count > 0;
        var profilePath = _coursebotProfilePath;
        OpenCemuFolderButton.IsEnabled = !string.IsNullOrWhiteSpace(profilePath) &&
                                         Directory.Exists(profilePath);
        CemuStatusText.Text = hasLevels ? T("CemuSaveFound") : T("CemuSaveNotFound");
        CemuSlotsPanel.IsVisible = hasLevels;
        CemuSlotsBar.Value = _cemuNodes.Count;
        CemuSlotsText.Text = string.Format(CultureInfo.InvariantCulture, T("CemuSlotsUsed"), _cemuNodes.Count, 120);

        if (hasLevels)
        {
            return;
        }

        if (IsFtpSource)
        {
            CemuStatusText.Text = T("WiiUFtpSaveNotFound");
            CemuEmptyTitle.Text = T("WiiUFtpSaveNotFound");
            CemuEmptyMessage.Text = T("WiiUFtpSetupInstructions");
            CemuEmptyPathText.Text = string.IsNullOrWhiteSpace(_settings.WiiUFtp.Host)
                ? T("WiiUFtpNoHost")
                : $"ftp://{_settings.WiiUFtp.Host}:{_settings.WiiUFtp.Port}";
            return;
        }

        CemuEmptyTitle.Text = T("CemuSaveNotFound");
        CemuEmptyMessage.Text = T("CemuSetupInstructions");
        CemuEmptyPathText.Text = string.IsNullOrWhiteSpace(resolvedCemuDirectory)
            ? T("CemuDetectedPathNotFound")
            : string.Format(CultureInfo.InvariantCulture, T("CemuDetectedPath"), resolvedCemuDirectory);
    }

    private SavedLevelNode ToCemuNode(LevelInfo level)
    {
        return new SavedLevelNode
        {
            DisplayName = string.IsNullOrWhiteSpace(level.Name) ? Path.GetFileName(level.Folder) ?? "CEMU Level" : level.Name,
            Summary = level.Folder,
            ShortInfo = Path.GetFileName(level.Folder) ?? level.Folder,
            SlotText = FormatCemuSlot(level.Folder),
            CreatorText = level.Creator,
            Thumbnail = _thumbnailLoader.LoadMainCourseThumbnail(level.Folder),
            StyleInfo = CourseStyleReader.ReadFromFolder(level.Folder),
            RowMargin = new Thickness(0, 5, 0, 5),
            Level = level
        };
    }

    /// <summary>
    /// Fills the CEMU cards in the background: the creator Mii face from the course file, and for
    /// downloaded courses that aren't in the saved data yet, creator NNID and stats from the API by level id.
    /// </summary>
    private async Task LoadCemuCardDetailsAsync(IReadOnlyList<SavedLevelNode> nodes)
    {
        _cemuDetailsCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _cemuDetailsCts = cts;
        var token = cts.Token;
        try
        {
            foreach (var node in nodes)
            {
                if (node.Level is not { } level)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(level.CreatorMiiData))
                {
                    node.CreatorMiiImage = await _miiImageLoader.LoadAsync(level.CreatorMiiData, token);
                }

                // Url is only set when the level came from saved metadata or the API already.
                if (level.LevelId <= 0 || !string.IsNullOrWhiteSpace(level.Url) || level.Creator == "Nintendo")
                {
                    continue;
                }

                if (!_cemuApiLevelCache.TryGetValue(level.LevelId, out var apiLevel))
                {
                    try
                    {
                        apiLevel = await _apiClient.FindLevelByIdAsync(_settings, level.LevelId, token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        apiLevel = null;
                    }

                    _cemuApiLevelCache[level.LevelId] = apiLevel;
                }

                if (apiLevel == null)
                {
                    continue;
                }

                // Own courses keep the name and Mii from their own file.
                var ownCourse = !CourseHeaderReader.ReadFromFolder(level.Folder).IsDownloaded &&
                                CourseFilePatcher.TryDecodeMiiStoreData(level.CreatorMiiData) != null;
                var ownCreator = level.Creator;
                ApplyApiMetadata(level, apiLevel);
                if (ownCourse)
                {
                    level.Creator = ownCreator;
                }
                else if (!string.IsNullOrWhiteSpace(apiLevel.Creator))
                {
                    node.CreatorText = apiLevel.Creator;
                }

                if (node.CreatorMiiImage == null && !string.IsNullOrWhiteSpace(apiLevel.CreatorMiiData))
                {
                    node.CreatorMiiImage = await _miiImageLoader.LoadAsync(apiLevel.CreatorMiiData, token);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void ApplyApiMetadata(LevelInfo target, LevelInfo source)
    {
        target.Url = source.Url;
        target.Creator = string.IsNullOrWhiteSpace(source.Creator) ? target.Creator : source.Creator;
        target.CreatorMiiData ??= source.CreatorMiiData;
        target.CreatorId = source.CreatorId;
        target.Clears = source.Clears;
        target.Failures = source.Failures;
        target.TotalAttempts = source.TotalAttempts;
        target.ClearRate = source.ClearRate;
        target.UploadTime = source.UploadTime;
        target.WorldRecordMs = source.WorldRecordMs;
        target.WorldRecordHolderNnid = source.WorldRecordHolderNnid;
        target.WorldRecordBestTimePlayerMiiData = source.WorldRecordBestTimePlayerMiiData;
        target.Stars = source.Stars;
        target.Downloads = source.Downloads;
    }

    /// <summary>"course007" becomes "#08" (slots are shown 1-based, like in the game).</summary>
    private static string FormatCemuSlot(string? folder)
    {
        var name = Path.GetFileName(folder ?? "");
        return name.StartsWith("course", StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(name.AsSpan(6), out var index)
            ? $"#{index + 1:00}"
            : "";
    }


    private LevelInfo EnrichCemuLevelWithSavedMetadata(LevelInfo cemuLevel)
    {
        var cemuFolder = cemuLevel.Folder;
        var header = CourseHeaderReader.ReadFromFolder(cemuFolder);
        var savedLevel = FindSavedMetadataForCemuLevel(cemuLevel, header);
        if (savedLevel == null)
        {
            return cemuLevel;
        }

        // The Mii in the course file is the real creator; only fall back to saved metadata when it has none.
        var headerMii = CourseFilePatcher.TryDecodeMiiStoreData(header.CreatorMiiData) != null;
        return new LevelInfo
        {
            Url = savedLevel.Url,
            Name = string.IsNullOrWhiteSpace(savedLevel.Name) ? cemuLevel.Name : savedLevel.Name,
            Creator = headerMii && !header.IsDownloaded ? cemuLevel.Creator : savedLevel.Creator,
            CreatorMiiData = headerMii ? header.CreatorMiiData : savedLevel.CreatorMiiData,
            LevelId = savedLevel.LevelId,
            CreatorId = savedLevel.CreatorId,
            Clears = savedLevel.Clears,
            Failures = savedLevel.Failures,
            TotalAttempts = savedLevel.TotalAttempts,
            ClearRate = savedLevel.ClearRate,
            UploadTime = savedLevel.UploadTime,
            WorldRecordMs = savedLevel.WorldRecordMs,
            WorldRecordHolderNnid = savedLevel.WorldRecordHolderNnid,
            WorldRecordBestTimePlayerMiiData = savedLevel.WorldRecordBestTimePlayerMiiData,
            Stars = savedLevel.Stars,
            Downloads = savedLevel.Downloads,
            Pack = savedLevel.Pack,
            Folder = cemuFolder,
            Thumbnail = _thumbnailLoader.LoadCourseThumbnail(cemuFolder)
        };
    }

    private LevelInfo? FindSavedMetadataForCemuLevel(LevelInfo cemuLevel, CourseHeaderInfo header)
    {
        // Own courses are not flagged as downloaded; they only match a saved course with the same
        // (uploaded) id, never one that merely shares the name ("My Course" and the like).
        if (!header.IsDownloaded && cemuLevel.LevelId <= 0)
        {
            return null;
        }

        var savedLevels = JsonStore.ToLevelList(_store.LoadDownloaded())
            .Concat(JsonStore.ToLevelList(LoadLevelFile(_paths.BackuppedFile)))
            .ToList();

        if (cemuLevel.LevelId > 0)
        {
            var idMatch = savedLevels.FirstOrDefault(level => level.LevelId == cemuLevel.LevelId);
            if (idMatch != null)
            {
                return idMatch;
            }
        }

        if (!header.IsDownloaded)
        {
            return null;
        }

        return savedLevels.FirstOrDefault(level =>
            !string.IsNullOrWhiteSpace(level.Name) &&
            string.Equals(level.Name, cemuLevel.Name, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(header.CreatorMiiName) ||
             string.IsNullOrWhiteSpace(level.Creator) ||
             string.Equals(level.Creator, header.CreatorMiiName, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(level.CreatorMiiData, header.CreatorMiiData, StringComparison.Ordinal)));
    }

    private void AddSearchResult(LevelInfo level)
    {
        MarkDownloadState(level);
        level.IsMultiSelectMode = _isDownloadMultiSelectMode;
        level.IsMultiSelected = false;
        var loadMoreIndex = _searchResults.IndexOf(_loadMoreSearchResultsItem);
        if (loadMoreIndex >= 0)
        {
            _searchResults.Insert(loadMoreIndex, level);
        }
        else
        {
            _searchResults.Add(level);
        }

        _ = LoadSearchResultMiiImagesAsync(level);
        _ = RenderSearchRowCourseStartAsync(level);
        QueueSearchRowThumbnail(level);
    }

    private IEnumerable<LevelInfo> SearchResultLevels => _searchResults.OfType<LevelInfo>();

    private int SearchResultCount => _searchResults.OfType<LevelInfo>().Count();

    private async Task LoadSearchResultMiiImagesAsync(LevelInfo level)
    {
        level.CreatorMiiImage = await _miiImageLoader.LoadAsync(level.CreatorMiiData, CancellationToken.None);
        if (SearchResultsListBox.SelectedItem == level)
        {
            ShowSelectedSearchMiiImages(level);
        }

        level.WorldRecordMiiImage = await _miiImageLoader.LoadAsync(level.WorldRecordBestTimePlayerMiiData, CancellationToken.None);
        if (SearchResultsListBox.SelectedItem == level)
        {
            ShowSelectedSearchMiiImages(level);
        }
    }

    private void ShowSelectedSearchMiiImages(LevelInfo level)
    {
        SelectedCreatorMiiImage.Source = level.CreatorMiiImage;
        SelectedCreatorMiiPanel.IsVisible = level.CreatorMiiImage != null;
        SelectedCreatorRow.IsVisible = level.CreatorMiiImage != null;
        SelectedWorldRecordMiiImage.Source = level.WorldRecordMiiImage;
        SelectedWorldRecordMiiPanel.IsVisible = level.WorldRecordMiiImage != null;
        SelectedWorldRecordRow.IsVisible = level.WorldRecordMiiImage != null;
    }

    private void ShowSelectedProfileMiiImages(LevelInfo level)
    {
        ProfileSelectedCreatorMiiImage.Source = level.CreatorMiiImage;
        ProfileSelectedCreatorRow.IsVisible = level.CreatorMiiImage != null;
        ProfileSelectedWorldRecordMiiImage.Source = level.WorldRecordMiiImage;
        ProfileSelectedWorldRecordRow.IsVisible = level.WorldRecordMiiImage != null;
    }

    private async Task LoadCreditImagesAsync(CancellationToken cancellationToken)
    {
        await LoadCreditImageAsync(HerobrineAvatarImage, "https://github.com/HerobrineTV.png?size=128", cancellationToken);
        await LoadCreditImageAsync(SnoozbusterAvatarImage, "https://github.com/snoozbuster.png?size=128", cancellationToken);
        await LoadCreditImageAsync(LeoMauroAvatarImage, "https://github.com/leomaurodesenv.png?size=128", cancellationToken);
        await LoadCreditImageAsync(PalmettoAvatarImage, "https://github.com/ThePalmetto.png?size=128", cancellationToken);
        await LoadCreditImageAsync(NobleD4AvatarImage, "https://github.com/NobleD4.png?size=128", cancellationToken);
    }

    private async Task LoadCreditImageAsync(Image image, string url, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await _statusHttpClient.GetByteArrayAsync(url, cancellationToken);
            using var stream = new MemoryStream(bytes);
            var bitmap = new Bitmap(stream);
            await Dispatcher.UIThread.InvokeAsync(() => image.Source = bitmap);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
        }
    }

    private void AddProfileLevel(LevelInfo level)
    {
        MarkDownloadState(level);
        _profileLevels.Add(level);
        _ = LoadProfileLevelMiiImagesAsync(level);
    }

    private async Task LoadProfileLevelMiiImagesAsync(LevelInfo level)
    {
        level.CreatorMiiImage = await _miiImageLoader.LoadAsync(level.CreatorMiiData, CancellationToken.None);
        if (string.Equals(level.Creator, _currentProfileUserName, StringComparison.OrdinalIgnoreCase) ||
            ProfileHeaderMiiImage.Source == null)
        {
            ProfileHeaderMiiImage.Source = level.CreatorMiiImage;
        }

        level.WorldRecordMiiImage = await _miiImageLoader.LoadAsync(level.WorldRecordBestTimePlayerMiiData, CancellationToken.None);
        if (ProfileLevelsListBox.SelectedItem == level)
        {
            ShowSelectedProfileMiiImages(level);
        }
    }

    private void MarkDownloadState(LevelInfo level)
    {
        var state = GetDownloadState(level.LevelId);
        if (IsLevelDownloaded(level))
        {
            state.IsDownloaded = true;
            state.IsDownloading = false;
            state.ProgressText = "";
        }

        ApplyDownloadState(level);
        if (level.IsDownloaded)
        {
            LoadDownloadedThumbnail(level);
        }
    }

    private void LoadDownloadedThumbnail(LevelInfo level)
    {
        if (level.Thumbnail != null)
        {
            return;
        }

        var folder = ResolveDownloadedCourseFolder(level);
        if (folder == null)
        {
            return;
        }

        level.Folder = folder;
        level.Thumbnail = _thumbnailLoader.LoadCourseThumbnail(folder);
    }

    private bool CanStartDownload(LevelInfo level)
    {
        var state = GetDownloadState(level.LevelId);
        if (state.IsDownloading)
        {
            ApplyDownloadState(level);
            return false;
        }

        if (state.IsDownloaded || IsLevelDownloaded(level))
        {
            state.IsDownloaded = true;
            ApplyDownloadState(level);
            LoadDownloadedThumbnail(level);
            return false;
        }

        return true;
    }

    private DownloadState GetDownloadState(long levelId)
    {
        if (!_downloadStates.TryGetValue(levelId, out var state))
        {
            state = new DownloadState();
            _downloadStates[levelId] = state;
        }

        return state;
    }

    private void ApplyDownloadState(LevelInfo level)
    {
        var state = GetDownloadState(level.LevelId);
        level.IsDownloading = state.IsDownloading;
        level.IsDownloaded = state.IsDownloaded;
        level.DownloadProgressText = state.ProgressText;
    }

    private void ApplyDownloadStateToSearchResults(long levelId)
    {
        foreach (var result in SearchResultLevels.Where(result => result.LevelId == levelId))
        {
            ApplyDownloadState(result);
        }

        foreach (var result in _profileLevels.Concat(_profileWorldRecordLevels).Where(result => result.LevelId == levelId))
        {
            ApplyDownloadState(result);
        }
    }

    private bool IsLevelDownloaded(LevelInfo level)
    {
        if (Directory.Exists(Path.Combine(_paths.DownloadCacheDirectory, level.LevelId.ToString())))
        {
            return true;
        }

        var packs = _store.LoadLevelPacks();
        return packs.Values.Any(packFolder =>
        {
            var packRoot = Path.Combine(_paths.LevelPacksDirectory, packFolder);
            return Directory.Exists(packRoot) &&
                   Directory.EnumerateDirectories(packRoot).Any(directory => TryReadLevelIdFromFolder(directory) == level.LevelId);
        });
    }

    private Dictionary<string, LevelInfo> LoadLevelFile(string path)
    {
        return File.Exists(path)
            ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, LevelInfo>>(File.ReadAllText(path), JsonStore.JsonOptions) ?? []
            : [];
    }

    private void SaveRefreshedSavedLevel(LevelInfo oldLevel, LevelInfo freshLevel)
    {
        var source = GetSavedSource();
        if (source == "backupped")
        {
            var levels = LoadLevelFile(_paths.BackuppedFile);
            levels[FindLevelKey(levels, oldLevel)] = freshLevel;
            File.WriteAllText(_paths.BackuppedFile, JsonSerializer.Serialize(levels, JsonStore.JsonOptions));
            return;
        }

        var downloaded = _store.LoadDownloaded();
        var key = FindLevelKey(downloaded, oldLevel);
        if (source == "packs" && !string.IsNullOrWhiteSpace(freshLevel.Pack))
        {
            key = string.IsNullOrWhiteSpace(key)
                ? $"{freshLevel.LevelId}_{freshLevel.Pack}"
                : key;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            key = freshLevel.LevelId.ToString();
        }

        downloaded[key] = freshLevel;
        _store.SaveDownloaded(downloaded);
    }

    private bool CanRefreshSavedMetadata()
    {
        return GetSavedSource() is "downloaded" or "backupped";
    }

    private static string FindLevelKey(Dictionary<string, LevelInfo> levels, LevelInfo level)
    {
        var folder = string.IsNullOrWhiteSpace(level.Folder) ? null : Path.GetFullPath(level.Folder);
        var match = levels.FirstOrDefault(item =>
            item.Value.LevelId == level.LevelId &&
            (string.IsNullOrWhiteSpace(level.Pack) ||
             string.Equals(item.Value.Pack, level.Pack, StringComparison.OrdinalIgnoreCase)));

        if (!string.IsNullOrWhiteSpace(match.Key))
        {
            return match.Key;
        }

        if (folder != null)
        {
            match = levels.FirstOrDefault(item =>
                !string.IsNullOrWhiteSpace(item.Value.Folder) &&
                string.Equals(Path.GetFullPath(item.Value.Folder), folder, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(match.Key))
            {
                return match.Key;
            }
        }

        return level.LevelId.ToString();
    }

    private IReadOnlyList<LevelInfo> LoadLevelsFromFolders(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return [];
        }

        return Directory.EnumerateDirectories(root)
            .Select(directory => new LevelInfo
            {
                LevelId = long.TryParse(Path.GetFileName(directory), out var id) ? id : 0,
                Name = Path.GetFileName(directory) ?? directory,
                Creator = "Local",
                Folder = directory
            })
            .ToList();
    }

    private IReadOnlyList<SavedLevelNode> LoadLevelsFromLevelPacks()
    {
        var packs = _store.LoadLevelPacks();
        var downloadedLevels = _store.LoadDownloaded();
        var downloadedByFolder = downloadedLevels
            .Values
            .Where(level => !string.IsNullOrWhiteSpace(level.Folder))
            .ToDictionary(level => Path.GetFullPath(level.Folder), StringComparer.OrdinalIgnoreCase);
        var nodes = new List<SavedLevelNode>();
        foreach (var (packName, packFolder) in packs)
        {
            var root = Path.Combine(_paths.LevelPacksDirectory, packFolder);
            var children = new ObservableCollection<SavedLevelNode>();
            if (!Directory.Exists(root))
            {
                nodes.Add(new SavedLevelNode
                {
                    DisplayName = packName,
                    Summary = "0 courses",
                    ShortInfo = "0 courses",
                    IsFolder = true,
                    RowMargin = new Thickness(-18, 5, 0, 5),
                    PackName = packName,
                    PackFolder = packFolder,
                    Children = children
                });
                continue;
            }

            foreach (var directory in Directory.EnumerateDirectories(root).OrderBy(Path.GetFileName))
            {
                var fullPath = Path.GetFullPath(directory);
                var levelId = TryReadLevelIdFromFolder(directory);
                if (!downloadedByFolder.TryGetValue(fullPath, out var level))
                {
                    level = FindDownloadedPackLevel(downloadedLevels, levelId, packName) ?? new LevelInfo
                    {
                        LevelId = levelId,
                        Name = GetDisplayNameFromCourseFolder(directory),
                        Creator = "Local",
                        Pack = packName,
                        Folder = directory
                    };
                }

                level.Pack = packName;
                level.Folder = directory;
                children.Add(ToLevelNode(level));
            }

            nodes.Add(new SavedLevelNode
            {
                DisplayName = packName,
                Summary = $"{children.Count} course(s)",
                ShortInfo = $"{children.Count} course(s)",
                IsFolder = true,
                RowMargin = new Thickness(-18, 5, 0, 5),
                PackName = packName,
                PackFolder = packFolder,
                Children = children
            });
        }

        return nodes.OrderBy(node => node.DisplayName).ToList();
    }

    private static LevelInfo? FindDownloadedPackLevel(
        Dictionary<string, LevelInfo> downloadedLevels,
        long levelId,
        string packName)
    {
        if (downloadedLevels.TryGetValue($"{levelId}_{packName}", out var exact))
        {
            return exact;
        }

        return downloadedLevels.Values.FirstOrDefault(level =>
            level.LevelId == levelId &&
            string.Equals(level.Pack, packName, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<SavedLevelNode> LoadDownloadedSavedCourseNodes()
    {
        var standaloneLevels = JsonStore.ToLevelList(_store.LoadDownloaded())
            .Where(level => string.IsNullOrWhiteSpace(level.Pack))
            .Select(ToLevelNode);

        return standaloneLevels
            .Concat(LoadLevelBackupsNode())
            .Concat(LoadLevelsFromLevelPacks())
            .OrderBy(node => node.IsFolder ? 0 : 1)
            .ThenBy(node => node.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private IReadOnlyList<SavedLevelNode> LoadLevelBackupsNode()
    {
        var root = Path.Combine(_paths.BackuppedDirectory, LevelBackupsFolderName);
        var children = new ObservableCollection<SavedLevelNode>();
        if (Directory.Exists(root))
        {
            foreach (var directory in Directory.EnumerateDirectories(root).OrderBy(Path.GetFileName))
            {
                var level = new LevelInfo
                {
                    LevelId = TryReadLevelIdFromFolder(directory),
                    Name = GetDisplayNameFromCourseFolder(directory),
                    Creator = "Backup",
                    Folder = directory
                };
                children.Add(new SavedLevelNode
                {
                    DisplayName = level.Name,
                    Summary = level.Summary,
                    ShortInfo = BuildSavedLevelShortInfo(level),
                    Thumbnail = _thumbnailLoader.LoadCourseThumbnail(directory),
                    StyleInfo = CourseStyleReader.ReadFromFolder(directory),
                    RowMargin = new Thickness(0, 5, 0, 5),
                    Level = level
                });
            }
        }

        if (children.Count == 0)
        {
            return [];
        }

        return
        [
            new SavedLevelNode
            {
                DisplayName = LevelBackupsFolderName,
                Summary = $"{children.Count} backup(s)",
                ShortInfo = $"{children.Count} backup(s)",
                IsFolder = true,
                IsProtectedFolder = true,
                RowMargin = new Thickness(-18, 5, 0, 5),
                Children = children
            }
        ];
    }

    /// <summary>Shows the whole-course thumbnail and a short summary for the selected saved course.</summary>
    private void LoadCoursePreview(LevelInfo level, string courseFileName)
    {
        var folder = ResolveCourseFolder(level);
        var thumbnail = _thumbnailLoader.LoadEntireCourseThumbnail(folder);
        ShowThumbnailUpscaled(SavedLongThumbnail, thumbnail, thumbnail == null ? null : ReadThumbnailFile(folder, "thumbnail0.tnl"));
        SavedLongThumbnailEmpty.IsVisible = thumbnail == null;
        try
        {
            var courseData = Path.Combine(folder, courseFileName);
            if (!File.Exists(courseData))
            {
                CoursePreviewInfo.Text = $"No {courseFileName} found for this entry.";
                return;
            }

            var preview = _courseParser.Read(courseData);
            CoursePreviewInfo.Text = HasUnderworld(level, ResolveCourseFolder)
                ? $"{preview.Summary} · Overworld + Underworld"
                : preview.Summary;
        }
        catch (Exception ex)
        {
            CoursePreviewInfo.Text = $"Preview could not be loaded: {ex.Message}";
        }
    }
    private string ResolveCourseFolder(LevelInfo level)
    {
        if (!string.IsNullOrWhiteSpace(level.Folder) && Directory.Exists(level.Folder))
        {
            return level.Folder;
        }

        var packs = _store.LoadLevelPacks();
        if (!string.IsNullOrWhiteSpace(level.Pack))
        {
            var packFolder = packs.GetValueOrDefault(level.Pack, level.Pack);
            var packRoot = Path.Combine(_paths.LevelPacksDirectory, packFolder);
            var matchingFolder = Directory.Exists(packRoot)
                ? Directory.EnumerateDirectories(packRoot)
                    .FirstOrDefault(directory => TryReadLevelIdFromFolder(directory) == level.LevelId)
                : null;
            return matchingFolder ?? Path.Combine(packRoot, level.LevelId.ToString());
        }

        return Path.Combine(_paths.DownloadCacheDirectory, level.LevelId.ToString());
    }

    private string? ResolveDownloadedCourseFolder(LevelInfo level)
    {
        if (!string.IsNullOrWhiteSpace(level.Folder) && Directory.Exists(level.Folder))
        {
            return level.Folder;
        }

        var cacheFolder = Path.Combine(_paths.DownloadCacheDirectory, level.LevelId.ToString());
        if (Directory.Exists(cacheFolder))
        {
            return cacheFolder;
        }

        var downloadedMatch = _store.LoadDownloaded()
            .Values
            .FirstOrDefault(saved => saved.LevelId == level.LevelId &&
                                     !string.IsNullOrWhiteSpace(saved.Folder) &&
                                     Directory.Exists(saved.Folder));
        if (downloadedMatch != null)
        {
            return downloadedMatch.Folder;
        }

        var packs = _store.LoadLevelPacks();
        foreach (var packFolder in packs.Values)
        {
            var packRoot = Path.Combine(_paths.LevelPacksDirectory, packFolder);
            if (!Directory.Exists(packRoot))
            {
                continue;
            }

            var matchingFolder = Directory.EnumerateDirectories(packRoot)
                .FirstOrDefault(directory => TryReadLevelIdFromFolder(directory) == level.LevelId);
            if (matchingFolder != null)
            {
                return matchingFolder;
            }
        }

        return null;
    }

    private bool HasUnderworld(LevelInfo level, Func<LevelInfo, string?> resolveFolder)
    {
        var folder = resolveFolder(level);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return false;
        }

        var underworldFile = Path.Combine(folder, "course_data_sub.cdt");
        if (!File.Exists(underworldFile))
        {
            return false;
        }

        try
        {
            var preview = _courseParser.Read(underworldFile);
            return preview.ObjectCount > 0;
        }
        catch
        {
            return false;
        }
    }

    private void ShowInlineCoursePreview(LevelInfo level, CoursePreviewControl previewControl, Control panel)
    {
        var folder = ResolveDownloadedCourseFolder(level);
        if (folder == null)
        {
            panel.IsVisible = false;
            return;
        }

        var courseData = Path.Combine(folder, "course_data.cdt");
        if (!File.Exists(courseData))
        {
            panel.IsVisible = false;
            return;
        }

        try
        {
            previewControl.Course = _courseParser.Read(courseData);
            panel.IsVisible = true;
        }
        catch (Exception ex)
        {
            previewControl.Course = null;
            panel.IsVisible = false;
            ReportError($"Preview could not be loaded: {ex.Message}", ex);
        }
    }

    private void OpenLargeLevelViewer(LevelInfo level, bool returnToProfilePage)
    {
        var folder = ResolveDownloadedCourseFolder(level);
        if (folder == null)
        {
            SetStatus("Download the level first to open the viewer.");
            return;
        }

        _largeViewerLevel = level;
        _largeViewerFile = "course_data.cdt";
        _returnToProfilePageFromViewer = returnToProfilePage;
        MainTabs.IsVisible = false;
        ProfilePage.IsVisible = false;
        LevelViewerPage.IsVisible = true;
        LevelViewerTitle.Text = $"{level.Name} | {level.DisplayCode} | DL {level.DownloadsText}";
        LevelViewerCanvas.ShowHiddenBlocks = false;
        LevelViewerHiddenBlocksButton.Content = T("RevealHiddenBlocks");
        UpdateLargeViewerAreaButtons(level);
        LoadLargeLevelViewer(level, _largeViewerFile);
    }

    private void LoadLargeLevelViewer(LevelInfo level, string courseFileName)
    {
        var folder = ResolveDownloadedCourseFolder(level);
        var courseData = folder == null ? "" : Path.Combine(folder, courseFileName);
        if (string.IsNullOrWhiteSpace(courseData) || !File.Exists(courseData))
        {
            LevelViewerCanvas.Course = null;
            LevelViewerInfo.Text = $"No {courseFileName} found for this entry.";
            return;
        }

        try
        {
            var preview = _courseParser.Read(courseData);
            LevelViewerCanvas.Course = preview;
            var areaName = courseFileName == "course_data_sub.cdt" ? T("Underworld") : T("Overworld");
            LevelViewerInfo.Text = $"{areaName} - {preview.Summary}";
            LevelViewerUnderworldButton.Content = GetAreaSwitchText(courseFileName);
            Dispatcher.UIThread.Post(() =>
            {
                var maxY = Math.Max(0, LevelViewerScrollViewer.Extent.Height - LevelViewerScrollViewer.Viewport.Height);
                LevelViewerScrollViewer.Offset = new Vector(0, maxY);
            }, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            LevelViewerCanvas.Course = null;
            LevelViewerInfo.Text = $"Preview could not be loaded: {ex.Message}";
        }
    }

    private void ShowSavedLevelDetails(LevelInfo level)
    {
        ShowSavedSelectedLevelContainer();
        SavedLevelDetailsPanel.IsVisible = true;
        SavedLevelTitle.Text = string.IsNullOrWhiteSpace(level.Name) ? level.LevelId.ToString() : level.Name;
        var styleInfo = CourseStyleReader.ReadFromFolder(ResolveCourseFolder(level));
        SavedLevelStyleBadges.StyleInfo = styleInfo;
        SavedLevelStyleText.Text = styleInfo.IsKnown
            ? $"{CourseStyleNames.GameStyleName(styleInfo.GameStyle)} · {CourseStyleNames.ThemeName(styleInfo.Theme)}"
            : "";
        SavedLevelCodeText.Text = level.LevelId > 0 ? $"{level.DisplayCode} ({level.LevelId})" : "";
        SavedLevelStyleRow.IsVisible = styleInfo.IsKnown || level.LevelId > 0;
        SavedLevelCreatorText.Text = string.IsNullOrWhiteSpace(level.Creator) ? "Local" : level.Creator;
        SavedLevelClearRateText.Text = level.ClearRateText;
        SavedLevelWorldRecordText.Text = level.WorldRecordMs > 0
            ? $"{FormatTime(level.WorldRecordMs)} by {level.WorldRecordHolderNnid}"
            : "n/a";
        SetSavedStats(level);
        CreatorMiiImage.Source = null;
        CreatorMiiBorder.IsVisible = false;
        WorldRecordMiiImage.Source = null;
        WorldRecordMiiBorder.IsVisible = false;
    }

    /// <summary>
    /// After the Coursebot list was reloaded (refresh, Wii U download finished, Cemu re-patch): a course page that is
    /// open stays open when its course is still there; otherwise it closes and the tabs come back.
    /// </summary>
    private void KeepOrResetCemuLevelPage()
    {
        var openFolder = CemuLevelPage.IsVisible ? _selectedCemuNode?.Level?.Folder : null;
        var match = string.IsNullOrWhiteSpace(openFolder)
            ? null
            : _cemuNodes.FirstOrDefault(node => node.Level != null &&
                                                string.Equals(node.Level.Folder, openFolder, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            _selectedCemuNode = match;
            return;
        }

        ResetCemuSelectedLevelDetails();
    }

    private void ResetCemuSelectedLevelDetails()
    {
        _selectedCemuNode = null;
        _selectedCemuReplacementLevel = null;
        if (CemuLevelPage.IsVisible && !ProfilePage.IsVisible && !LevelViewerPage.IsVisible)
        {
            // Hiding the course page without bringing the tabs back left an empty window (only the background).
            MainTabs.IsVisible = true;
        }

        CemuLevelPage.IsVisible = false;
        CemuPagePreviewCanvas.Course = null;
        CemuReplaceResultsListBox.SelectedItem = null;
        _cemuReplaceResults.Clear();
        UpdateReplaceCemuLevelButtonState();
    }

    private void OpenCemuLevelPage(LevelInfo level)
    {
        MainTabs.IsVisible = false;
        CemuLevelPage.IsVisible = true;
        CemuPageTitle.Text = level.LevelId > 0 ? $"{level.Name} | {level.DisplayCode}" : level.Name;
        CemuPageCreatorText.Text = string.IsNullOrWhiteSpace(level.Creator) ? "CEMU" : level.Creator;
        CemuPageClearRateText.Text = level.TotalAttempts > 0
            ? $"{level.ClearRate * 100:0.##}% ({level.Clears}/{level.TotalAttempts})"
            : "n/a";
        CemuPageWorldRecordText.Text = level.WorldRecordMs > 0
            ? $"{FormatTime(level.WorldRecordMs)} by {FormatName(level.WorldRecordHolderNnid)}"
            : "n/a";
        CemuPageStarsText.Text = $"★ Stars: {level.StarsText}";
        CemuPageDownloadsText.Text = $"DL Downloads: {level.DownloadsText}";
        CemuPageTotalRunsText.Text = $"▶ Total Runs: {level.TotalAttemptsText}";
        CemuPageClearsText.Text = $"✓ Clears: {level.ClearsText}";
        CemuPageFolderText.Text = Path.GetFileName(level.Folder) ?? level.Folder;
        CemuLevelHeaderThumbnail.Source = _thumbnailLoader.LoadCourseThumbnail(level.Folder);
        CemuCreatorMiiImage.Source = null;
        CemuCreatorMiiBorder.IsVisible = false;
        CemuWorldRecordMiiImage.Source = null;
        CemuWorldRecordMiiBorder.IsVisible = false;
        _ = LoadCemuLevelMiiImagesAsync(level);

        CemuPagePreviewCanvas.ShowHiddenBlocks = false;
        CemuPageHiddenBlocksButton.Content = T("RevealHiddenBlocks");
        _selectedCemuPreviewFile = "course_data.cdt";
        UpdateCemuPageAreaButtons(level);
        LoadCemuPagePreview(level, _selectedCemuPreviewFile);
        UpdateReplaceCemuLevelButtonState();
    }

    private async Task LoadCemuLevelMiiImagesAsync(LevelInfo level)
    {
        var creator = await _miiImageLoader.LoadAsync(level.CreatorMiiData, CancellationToken.None);
        if (_selectedCemuNode?.Level != level)
        {
            return;
        }

        level.CreatorMiiImage = creator;
        CemuCreatorMiiImage.Source = creator;
        CemuCreatorMiiBorder.IsVisible = creator != null;

        var worldRecord = await _miiImageLoader.LoadAsync(level.WorldRecordBestTimePlayerMiiData, CancellationToken.None);
        if (_selectedCemuNode?.Level != level)
        {
            return;
        }

        level.WorldRecordMiiImage = worldRecord;
        CemuWorldRecordMiiImage.Source = worldRecord;
        CemuWorldRecordMiiBorder.IsVisible = worldRecord != null;
    }

    private void LoadCemuPagePreview(LevelInfo level, string courseFileName)
    {
        try
        {
            var courseData = Path.Combine(level.Folder, courseFileName);
            if (!File.Exists(courseData))
            {
                CemuPagePreviewCanvas.Course = null;
                CemuPagePreviewInfo.Text = $"No {courseFileName} found for this entry.";
                return;
            }

            var preview = _courseParser.Read(courseData);
            CemuPagePreviewCanvas.Course = preview;
            var areaName = courseFileName == "course_data_sub.cdt" ? T("Underworld") : T("Overworld");
            CemuPagePreviewInfo.Text = $"{areaName} - {preview.Summary}";
            CemuPageUnderworldButton.Content = GetAreaSwitchText(courseFileName);
            Dispatcher.UIThread.Post(() =>
            {
                var maxY = Math.Max(0, CemuPagePreviewScrollViewer.Extent.Height - CemuPagePreviewScrollViewer.Viewport.Height);
                CemuPagePreviewScrollViewer.Offset = new Vector(0, maxY);
            }, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            CemuPagePreviewCanvas.Course = null;
            CemuPagePreviewInfo.Text = $"Preview could not be loaded: {ex.Message}";
        }
    }

    private void LoadCemuReplaceResults(string filter)
    {
        var levels = JsonStore.ToLevelList(_store.LoadDownloaded())
            .Where(level => string.IsNullOrWhiteSpace(level.Pack))
            .Concat(LoadLevelPackReplacementLevels())
            .Where(level => MatchesFilter(level, filter))
            .OrderBy(level => level.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _cemuReplaceResults.Clear();
        foreach (var level in levels)
        {
            LoadDownloadedThumbnail(level);
            _cemuReplaceResults.Add(level);
        }
    }

    private IEnumerable<LevelInfo> LoadLevelPackReplacementLevels()
    {
        var packs = _store.LoadLevelPacks();
        foreach (var level in _store.LoadDownloaded().Values.Where(level => !string.IsNullOrWhiteSpace(level.Pack)))
        {
            level.Folder = ResolveCourseFolder(level);
            if (Directory.Exists(level.Folder))
            {
                yield return level;
            }
        }

        foreach (var (packName, packFolder) in packs)
        {
            var packRoot = Path.Combine(_paths.LevelPacksDirectory, packFolder);
            if (!Directory.Exists(packRoot))
            {
                continue;
            }

            foreach (var directory in Directory.EnumerateDirectories(packRoot))
            {
                if (!File.Exists(Path.Combine(directory, "course_data.cdt")))
                {
                    continue;
                }

                var levelId = TryReadLevelIdFromFolder(directory);
                if (_store.LoadDownloaded().Values.Any(level =>
                        level.LevelId == levelId &&
                        string.Equals(level.Pack, packName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                yield return new LevelInfo
                {
                    LevelId = levelId,
                    Name = GetDisplayNameFromCourseFolder(directory),
                    Creator = "Local",
                    Pack = packName,
                    Folder = directory
                };
            }
        }
    }

    private void UpdateReplaceCemuLevelButtonState()
    {
        ReplaceCemuLevelButton.IsEnabled = _selectedCemuNode?.Level != null && _selectedCemuReplacementLevel != null;
    }

    private async Task LoadSavedLevelMiiImagesAsync(LevelInfo level)
    {
        var creator = await _miiImageLoader.LoadAsync(level.CreatorMiiData, CancellationToken.None);
        if (_selectedPreviewLevel != level)
        {
            return;
        }

        CreatorMiiImage.Source = creator;
        CreatorMiiBorder.IsVisible = creator != null;
        level.CreatorMiiImage = creator;

        var worldRecord = await _miiImageLoader.LoadAsync(level.WorldRecordBestTimePlayerMiiData, CancellationToken.None);
        if (_selectedPreviewLevel != level)
        {
            return;
        }

        WorldRecordMiiImage.Source = worldRecord;
        WorldRecordMiiBorder.IsVisible = worldRecord != null;
        level.WorldRecordMiiImage = worldRecord;
    }

    private void ApplySavedFilter()
    {
        var filter = SavedSearchTextBox.Text?.Trim() ?? "";
        var styleFilter = SavedStyleFilterBar;
        _savedNodes.Clear();
        foreach (var node in FilterSavedNodes(_allSavedNodes, filter, styleFilter.Matches, styleFilter.IsActive))
        {
            _savedNodes.Add(node);
        }

        foreach (var node in EnumerateSavedNodes(_savedNodes))
        {
            node.IsMultiSelectMode = _isSavedMultiSelectMode;
        }

        UpdateSavedCountUi(filter.Length > 0 || styleFilter.IsActive);
        UpdateSavedMultiSelectUi();
    }

    private void UpdateSavedCountUi(bool isFiltered)
    {
        var total = EnumerateSelectableSavedNodes(_allSavedNodes).Count();
        var visible = EnumerateSelectableSavedNodes(_savedNodes).Count();
        SavedCountText.Text = isFiltered
            ? string.Format(CultureInfo.InvariantCulture, T("SavedCountFiltered"), visible, total)
            : string.Format(CultureInfo.InvariantCulture, T("SavedCount"), total);
        SavedEmptyText.Text = isFiltered ? T("NoSavedCoursesMatch") : T("NoSavedCourses");
        SavedEmptyText.IsVisible = _savedNodes.Count == 0;
    }

    private static IEnumerable<SavedLevelNode> FilterSavedNodes(
        IEnumerable<SavedLevelNode> nodes,
        string filter,
        Func<CourseStyleInfo, bool> matchesStyle,
        bool styleFilterActive)
    {
        foreach (var node in nodes)
        {
            if (node.Level != null)
            {
                if (MatchesFilter(node.Level, filter) && matchesStyle(node.StyleInfo))
                {
                    yield return node;
                }

                continue;
            }

            var children = new ObservableCollection<SavedLevelNode>(
                FilterSavedNodes(node.Children, filter, matchesStyle, styleFilterActive));
            if ((string.IsNullOrWhiteSpace(filter) && !styleFilterActive) ||
                (!styleFilterActive && node.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
                children.Count > 0)
            {
                yield return new SavedLevelNode
                {
                    DisplayName = node.DisplayName,
                    Summary = $"{children.Count} course(s)",
                    ShortInfo = $"{children.Count} course(s)",
                    IsFolder = node.IsFolder,
                    IsProtectedFolder = node.IsProtectedFolder,
                    StatsHidden = node.StatsHidden,
                    PackName = node.PackName,
                    PackFolder = node.PackFolder,
                    Children = children
                };
            }
        }
    }

    private static bool MatchesFilter(LevelInfo level, string filter)
    {
        return string.IsNullOrWhiteSpace(filter) ||
               level.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               level.Creator.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               level.LevelId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrWhiteSpace(level.Pack) && level.Pack.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    private SavedLevelNode ToLevelNode(LevelInfo level)
    {
        var folder = ResolveCourseFolder(level);
        return new SavedLevelNode
        {
            DisplayName = string.IsNullOrWhiteSpace(level.Name) ? level.LevelId.ToString() : level.Name,
            Summary = level.Summary,
            ShortInfo = BuildSavedLevelShortInfo(level),
            Thumbnail = _thumbnailLoader.LoadCourseThumbnail(folder),
            StyleInfo = CourseStyleReader.ReadFromFolder(folder),
            RowMargin = string.IsNullOrWhiteSpace(level.Pack)
                ? new Thickness(-28, 5, 0, 5)
                : new Thickness(0, 5, 0, 5),
            Level = level
        };
    }

    private string BuildSavedLevelShortInfo(LevelInfo level)
    {
        var creator = string.IsNullOrWhiteSpace(level.Creator) ? "Creator: n/a" : $"Creator: {level.Creator}";
        var worldRecord = level.WorldRecordMs > 0
            ? $"WR: {FormatTime(level.WorldRecordMs)}"
            : "WR: n/a";
        return $"{creator} | {worldRecord}";
    }

    private static bool IsSameSavedLevel(LevelInfo? first, LevelInfo? second)
    {
        return first != null &&
               second != null &&
               first.LevelId == second.LevelId &&
               string.Equals(first.Pack ?? "", second.Pack ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private static long TryReadLevelIdFromFolder(string directory)
    {
        var name = Path.GetFileName(directory) ?? "";
        if (long.TryParse(name, out var directId))
        {
            return directId;
        }

        var suffix = name.Split('_').LastOrDefault();
        return long.TryParse(suffix, out var suffixId) ? suffixId : 0;
    }

    private static string GetDisplayNameFromCourseFolder(string directory)
    {
        var name = Path.GetFileName(directory) ?? directory;
        var suffix = name.LastIndexOf('_');
        return suffix > 0 && long.TryParse(name[(suffix + 1)..], out _)
            ? name[..suffix].Replace('_', ' ')
            : name.Replace('_', ' ');
    }

    private string GetSelectedSavedRoot()
    {
        return GetSavedSource() switch
        {
            "official" => Path.Combine(_paths.OfficialCoursesDirectory, "CourseFiles"),
            "packs" => _paths.LevelPacksDirectory,
            "cemu" => GetCemuProfilePath(),
            "backupped" => _paths.BackuppedDirectory,
            _ => _paths.DownloadCacheDirectory
        };
    }

    private string GetSavedSource()
    {
        return (SavedSourceComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "downloaded";
    }

    private string GetCemuProfilePath(string? cemuDirectory = null)
    {
        var profile = ProfileComboBox.SelectedItem?.ToString() ?? _settings.SelectedProfile;
        return _cemuSaveService.GetProfilePath(cemuDirectory ?? _cemuSaveService.ResolveCemuDirectory(), profile);
    }

    private string? GetPackFolderIfEnabled()
    {
        if (DownloadToPackCheckBox.IsChecked != true)
        {
            return null;
        }

        var packName = string.IsNullOrWhiteSpace(PackNameTextBox.Text) ? "Default Pack" : PackNameTextBox.Text.Trim();
        if (string.Equals(packName, LevelBackupsFolderName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{LevelBackupsFolderName} is reserved for CEMU backups.");
        }

        var packs = _store.LoadLevelPacks();
        if (!packs.TryGetValue(packName, out var folder))
        {
            folder = SanitizeFolderName(packName);
            packs[packName] = folder;
            _store.SaveLevelPacks(packs);
            RefreshPackNameSuggestions();
        }

        Directory.CreateDirectory(Path.Combine(_paths.LevelPacksDirectory, folder));
        return folder;
    }

    private async Task RunSafeAsync(Func<CancellationToken, Task> action)
    {
        try
        {
            _workCts?.Cancel();
            _workCts = new CancellationTokenSource();
            await action(_workCts.Token);
        }
        catch (OperationCanceledException ex)
        {
            SetStatus(ex.Message);
            DownloadStatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ReportError(ex.Message, ex);
            DownloadStatusText.Text = ex.Message;
        }
    }

    private void SetBusy(string message)
    {
        SetStatus(message);
        DownloadStatusText.Text = message;
    }

    private void ApplyViewerInfoVisibility()
    {
        CoursePreviewInfo.IsVisible = !_settings.HideViewerInfo;
        LevelViewerInfo.IsVisible = !_settings.HideViewerInfo;
    }

    private void ApplyDebugSettings()
    {
        var debugLevelViewer = _settings.Debug.LevelViewer;
        var debugTileRegions = _settings.Debug.TileRegions;
        var showGrid = _settings.Debug.ShowGrid;
        SearchSelectedPreviewCanvas.DebugLevelViewer = debugLevelViewer;
        SearchSelectedPreviewCanvas.DebugTileRegions = debugTileRegions;
        SearchSelectedPreviewCanvas.ShowGrid = showGrid;
        CourseViewerOverlay.SetDebugOptions(debugLevelViewer, debugTileRegions, showGrid);
        ProfileSelectedPreviewCanvas.DebugLevelViewer = debugLevelViewer;
        ProfileSelectedPreviewCanvas.DebugTileRegions = debugTileRegions;
        ProfileSelectedPreviewCanvas.ShowGrid = showGrid;
        CemuPagePreviewCanvas.DebugLevelViewer = debugLevelViewer;
        CemuPagePreviewCanvas.DebugTileRegions = debugTileRegions;
        CemuPagePreviewCanvas.ShowGrid = showGrid;
        LevelViewerCanvas.DebugLevelViewer = debugLevelViewer;
        LevelViewerCanvas.DebugTileRegions = debugTileRegions;
        LevelViewerCanvas.ShowGrid = showGrid;
    }

    private async Task RunApiStatusLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await CheckApiStatusAsync(token);

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task CheckApiStatusAsync(CancellationToken token)
    {
        try
        {
            var apiStatusTask = CheckEndpointStatusAsync(ApiPingUrl, token);
            // the online check is never queued; it only counts (2 per minute, room for it is left under the limit)
            _previewPolicy.CountUnqueuedLookup();
            var archiveStatusTask = CheckEndpointStatusAsync(ArchivePingUrl, token);
            await Task.WhenAll(apiStatusTask, archiveStatusTask);

            (_isApiOnline, _apiLatencyMs) = apiStatusTask.Result;
            (_isArchiveOnline, _archiveLatencyMs) = archiveStatusTask.Result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            _isApiOnline = false;
            _apiLatencyMs = null;
            _isArchiveOnline = false;
            _archiveLatencyMs = null;
        }

        Dispatcher.UIThread.Post(UpdateApiStatusUi);
    }

    private async Task<(bool IsOnline, long? LatencyMs)> CheckEndpointStatusAsync(string url, CancellationToken token)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", "SMM1-Level-Downloader-Avalonia");

            var stopwatch = Stopwatch.StartNew();
            using var response = await _statusHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            stopwatch.Stop();
            return (response.IsSuccessStatusCode, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (false, null);
        }
    }

    private async Task LoadChangeNotesAsync(CancellationToken token)
    {
        ChangeNotesStatusText.Text = T("ChangeNotesLoading");
        RefreshChangeNotesButton.IsEnabled = false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GithubReleasesUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", "SMM1-Level-Downloader-Avalonia");
            using var response = await _statusHttpClient.SendAsync(request, token);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            _allChangeNotes = ParseChangeNotes(document.RootElement);
            ApplyChangeNotesFilter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _allChangeNotes = [];
            _changeNotes.Clear();
            ChangeNotesStatusText.Text = string.Format(CultureInfo.InvariantCulture, T("ChangeNotesLoadFailed"), ex.Message);
        }
        finally
        {
            RefreshChangeNotesButton.IsEnabled = true;
        }
    }

    private static IReadOnlyList<ReleaseNoteEntry> ParseChangeNotes(JsonElement releasesRoot)
    {
        if (releasesRoot.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return releasesRoot.EnumerateArray()
            .Where(release => !(release.TryGetProperty("draft", out var draftElement) && draftElement.GetBoolean()))
            .Select(CreateReleaseNoteEntry)
            .OrderByDescending(note => note.PublishedAt)
            .ToList();
    }

    private static ReleaseNoteEntry CreateReleaseNoteEntry(JsonElement release)
    {
        var name = release.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
        var tag = release.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        var body = release.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() : null;
        var isPrerelease = release.TryGetProperty("prerelease", out var prereleaseElement) && prereleaseElement.GetBoolean();
        var publishedAt = TryGetReleaseDate(release, "published_at") ??
                          TryGetReleaseDate(release, "created_at") ??
                          DateTimeOffset.MinValue;

        var title = string.IsNullOrWhiteSpace(name) ? tag : name;
        if (!string.IsNullOrWhiteSpace(tag) &&
            !string.Equals(title, tag, StringComparison.OrdinalIgnoreCase))
        {
            title = $"{title} ({tag})";
        }

        return new ReleaseNoteEntry
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Release" : title,
            Body = string.IsNullOrWhiteSpace(body) ? "No release notes provided." : body.Trim(),
            IsPrerelease = isPrerelease,
            PublishedAt = publishedAt,
            PublishedText = publishedAt == DateTimeOffset.MinValue
                ? ""
                : publishedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        };
    }

    private static DateTimeOffset? TryGetReleaseDate(JsonElement release, string propertyName)
    {
        if (!release.TryGetProperty(propertyName, out var element))
        {
            return null;
        }

        return DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
    }

    private void ApplyChangeNotesFilter()
    {
        var showPrereleases = ReleaseChannel.IsPrerelease(_settings.ReleaseChannel) ||
                              ShowPrereleaseChangeNotesCheckBox.IsChecked == true;
        _changeNotes.Clear();
        foreach (var note in _allChangeNotes.Where(note => showPrereleases || !note.IsPrerelease))
        {
            _changeNotes.Add(note);
        }

        ChangeNotesStatusText.Text = _allChangeNotes.Count == 0
            ? T("ChangeNotesEmpty")
            : string.Format(CultureInfo.InvariantCulture, T("ChangeNotesLoaded"), _changeNotes.Count, _allChangeNotes.Count);
    }

    private async Task CheckForUpdatesAsync(CancellationToken token, TimeSpan? delay = null)
    {
        try
        {
            await Task.Delay(delay ?? TimeSpan.FromSeconds(5), token);
            using var request = new HttpRequestMessage(HttpMethod.Get, GithubReleasesUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", "SMM1-Level-Downloader-Avalonia");
            using var response = await _statusHttpClient.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            var selectedRelease = FindReleaseForChannel(document.RootElement, _settings.ReleaseChannel);
            if (selectedRelease == null ||
                string.IsNullOrWhiteSpace(selectedRelease.TagName) ||
                string.Equals(selectedRelease.TagName, CurrentReleaseTag, StringComparison.OrdinalIgnoreCase))
            {
                ClearAvailableUpdate();
                Dispatcher.UIThread.Post(UpdateReleaseStatusUi);
                return;
            }

            var sha256 = selectedRelease.Sha256;
            if (Uri.TryCreate(sha256, UriKind.Absolute, out var hashUri))
            {
                sha256 = await DownloadSha256Async(hashUri, token);
            }

            _availableUpdateVersion = selectedRelease.TagName;
            _availableUpdateUrl = selectedRelease.HtmlUrl;
            _availableUpdateAssetName = selectedRelease.AssetName;
            _availableUpdateAssetDownloadUrl = selectedRelease.AssetDownloadUrl;
            _availableUpdateSha256 = sha256;
            Dispatcher.UIThread.Post(UpdateReleaseStatusUi);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
        }
    }

    private static ReleaseUpdateInfo? FindReleaseForChannel(JsonElement releasesRoot, string releaseChannel)
    {
        if (releasesRoot.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var includePrereleases = ReleaseChannel.IsPrerelease(releaseChannel);
        foreach (var release in releasesRoot.EnumerateArray())
        {
            var isDraft = release.TryGetProperty("draft", out var draftElement) && draftElement.GetBoolean();
            var isPrerelease = release.TryGetProperty("prerelease", out var prereleaseElement) &&
                               prereleaseElement.GetBoolean();
            if (isDraft || (!includePrereleases && isPrerelease))
            {
                continue;
            }

            var tagName = release.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            var htmlUrl = release.TryGetProperty("html_url", out var urlElement)
                ? urlElement.GetString()
                : "https://github.com/HerobrineTV/SMM1-Level-Downloader/releases";
            var assets = release.TryGetProperty("assets", out var assetsElement) ? assetsElement : default;
            var asset = SelectUpdateAsset(assets);
            var sha256 = asset != null ? ResolveAssetSha256(assets, asset.Value) : null;
            var assetName = asset?.TryGetProperty("name", out var assetNameElement) == true
                ? assetNameElement.GetString()
                : null;
            var assetDownloadUrl = asset?.TryGetProperty("browser_download_url", out var downloadUrlElement) == true
                ? downloadUrlElement.GetString()
                : null;

            return new ReleaseUpdateInfo(
                tagName,
                htmlUrl,
                assetName,
                assetDownloadUrl,
                sha256);
        }

        return null;
    }

    private async Task<string?> DownloadSha256Async(Uri hashUri, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, hashUri);
        request.Headers.TryAddWithoutValidation("User-Agent", "SMM1-Level-Downloader-Avalonia");
        using var response = await _statusHttpClient.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(token);

        return ParseSha256(text);
    }

    private static string? ParseSha256(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var token = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(part => part.Length == 64 && part.All(Uri.IsHexDigit));
        return token?.ToLowerInvariant();
    }

    private static JsonElement? SelectUpdateAsset(JsonElement assets)
    {
        if (assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var assetsList = assets.EnumerateArray()
            .Where(asset => asset.TryGetProperty("name", out var nameElement) &&
                            !string.IsNullOrWhiteSpace(nameElement.GetString()) &&
                            asset.TryGetProperty("browser_download_url", out var urlElement) &&
                            !string.IsNullOrWhiteSpace(urlElement.GetString()))
            .ToList();
        if (assetsList.Count == 0)
        {
            return null;
        }

        static bool IsPackage(JsonElement asset)
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            return (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) &&
                   !name.Contains("sha256", StringComparison.OrdinalIgnoreCase);
        }

        var osNeedle = OperatingSystem.IsWindows()
            ? "win"
            : OperatingSystem.IsMacOS()
                ? "osx"
                : "linux";
        foreach (var asset in assetsList)
        {
            if (IsPackage(asset) &&
                asset.GetProperty("name").GetString()!.Contains(osNeedle, StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }

        foreach (var asset in assetsList)
        {
            if (IsPackage(asset))
            {
                return asset;
            }
        }

        return null;
    }

    private static string? ResolveAssetSha256(JsonElement assets, JsonElement packageAsset)
    {
        if (packageAsset.TryGetProperty("digest", out var digestElement))
        {
            var digest = digestElement.GetString();
            const string prefix = "sha256:";
            if (!string.IsNullOrWhiteSpace(digest) && digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return digest[prefix.Length..].Trim();
            }
        }

        if (assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var packageName = packageAsset.GetProperty("name").GetString() ?? "";
        foreach (var asset in assets.EnumerateArray())
        {
            var hashAssetName = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(hashAssetName) ||
                !hashAssetName.Contains("sha256", StringComparison.OrdinalIgnoreCase) ||
                !hashAssetName.StartsWith(packageName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (asset.TryGetProperty("browser_download_url", out var urlElement))
            {
                return urlElement.GetString();
            }
        }

        return null;
    }

    private void ClearAvailableUpdate()
    {
        _availableUpdateVersion = null;
        _availableUpdateUrl = null;
        _availableUpdateAssetName = null;
        _availableUpdateAssetDownloadUrl = null;
        _availableUpdateSha256 = null;
    }

    private void UpdateApiStatusUi()
    {
        ApiStatusText.Text = FormatServiceStatus(
            _isApiOnline,
            _apiLatencyMs,
            T("ApiOnline"),
            T("ApiOffline"),
            T("ApiChecking"));
        ApiStatusDot.Background = _isApiOnline switch
        {
            true => Brushes.ForestGreen,
            false => Brushes.Firebrick,
            _ => Brushes.Goldenrod
        };
        ArchiveStatusText.Text = FormatServiceStatus(
            _isArchiveOnline,
            _archiveLatencyMs,
            T("ArchiveOnline"),
            T("ArchiveOffline"),
            T("ArchiveChecking"));
        ArchiveStatusDot.Background = _isArchiveOnline switch
        {
            true => Brushes.ForestGreen,
            false => Brushes.Firebrick,
            _ => Brushes.Goldenrod
        };
    }

    private static string FormatServiceStatus(
        bool? isOnline,
        long? latencyMs,
        string onlineText,
        string offlineText,
        string checkingText)
    {
        var text = isOnline switch
        {
            true => onlineText,
            false => offlineText,
            _ => checkingText
        };

        return latencyMs.HasValue ? $"{text} ({latencyMs.Value} ms)" : text;
    }

    private void UpdateReleaseStatusUi()
    {
        var hasUpdate = !string.IsNullOrWhiteSpace(_availableUpdateUrl);
        UpdateButton.IsVisible = hasUpdate;
        UpdateButton.IsEnabled = !_isUpdating;
        if (hasUpdate)
        {
            var canInstall = !string.IsNullOrWhiteSpace(_availableUpdateAssetDownloadUrl) &&
                             !string.IsNullOrWhiteSpace(_availableUpdateSha256);
            var label = canInstall ? T("InstallUpdate") : T("OpenReleasePage");
            UpdateButton.Content = string.IsNullOrWhiteSpace(_availableUpdateVersion)
                ? label
                : $"{label}: {_availableUpdateVersion}";
        }
    }

    private static string SanitizeFolderName(string value)
    {
        var chars = value.Select(character => char.IsLetterOrDigit(character) || character == '_' ? character : '_');
        return string.Concat(chars).Trim('_');
    }

    private static string SanitizeDownloadFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var chars = value.Select(character => invalid.Contains(character) ? '_' : character);
        var sanitized = string.Concat(chars).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "update-package" : sanitized;
    }

    private static string FormatTime(long milliseconds)
    {
        if (milliseconds <= 0)
        {
            return "n/a";
        }

        var time = TimeSpan.FromMilliseconds(milliseconds);
        return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }

    private string FormatUploadTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "n/a";
        }

        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var date))
        {
            var local = date.ToLocalTime();
            return string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase)
                ? local.ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("de-DE"))
                : local.ToString("MMM d, yyyy h:mm tt", CultureInfo.GetCultureInfo("en-US"));
        }

        return value.Trim();
    }

    private static string FormatName(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "n/a" : value.Trim();
    }

    private static readonly Dictionary<string, string> EnglishText = new()
    {
        ["DownloadTab"] = "Download",
        ["SavedCoursesTab"] = "Saved Courses",
        ["CemuTab"] = "Coursebot",
        ["SettingsTab"] = "Settings",
        ["ChangeNotesTab"] = "Change Notes",
        ["CreditsTab"] = "Credits",
        ["Back"] = "Back",
        ["SearchCourses"] = "Search Courses",
        ["SearchWatermark"] = "Level name, level ID, creator name or creator ID",
        ["Search"] = "Search",
        ["Random"] = "Random",
        ["LevelName"] = "Level Name",
        ["LevelId"] = "Level ID",
        ["CreatorName"] = "Creator Name",
        ["CreatorId"] = "Creator ID",
        ["Filter"] = "Filter",
        ["SearchIn"] = "Search in",
        ["FilterAndSort"] = "Filter and sort",
        ["FilterMinStars"] = "Min Stars",
        ["FilterMinClearRate"] = "Min Clear Rate %",
        ["FilterMaxClearRate"] = "Max Clear Rate %",
        ["FilterMaxStars"] = "Max Stars",
        ["FilterMinAttempts"] = "Min Attempts",
        ["FilterMaxAttempts"] = "Max Attempts",
        ["FilterMinClears"] = "Min Clears",
        ["FilterMaxClears"] = "Max Clears",
        ["FilterMinObjects"] = "Min Objects",
        ["FilterMaxObjects"] = "Max Objects",
        ["FilterMinTimeLimit"] = "Min Time Limit",
        ["FilterMaxTimeLimit"] = "Max Time Limit",
        ["FilterUploadFrom"] = "Uploaded from",
        ["FilterUploadTo"] = "Uploaded until",
        ["FilterStyle"] = "Game style and theme",
        ["FilterStyleClear"] = "Clear game style and theme",
        ["FilterOnlyWithCourseFile"] = "Only courses with a stored course file",
        ["FilterDetailsHint"] = "Game style, theme, objects, time limit and stored course files are only known for levels the crawler has already read.",
        ["SortBy"] = "Sort by",
        ["OrderByFailures"] = "Failures",
        ["OrderByFirstClear"] = "First clear time",
        ["OrderByClearCheckDeaths"] = "Deaths during clear check",
        ["OrderByNewest"] = "Newest in database",
        ["OrderByUploadDate"] = "Upload date",
        ["OrderByClearRate"] = "Clear rate",
        ["OrderByStars"] = "Stars",
        ["OrderByAttempts"] = "Total attempts",
        ["OrderByClears"] = "Clears",
        ["OrderByDownloads"] = "Downloads",
        ["OrderByWorldRecord"] = "World record time",
        ["OrderByObjectCount"] = "Object count",
        ["OrderByCourseLength"] = "Course length",
        ["OrderByTimeLimit"] = "Time limit",
        ["OrderByGameStyle"] = "Game style",
        ["OrderByTheme"] = "Theme",
        ["OrderByEditTime"] = "Last edited",
        ["OrderDescending"] = "Descending",
        ["OrderAscending"] = "Ascending",
        ["SaveInLevelPack"] = "Save in Level Pack",
        ["LevelPackName"] = "Level Pack Name",
        ["DownloadAllResults"] = "Download All Results",
        ["DownloadSelected"] = "Download Selected",
        ["DownloadSelectedCount"] = "Download Selected ({0})",
        ["LoadMore"] = "Load More",
        ["SelectedCourse"] = "Selected Course",
        ["SelectedLevel"] = "Selected Level",
        ["NoCourseSelected"] = "No course selected",
        ["NoLevelSelected"] = "No level selected",
        ["Creator"] = "Creator",
        ["WorldRecord"] = "World Record",
        ["UserProfile"] = "User Profile",
        ["LoadProfile"] = "Load Profile",
        ["ProfileSearchHint"] = "Search a creator to list their levels.",
        ["SavedCourses"] = "Saved Courses",
        ["DownloadedInCache"] = "Downloaded in Cache",
        ["LevelPacks"] = "Level Packs",
        ["OfficialTestingCourses"] = "Official Testing Courses",
        ["CemuProfileCourses"] = "Cemu Profile Courses",
        ["BackuppedCourses"] = "Backupped Courses",
        ["FilterSavedCourses"] = "Filter saved courses",
        ["Refresh"] = "Refresh",
        ["RefreshData"] = "Refresh Data",
        ["OpenLevelFolder"] = "Open Level Folder",
        ["OpenFolder"] = "Open Folder",
        ["MultiSelect"] = "Multi Select",
        ["ExitMultiSelect"] = "Exit Multi Select",
        ["SelectAll"] = "Select All",
        ["MoveToLevelPack"] = "Move to Level Pack...",
        ["NoLevelPack"] = "No Level Pack",
        ["DeleteSelected"] = "Delete Selected",
        ["DeleteSelectedCount"] = "Delete Selected ({0})",
        ["Delete"] = "Delete",
        ["Replace"] = "Replace",
        ["Cancel"] = "Cancel",
        ["Close"] = "Close",
        ["Clear"] = "Clear",
        ["Ok"] = "OK",
        ["Notifications"] = "Notifications",
        ["LogTitle"] = "Log",
        ["OpenLog"] = "Open Log",
        ["DownloadFailed"] = "Download failed",
        ["ErrorDetails"] = "Error details",
        ["ConnectionCertificate"] = "The security certificate of {0} was refused.",
        ["ConnectionSecure"] = "The secure connection to {0} could not be established.",
        ["ConnectionDns"] = "The address of {0} could not be found.",
        ["ConnectionConnection"] = "The connection to {0} failed or was cut off.",
        ["ConnectionTimeout"] = "{0} did not answer in time.",
        ["ConnectionHint"] = "A VPN, virus scanner or web filter often causes this. Try another VPN server or turn the VPN off, check the date and time of your computer, and open https://web.archive.org in your browser to see if it works there.",
        ["OpenLogFolder"] = "Open Log Folder",
        ["LogSettingsHint"] = "Everything the downloader does, with error details. Log files of the last 14 days are kept.",
        ["FeedSearch"] = "Search...",
        ["FeedAll"] = "All",
        ["FeedInfo"] = "Info",
        ["FeedWarnings"] = "Warnings",
        ["FeedErrors"] = "Errors",
        ["FeedErrorsShort"] = "errors",
        ["FeedCopy"] = "Copy",
        ["FeedEmpty"] = "Nothing here.",
        ["FeedCount"] = "{0} of {1} shown",
        ["CourseFileMigrationRunning"] = "Updating previously downloaded courses (Mii, downloaded flag, course ID)...",
        ["CourseFileMigrationDone"] = "Updated {0} downloaded course(s) and {1} Cemu course(s): Mii, downloaded flag and course ID.",
        ["CourseFileMigrationCemuRunning"] = "Cemu is running, so courses in the Cemu save are updated on the next start.",
        ["CemuRepatchWaiting"] = "Cemu is running. Course ID, Mii and downloaded flag are written into the Cemu courses once Cemu is closed.",
        ["CemuRepatchDone"] = "Wrote missing course data (ID, Mii, downloaded flag) into {0} downloaded course(s) and {1} Cemu course(s).",
        ["RemoveCoursePackFolder"] = "Remove Course Pack Folder",
        ["RemovePackTitle"] = "Delete Level Pack",
        ["RemovePackWarning"] = "Delete the level pack '{0}'?\n\nAll courses from this level pack will continue to exist without a level pack and will be moved back to the main saved courses folder if they are not already there.",
        ["ResetOfficialCourses"] = "Reset Official Courses",
        ["SelectSavedCourse"] = "Select a saved course",
        ["StyleFilter"] = "Style",
        ["ClearStyleFilter"] = "Show all styles",
        ["Clears"] = "Clears",
        ["Appearance"] = "Appearance",
        ["ThemeSystem"] = "Like Windows",
        ["ThemeLight"] = "Light",
        ["ThemeDark"] = "Dark",
        ["OpenLargeViewer"] = "Open large viewer",
        ["Attempts"] = "Attempts",
        ["Stars"] = "Stars",
        ["Downloads"] = "Downloads",
        ["SavedCount"] = "{0} courses",
        ["SavedCountFiltered"] = "{0} of {1} courses",
        ["NoSavedCourses"] = "No courses here yet.",
        ["NoSavedCoursesMatch"] = "No course matches the filter.",
        ["CoursePreviewHint"] = "Open the course viewer to explore the whole course.",
        ["Overworld"] = "Overworld",
        ["Underworld"] = "Underworld",
        ["RevealHiddenBlocks"] = "Reveal Hidden ? Blocks",
        ["HideHiddenBlocks"] = "Hide Hidden ? Blocks",
        ["ClearRate"] = "Clear Rate",
        ["CemuSaveFound"] = "CEMU save found",
        ["CemuSaveNotFound"] = "CEMU save was not found",
        ["CemuSetupInstructions"] = "CEMU is detected automatically when a folder containing Cemu.exe and the mlc01 directory is found. The save is expected below mlc01/usr/save/00050000/<Super Mario Maker title id>/user/<profile>.",
        ["CemuDetectedPath"] = "Detected path: {0}",
        ["CemuDetectedPathNotFound"] = "Detected path: not found",
        ["NoCemuLevelSelected"] = "No CEMU level selected",
        ["ReplaceWithDownloadedLevel"] = "Replace with downloaded level",
        ["SearchDownloadedLevels"] = "Search downloaded levels",
        ["ReplaceCemuLevelTitle"] = "Replace CEMU Level",
        ["ReplaceCemuLevelWarning"] = "Replace '{0}' in your CEMU save with '{1}'?\n\nA backup of the current CEMU level folder will be created first.",
        ["Settings"] = "Settings",
        ["SettingsDescription"] = "Adjust application behavior and maintenance options.",
        ["GeneralSettings"] = "General",
        ["DownloadSettings"] = "Downloads",
        ["AdvancedSettings"] = "Advanced",
        ["Language"] = "Language",
        ["ReleaseChannel"] = "Release Channel",
        ["ReleaseChannelStable"] = "Releases",
        ["ReleaseChannelPrerelease"] = "Pre-Releases",
        ["HideViewerInfo"] = "Hide Viewer Info",
        ["DebugMode"] = "Debug Mode",
        ["LevelViewer"] = "Level Viewer",
        ["DebugLevelViewer"] = "Debug Tiles",
        ["DebugTileRegions"] = "Debug Tile Regions",
        ["ShowGrid"] = "Show Grid",
        ["OpenCourseViewer"] = "Open Course Viewer",
        ["SaveEditorTab"] = "Save Editor",
        ["SaveEditorHint"] = "Click a course, then click the position it should move to. Occupied positions swap.",
        ["SaveEditorRemove"] = "Remove from Coursebot",
        ["SaveEditorReload"] = "Reload",
        ["SaveEditorCostumes"] = "Mystery Mushroom costumes",
        ["SaveEditorParts"] = "Editor parts",
        ["SaveEditorOptions"] = "Options",
        ["SaveEditorSearchParts"] = "Search parts...",
        ["SaveEditorPartsHint"] = "Course maker parts in the order of the default editor palette. \"Unlock all\" adds the missing ones. Close Cemu before saving.",
        ["SaveEditorOptionsHint"] = "Game options stored in save.dat. Close Cemu before saving.",
        ["SaveEditorOptionsStatus"] = "Options",
        ["SaveEditorControls"] = "Controls",
        ["SaveEditor3DAudio"] = "GamePad 3D audio",
        ["SaveEditorNotifyOthers"] = "Notifications about other creators",
        ["SaveEditorNotifyMine"] = "Notifications about my courses",
        ["SaveEditorUnlocksSaved"] = "Saved: {0} of {1} costumes and {2} of {3} parts unlocked.",
        ["SaveEditorUnlockAll"] = "Unlock all",
        ["SaveEditorLockAll"] = "Lock all",
        ["SaveEditorNotInCoursebot"] = "Not in the Coursebot (not shown in the game)",
        ["SaveEditorNoSave"] = "No save.dat found for the selected profile.",
        ["SaveEditorSummary"] = "{0} of {1} Coursebot positions used, {2} course folder(s) not in the Coursebot.",
        ["SaveEditorCostumeStatus"] = "{0} of {1} unlocked",
        ["SaveEditorMissingFolder"] = "(folder missing)",
        ["SaveEditorMoved"] = "Moved \"{0}\" to position {1}.",
        ["SaveEditorRemoved"] = "Removed \"{0}\" from the Coursebot (files kept).",
        ["SaveEditorUnlocked"] = "All Mystery Mushroom costumes unlocked.",
        ["SaveEditorLocked"] = "All Mystery Mushroom costumes locked.",
        ["SaveEditorCemuRunning"] = "Cemu is still running ({0} process(es), PID {1}). Close every Cemu window first, it would overwrite the change. Checked on every change.",
        ["SaveEditorSave"] = "Save changes",
        ["SaveEditorDiscard"] = "Discard",
        ["SaveEditorSearch"] = "Search costumes...",
        ["SaveEditorUnsaved"] = "unsaved changes",
        ["SaveEditorCostumesSaved"] = "Costumes saved: {0} of {1} unlocked.",
        ["SaveEditorCostumeHint"] = "Tick costumes, then save. \"Unlock all\" and \"Lock all\" apply to the costumes the search shows. Close Cemu before saving.",
        ["SaveEditorFtpHint"] = "Changes are uploaded to the Wii U. Close Super Mario Maker on the console first, otherwise it overwrites them.",
        ["CoursebotSwap"] = "Swap places",
        ["CoursebotHintReplace"] = "Click a course to replace it, or an empty slot to add a course there.",
        ["CoursebotHintSwap"] = "Click a course, then the slot it should move to. Occupied slots swap.",
        ["CoursebotEmptySlot"] = "Empty slot {0}",
        ["CoursebotNoFreeFolder"] = "All 120 course folders are in use.",
        ["CoursebotAddTitle"] = "Add course",
        ["CoursebotAddWarning"] = "Add \"{0}\" to Coursebot slot {1}? A new course folder is created and save.dat is updated (with a backup).",
        ["CoursebotAdded"] = "Added \"{0}\" to slot {1}.",
        ["Add"] = "Add",
        ["CemuRunningTitle"] = "Cemu is running",
        ["CemuRunningMessage"] = "Cemu keeps the save in memory and would overwrite the change. {0} Cemu process(es) are running:",
        ["CemuKillWarning"] = "Ending Cemu loses anything not saved in the game.",
        ["CemuKillAll"] = "End all Cemu processes",
        ["CemuKillFailed"] = "Cemu could not be ended. Close it yourself and try again.",
        ["WiiUFtpUploadingCourse"] = "Uploading {0} to the Wii U: {1}",
        ["WiiUFtpCourseReplaced"] = "Replaced the course on the Wii U ({0}). Backup of the old course: {1}",
        ["WiiUFtpGameRunningHint"] = "Close Super Mario Maker on the Wii U before changing courses, otherwise the game can overwrite the changes when it saves.",
        ["WiiUFtpHost"] = "Host or IP address",
        ["WiiUFtpPort"] = "Port",
        ["WiiUFtpUser"] = "Username (optional)",
        ["WiiUFtpPassword"] = "Password (session only)",
        ["WiiUFtpHint"] = "Needs an FTP server on the console (e.g. the ftpiiu plugin). FTP sends data without encryption, so only use it in a trusted local network. The password is never saved.",
        ["WiiUFtpConnect"] = "Connect and find SMM1",
        ["WiiUFtpTesting"] = "Checking the transfer with a test file...",
        ["WiiUFtpTestOk"] = "transfer test passed (64 KB round trip, hash matches)",
        ["WiiUFtpNoHost"] = "Enter the Wii U's IP address under Settings > Wii U FTP.",
        ["WiiUFtpConnecting"] = "Connecting to {0}:{1}...",
        ["WiiUFtpNoSmm"] = "Connected, but no Super Mario Maker save was found on the console.",
        ["WiiUFtpNoSmmAroma"] = "Connected, but the FTP server only shows the SD card and the running game. In the ftpiiu plugin settings (L + Down + Minus on the GamePad) turn on \"Allow access to system files\", or start Super Mario Maker and connect again.",
        ["WiiUFtpSeeLog"] = "The log lists every folder that was checked.",
        ["WiiUFtpWaiting"] = "Waiting for the Wii U at {0}:{1}... (attempt {2})",
        ["WiiUFtpGaveUp"] = "The Wii U at {0}:{1} did not answer for {2} minutes. Turn it on, start the FTP server and press Connect under Settings > Wii U FTP.",
        ["BackupTitle"] = "Backup",
        ["BackupMode"] = "Backups",
        ["BackupModeManual"] = "Manual, with reminder",
        ["BackupModeAuto"] = "Automatic",
        ["BackupModeOff"] = "Off",
        ["BackupInterval"] = "Every (hours)",
        ["BackupReminder"] = "Remind after (days)",
        ["BackupKeep"] = "Keep the last (backups)",
        ["BackupFolder"] = "Backup folder",
        ["BackupBrowse"] = "Choose...",
        ["BackupOpen"] = "Open",
        ["BackupIncludeCemu"] = "Also back up the Cemu save (all profiles)",
        ["BackupHint"] = "Each backup is one ZIP with the downloaded courses, course packs, saved courses and data files. Pick a folder inside Google Drive or OneDrive to keep the backups in the cloud.",
        ["BackupNow"] = "Back up now",
        ["BackupLater"] = "Later",
        ["BackupNever"] = "No backup yet.",
        ["BackupLast"] = "Last backup: {0}",
        ["BackupRunning"] = "Backing up... {0}",
        ["BackupDone"] = "Backup done: {0} files in {1}",
        ["BackupFailed"] = "Backup to {0} failed: {1}",
        ["BackupReminderTitle"] = "Backup",
        ["BackupReminderMessage"] = "Last backup performed on {0}. Would you like to back up your courses and profiles now?",
        ["BackupReminderNever"] = "No backup of your courses and profiles has been made yet. Would you like to back up now?",
        ["BackupDoneDrive"] = "Backup done: {0} files in {1}, also uploaded to Google Drive",
        ["DriveTitle"] = "Google Drive",
        ["DriveHint"] = "Uploads each backup to the folder \"SMM1 Level Downloader Backups\" in your Google Drive. The app only sees files it created itself. The sign-in stays on this computer, and backups go straight from here to Google.",
        ["DriveUpload"] = "Upload every backup to Google Drive",
        ["DriveConnect"] = "Connect Google Drive",
        ["DriveDisconnect"] = "Disconnect",
        ["DriveCancel"] = "Cancel",
        ["DriveWaiting"] = "Waiting for you to sign in in the browser...",
        ["DriveNotConnected"] = "Not connected",
        ["DriveConnected"] = "Connected: {0}",
        ["DriveBrowserDone"] = "Signed in. You can close this tab and go back to the SMM1 Level Downloader.",
        ["DriveFailed"] = "Google Drive: {0}",
        ["DriveExpired"] = "The Google Drive sign-in is no longer valid. Please connect Google Drive again.",
        ["DriveUploading"] = "Uploading to Google Drive... {0}",
        ["DriveDownloading"] = "Loading from Google Drive... {0}",
        ["DriveListing"] = "Looking for backups in Google Drive...",
        ["DriveEmpty"] = "There are no backups in Google Drive yet.",
        ["RestoreFile"] = "Restore a backup...",
        ["RestoreDrive"] = "Restore from Google Drive...",
        ["RestoreTitle"] = "Restore a backup",
        ["RestorePick"] = "Which backup should be restored?",
        ["RestoreNext"] = "Next",
        ["RestoreNow"] = "Restore and restart",
        ["RestoreMessage"] = "Backup from {0} with {1} files.\n\nIt replaces your settings and level lists with those from the backup. Levels you downloaded later keep their files but disappear from the list. Your current state is backed up first, then the app restarts.",
        ["RestoreCemu"] = "Also restore the Cemu save (overwrites the current one)",
        ["RestoreCloseCemu"] = "Please close Cemu first.",
        ["RestoreInvalid"] = "This file is not a backup of the SMM1 Level Downloader.",
        ["RestorePreparing"] = "Preparing the backup...",
        ["RestoreDone"] = "Restored: {0} ({1} files)",
        ["RestoreFailed"] = "Restoring failed: {0}",
        ["WiiUFtpFound"] = "Found {0} SMM1 save(s): {1}",
        ["WiiUFtpFailed"] = "Wii U FTP: {0}",
        ["WiiUFtpLoading"] = "Loading {0} from the Wii U: {1}",
        ["WiiUFtpLoaded"] = "Loaded {0} course(s) from the Wii U ({1}).",
        ["WiiUFtpUploading"] = "Uploading save.dat to the Wii U ({0})...",
        ["WiiUFtpSaveNotFound"] = "No Wii U save loaded",
        ["WiiUFtpSetupInstructions"] = "Start an FTP server on the modded Wii U, enter its IP under Settings > Wii U FTP and press Refresh. SMM1 is found automatically; with several users or regions pick the save in the dropdown.",
        ["SaveEditorBackup"] = "backup",
        ["CemuSlotsUsed"] = "{0} of {1} course slots used",
        ["UseProxy"] = "Use Proxy for Downloads",
        ["OpenProxyFile"] = "Open Proxy File",
        ["ApiEndpoint"] = "API Endpoint",
        ["SaveSettings"] = "Save Settings",
        ["ResetSettings"] = "Reset Settings",
        ["RefreshAllDownloadedData"] = "Refresh All Downloaded Course Data",
        ["ChangeNotes"] = "Change Notes",
        ["ChangeNotesDescription"] = "Release notes from GitHub, newest to oldest.",
        ["ShowPrereleaseChangeNotes"] = "Show Pre-Releases",
        ["ChangeNotesLoading"] = "Loading change notes...",
        ["ChangeNotesLoaded"] = "Showing {0} of {1} release notes.",
        ["ChangeNotesEmpty"] = "No change notes loaded.",
        ["ChangeNotesLoadFailed"] = "Could not load change notes: {0}",
        ["ApiChecking"] = "API: Checking",
        ["ApiOnline"] = "API: Online",
        ["ApiOffline"] = "API: Offline",
        ["ArchiveChecking"] = "Archive.org: Checking",
        ["ArchiveOnline"] = "Archive.org: Online",
        ["ArchiveOffline"] = "Archive.org: Offline",
        ["UpdateAvailable"] = "Update available",
        ["InstallUpdate"] = "Install update",
        ["OpenReleasePage"] = "Open release page",
        ["DownloadingUpdate"] = "Downloading update {0}...",
        ["UpdateHashMismatch"] = "The downloaded update does not match the expected SHA-256 hash.",
        ["UpdateExecutableMissing"] = "Could not resolve the running application executable.",
        ["UpdateRestarting"] = "Update downloaded. Restarting to install it...",
        ["Version"] = "Version",
        ["SettingsSaved"] = "Settings saved.",
        ["SettingsReset"] = "Settings reset.",
        ["CreditsTitle"] = "Information",
        ["CreditsDescription"] = "This is a fanmade level downloader for Super Mario Maker 1.",
        ["CreditsArchive"] = "It uses saved levels from the Wayback Machine (archive.org).",
        ["CreditsDatabase"] = "The level list is indexed in a database so courses can be searched.",
        ["CreditsNintendo"] = "Super Mario Maker, Mario and all related Nintendo assets belong to Nintendo.",
        ["CreditsAbout"] = "Credits",
        ["ToolCreator"] = "Creator of this Tool",
        ["SupportTitle"] = "Support this project",
        ["SupportDescription"] = "If you want to help with server costs or development progress, you can support the project on Ko-fi or GitHub Sponsors.",
        ["SupportNoBenefits"] = "Support is completely optional and does not unlock extra benefits.",
        ["Donate"] = "Support",
        ["DonateKofiHint"] = "One-time or monthly, no account needed",
        ["DonateSponsorsHint"] = "Support directly through your GitHub account",
        ["CourseViewerCredit"] = "Course Viewer for the Course Display",
        ["PalmettoCredit"] = "Improvements to the Level Viewer and ideas",
        ["NobleD4Credit"] = "Improved level information (MARIO-MAKER-D4TA-EDITOR)",
        ["CreditsContributors"] = "Contributors",
        ["SpriteRipsTitle"] = "Sprite rips",
        ["SpriteRipsDescription"] = "Sprite sheets from The Spriters Resource, used for the Course Viewer and the course style display:",
        ["SpriteRipLine"] = "{0}: ripped by {1}",
        ["SpriteRipBackgrounds"] = "Backgrounds (SMB1, SMB3, SMW)",
        ["SpriteRipCourseStyles"] = "Course style icons",
        ["SpriteRipGameStyles"] = "Game style icons",
        ["SpecialThanksTitle"] = "Special Thanks",
        ["SpecialThanks"] = "Special thanks to James M***, who brought the project back into focus and made this rework finally get started.",
        ["CreditsFeedback"] = "Leave feedback or requests for help at any time.",
        ["PrereleaseWarningTitle"] = "Prerelease Version",
        ["PrereleaseWarningMessage"] = "This is a prerelease version. Bugs can occur. If you find bugs, please contact me on Discord: nintendo_switch.",
        ["ReleaseCandidateWarningTitle"] = "Release Candidate",
        ["ReleaseCandidateWarningMessage"] = "This is a release candidate. It should be close to a stable release, but bugs can still occur. If you find issues, please report them on GitHub or contact me on Discord: nintendo_switch.",
        ["DontShowAgain"] = "Do not show again"
    };

    private static readonly Dictionary<string, string> GermanText = new()
    {
        ["DownloadTab"] = "Download",
        ["SavedCoursesTab"] = "Gespeicherte Level",
        ["CemuTab"] = "Coursebot",
        ["SettingsTab"] = "Einstellungen",
        ["ChangeNotesTab"] = "Aenderungen",
        ["CreditsTab"] = "Credits",
        ["Back"] = "Zurueck",
        ["SearchCourses"] = "Level suchen",
        ["SearchWatermark"] = "Levelname, Level-ID, Erstellername oder Ersteller-ID",
        ["Search"] = "Suchen",
        ["Random"] = "Zufall",
        ["LevelName"] = "Levelname",
        ["LevelId"] = "Level-ID",
        ["CreatorName"] = "Erstellername",
        ["CreatorId"] = "Ersteller-ID",
        ["Filter"] = "Filter",
        ["SearchIn"] = "Suchen in",
        ["FilterAndSort"] = "Filtern und sortieren",
        ["FilterMinStars"] = "Min. Sterne",
        ["FilterMinClearRate"] = "Min. Clear-Rate %",
        ["FilterMaxClearRate"] = "Max. Clear-Rate %",
        ["FilterMaxStars"] = "Max. Sterne",
        ["FilterMinAttempts"] = "Min. Versuche",
        ["FilterMaxAttempts"] = "Max. Versuche",
        ["FilterMinClears"] = "Min. Clears",
        ["FilterMaxClears"] = "Max. Clears",
        ["FilterMinObjects"] = "Min. Objekte",
        ["FilterMaxObjects"] = "Max. Objekte",
        ["FilterMinTimeLimit"] = "Min. Zeitlimit",
        ["FilterMaxTimeLimit"] = "Max. Zeitlimit",
        ["FilterUploadFrom"] = "Hochgeladen ab",
        ["FilterUploadTo"] = "Hochgeladen bis",
        ["FilterStyle"] = "Spielstil und Thema",
        ["FilterStyleClear"] = "Spielstil und Thema zurücksetzen",
        ["FilterOnlyWithCourseFile"] = "Nur Kurse mit gespeicherter Kursdatei",
        ["FilterDetailsHint"] = "Spielstil, Thema, Objekte, Zeitlimit und gespeicherte Kursdateien kennt die Datenbank nur für Level, die der Crawler schon gelesen hat.",
        ["SortBy"] = "Sortieren nach",
        ["OrderByFailures"] = "Fehlversuche",
        ["OrderByFirstClear"] = "Erstclear-Zeit",
        ["OrderByClearCheckDeaths"] = "Tode beim Clear-Check",
        ["OrderByNewest"] = "Neueste in der Datenbank",
        ["OrderByUploadDate"] = "Upload-Datum",
        ["OrderByClearRate"] = "Clear-Rate",
        ["OrderByStars"] = "Sterne",
        ["OrderByAttempts"] = "Versuche gesamt",
        ["OrderByClears"] = "Clears",
        ["OrderByDownloads"] = "Downloads",
        ["OrderByWorldRecord"] = "Weltrekordzeit",
        ["OrderByObjectCount"] = "Objektanzahl",
        ["OrderByCourseLength"] = "Levellänge",
        ["OrderByTimeLimit"] = "Zeitlimit",
        ["OrderByGameStyle"] = "Spielstil",
        ["OrderByTheme"] = "Thema",
        ["OrderByEditTime"] = "Zuletzt bearbeitet",
        ["OrderDescending"] = "Absteigend",
        ["OrderAscending"] = "Aufsteigend",
        ["SaveInLevelPack"] = "In Level-Pack speichern",
        ["LevelPackName"] = "Level-Pack-Name",
        ["DownloadAllResults"] = "Alle Ergebnisse laden",
        ["DownloadSelected"] = "Auswahl laden",
        ["DownloadSelectedCount"] = "Auswahl laden ({0})",
        ["LoadMore"] = "Mehr laden",
        ["SelectedCourse"] = "Ausgewaehltes Level",
        ["SelectedLevel"] = "Ausgewaehltes Level",
        ["NoCourseSelected"] = "Kein Level ausgewaehlt",
        ["NoLevelSelected"] = "Kein Level ausgewaehlt",
        ["Creator"] = "Ersteller",
        ["WorldRecord"] = "Weltrekord",
        ["UserProfile"] = "Nutzerprofil",
        ["LoadProfile"] = "Profil laden",
        ["ProfileSearchHint"] = "Suche einen Ersteller, um dessen Level aufzulisten.",
        ["SavedCourses"] = "Gespeicherte Level",
        ["DownloadedInCache"] = "Im Cache geladen",
        ["LevelPacks"] = "Level-Packs",
        ["OfficialTestingCourses"] = "Offizielle Test-Level",
        ["CemuProfileCourses"] = "Cemu-Profil-Level",
        ["BackuppedCourses"] = "Gesicherte Level",
        ["FilterSavedCourses"] = "Gespeicherte Level filtern",
        ["Refresh"] = "Aktualisieren",
        ["RefreshData"] = "Daten aktualisieren",
        ["OpenLevelFolder"] = "Level-Ordner oeffnen",
        ["OpenFolder"] = "Ordner oeffnen",
        ["MultiSelect"] = "Mehrfachauswahl",
        ["ExitMultiSelect"] = "Mehrfachauswahl beenden",
        ["SelectAll"] = "Alle auswaehlen",
        ["MoveToLevelPack"] = "In Level-Pack verschieben...",
        ["NoLevelPack"] = "Kein Level-Pack",
        ["DeleteSelected"] = "Auswahl loeschen",
        ["DeleteSelectedCount"] = "Auswahl loeschen ({0})",
        ["Delete"] = "Loeschen",
        ["Replace"] = "Ersetzen",
        ["Cancel"] = "Abbrechen",
        ["Close"] = "Schliessen",
        ["Clear"] = "Leeren",
        ["Ok"] = "OK",
        ["Notifications"] = "Meldungen",
        ["LogTitle"] = "Log",
        ["OpenLog"] = "Log oeffnen",
        ["DownloadFailed"] = "Download fehlgeschlagen",
        ["ErrorDetails"] = "Fehlerdetails",
        ["ConnectionCertificate"] = "Das Sicherheitszertifikat von {0} wurde abgelehnt.",
        ["ConnectionSecure"] = "Die sichere Verbindung zu {0} konnte nicht aufgebaut werden.",
        ["ConnectionDns"] = "Die Adresse von {0} wurde nicht gefunden.",
        ["ConnectionConnection"] = "Die Verbindung zu {0} ist fehlgeschlagen oder wurde getrennt.",
        ["ConnectionTimeout"] = "{0} hat nicht rechtzeitig geantwortet.",
        ["ConnectionHint"] = "Oft liegt das an einem VPN, Virenscanner oder Webfilter. Versuche einen anderen VPN-Server oder schalte das VPN aus, pruefe Datum und Uhrzeit und oeffne https://web.archive.org im Browser, um zu sehen, ob es dort geht.",
        ["OpenLogFolder"] = "Log-Ordner oeffnen",
        ["LogSettingsHint"] = "Alles, was der Downloader macht, mit Fehlerdetails. Log-Dateien der letzten 14 Tage bleiben erhalten.",
        ["FeedSearch"] = "Suchen...",
        ["FeedAll"] = "Alle",
        ["FeedInfo"] = "Info",
        ["FeedWarnings"] = "Warnungen",
        ["FeedErrors"] = "Fehler",
        ["FeedErrorsShort"] = "Fehler",
        ["FeedCopy"] = "Kopieren",
        ["FeedEmpty"] = "Keine Eintraege.",
        ["FeedCount"] = "{0} von {1} angezeigt",
        ["CourseFileMigrationRunning"] = "Frueher heruntergeladene Level werden aktualisiert (Mii, Downloaded-Flag, Course-ID)...",
        ["CourseFileMigrationDone"] = "{0} heruntergeladene und {1} Cemu-Level aktualisiert: Mii, Downloaded-Flag und Course-ID.",
        ["CourseFileMigrationCemuRunning"] = "Cemu laeuft, daher werden die Level im Cemu-Spielstand beim naechsten Start aktualisiert.",
        ["CemuRepatchWaiting"] = "Cemu laeuft. Course-ID, Mii und Downloaded-Flag werden in die Cemu-Level geschrieben, sobald Cemu geschlossen ist.",
        ["CemuRepatchDone"] = "Fehlende Leveldaten (ID, Mii, Downloaded-Flag) in {0} heruntergeladene und {1} Cemu-Level geschrieben.",
        ["RemoveCoursePackFolder"] = "Level-Pack-Ordner entfernen",
        ["RemovePackTitle"] = "Level-Pack loeschen",
        ["RemovePackWarning"] = "Level-Pack '{0}' loeschen?\n\nAlle Level aus diesem Level-Pack bleiben weiterhin ohne Level-Pack erhalten und werden in den normalen gespeicherten Level-Ordner verschoben, falls sie dort noch nicht vorhanden sind.",
        ["ResetOfficialCourses"] = "Offizielle Level zuruecksetzen",
        ["SelectSavedCourse"] = "Gespeichertes Level auswaehlen",
        ["StyleFilter"] = "Stil",
        ["ClearStyleFilter"] = "Alle Stile anzeigen",
        ["Clears"] = "Geschafft",
        ["Appearance"] = "Darstellung",
        ["ThemeSystem"] = "Wie Windows",
        ["ThemeLight"] = "Hell",
        ["ThemeDark"] = "Dunkel",
        ["OpenLargeViewer"] = "Grosse Ansicht oeffnen",
        ["Attempts"] = "Versuche",
        ["Stars"] = "Sterne",
        ["Downloads"] = "Downloads",
        ["SavedCount"] = "{0} Level",
        ["SavedCountFiltered"] = "{0} von {1} Level",
        ["NoSavedCourses"] = "Hier sind noch keine Level.",
        ["NoSavedCoursesMatch"] = "Kein Level passt zum Filter.",
        ["CoursePreviewHint"] = "Im Course Viewer kannst du dir das ganze Level ansehen.",
        ["Overworld"] = "Oberwelt",
        ["Underworld"] = "Unterwelt",
        ["RevealHiddenBlocks"] = "Versteckte ?-Bloecke zeigen",
        ["HideHiddenBlocks"] = "Versteckte ?-Bloecke ausblenden",
        ["ClearRate"] = "Clear-Rate",
        ["CemuSaveFound"] = "CEMU-Save gefunden",
        ["CemuSaveNotFound"] = "CEMU-Save wurde nicht gefunden",
        ["CemuSetupInstructions"] = "CEMU wird automatisch erkannt, wenn ein Ordner mit Cemu.exe und dem mlc01-Ordner gefunden wird. Der Save wird unter mlc01/usr/save/00050000/<Super Mario Maker Title-ID>/user/<Profil> erwartet.",
        ["CemuDetectedPath"] = "Erkannter Pfad: {0}",
        ["CemuDetectedPathNotFound"] = "Erkannter Pfad: nicht gefunden",
        ["NoCemuLevelSelected"] = "Kein CEMU-Level ausgewaehlt",
        ["ReplaceWithDownloadedLevel"] = "Mit geladenem Level ersetzen",
        ["SearchDownloadedLevels"] = "Geladene Level suchen",
        ["ReplaceCemuLevelTitle"] = "CEMU-Level ersetzen",
        ["ReplaceCemuLevelWarning"] = "'{0}' im CEMU-Save durch '{1}' ersetzen?\n\nVorher wird ein Backup des aktuellen CEMU-Level-Ordners erstellt.",
        ["Settings"] = "Einstellungen",
        ["SettingsDescription"] = "Passe App-Verhalten und Wartungsoptionen an.",
        ["GeneralSettings"] = "Allgemein",
        ["DownloadSettings"] = "Downloads",
        ["AdvancedSettings"] = "Erweitert",
        ["Language"] = "Sprache",
        ["ReleaseChannel"] = "Release-Kanal",
        ["ReleaseChannelStable"] = "Releases",
        ["ReleaseChannelPrerelease"] = "Pre-Releases",
        ["HideViewerInfo"] = "Viewer-Info ausblenden",
        ["DebugMode"] = "Debug-Modus",
        ["LevelViewer"] = "Level Viewer",
        ["DebugLevelViewer"] = "Tiles debuggen",
        ["DebugTileRegions"] = "Tile-Regionen debuggen",
        ["ShowGrid"] = "Raster anzeigen",
        ["OpenCourseViewer"] = "Course Viewer öffnen",
        ["SaveEditorTab"] = "Save Editor",
        ["SaveEditorHint"] = "Klick ein Level an und dann die Position, auf die es soll. Belegte Positionen werden getauscht.",
        ["SaveEditorRemove"] = "Aus dem Coursebot entfernen",
        ["SaveEditorReload"] = "Neu laden",
        ["SaveEditorCostumes"] = "Pilzkostüme",
        ["SaveEditorParts"] = "Bauteile",
        ["SaveEditorOptions"] = "Einstellungen",
        ["SaveEditorSearchParts"] = "Bauteile suchen...",
        ["SaveEditorPartsHint"] = "Bauteile des Editors in der Reihenfolge der Standard-Palette. „Alle freischalten“ ergänzt die fehlenden. Vor dem Speichern Cemu schließen.",
        ["SaveEditorOptionsHint"] = "Spieleinstellungen aus save.dat. Vor dem Speichern Cemu schließen.",
        ["SaveEditorOptionsStatus"] = "Einstellungen",
        ["SaveEditorControls"] = "Steuerung",
        ["SaveEditor3DAudio"] = "GamePad-3D-Audio",
        ["SaveEditorNotifyOthers"] = "Benachrichtigungen über andere Ersteller",
        ["SaveEditorNotifyMine"] = "Benachrichtigungen über meine Level",
        ["SaveEditorUnlocksSaved"] = "Gespeichert: {0} von {1} Kostümen und {2} von {3} Bauteilen freigeschaltet.",
        ["SaveEditorUnlockAll"] = "Alle freischalten",
        ["SaveEditorLockAll"] = "Alle sperren",
        ["SaveEditorNotInCoursebot"] = "Nicht im Coursebot (im Spiel unsichtbar)",
        ["SaveEditorNoSave"] = "Für das gewählte Profil wurde keine save.dat gefunden.",
        ["SaveEditorSummary"] = "{0} von {1} Coursebot-Plätzen belegt, {2} Level-Ordner nicht im Coursebot.",
        ["SaveEditorCostumeStatus"] = "{0} von {1} freigeschaltet",
        ["SaveEditorMissingFolder"] = "(Ordner fehlt)",
        ["SaveEditorMoved"] = "\"{0}\" auf Platz {1} verschoben.",
        ["SaveEditorRemoved"] = "\"{0}\" aus dem Coursebot entfernt (Dateien bleiben).",
        ["SaveEditorUnlocked"] = "Alle Pilzkostüme freigeschaltet.",
        ["SaveEditorLocked"] = "Alle Pilzkostüme gesperrt.",
        ["SaveEditorCemuRunning"] = "Cemu läuft noch ({0} Prozess(e), PID {1}). Bitte alle Cemu-Fenster schließen, sonst überschreibt Cemu die Änderung. Wird bei jeder Änderung neu geprüft.",
        ["SaveEditorSave"] = "Änderungen speichern",
        ["SaveEditorDiscard"] = "Verwerfen",
        ["SaveEditorSearch"] = "Kostüme suchen...",
        ["SaveEditorUnsaved"] = "ungespeicherte Änderungen",
        ["SaveEditorCostumesSaved"] = "Kostüme gespeichert: {0} von {1} freigeschaltet.",
        ["SaveEditorCostumeHint"] = "Kostüme anhaken und speichern. „Alle freischalten“ und „Alle sperren“ gelten für die Kostüme, die die Suche zeigt. Vor dem Speichern Cemu schließen.",
        ["SaveEditorFtpHint"] = "Änderungen werden auf die Wii U hochgeladen. Schließ vorher Super Mario Maker auf der Konsole, sonst überschreibt es sie.",
        ["CoursebotSwap"] = "Plätze tauschen",
        ["CoursebotHintReplace"] = "Klick ein Level an, um es zu ersetzen, oder einen leeren Platz, um dort eins einzufügen.",
        ["CoursebotHintSwap"] = "Klick ein Level an und dann den Platz, auf den es soll. Belegte Plätze werden getauscht.",
        ["CoursebotEmptySlot"] = "Leerer Platz {0}",
        ["CoursebotNoFreeFolder"] = "Alle 120 Level-Ordner sind belegt.",
        ["CoursebotAddTitle"] = "Level einfügen",
        ["CoursebotAddWarning"] = "\"{0}\" auf Coursebot-Platz {1} einfügen? Dafür wird ein neuer Level-Ordner angelegt und die save.dat angepasst (mit Sicherung).",
        ["CoursebotAdded"] = "\"{0}\" auf Platz {1} eingefügt.",
        ["Add"] = "Einfügen",
        ["CemuRunningTitle"] = "Cemu läuft noch",
        ["CemuRunningMessage"] = "Cemu hält den Spielstand im Speicher und würde die Änderung überschreiben. Es laufen {0} Cemu-Prozess(e):",
        ["CemuKillWarning"] = "Beim Beenden geht alles verloren, was im Spiel noch nicht gespeichert ist.",
        ["CemuKillAll"] = "Alle Cemu-Prozesse beenden",
        ["CemuKillFailed"] = "Cemu ließ sich nicht beenden. Bitte selbst schließen und erneut versuchen.",
        ["WiiUFtpUploadingCourse"] = "Lade {0} auf die Wii U hoch: {1}",
        ["WiiUFtpCourseReplaced"] = "Level auf der Wii U ersetzt ({0}). Sicherung des alten Levels: {1}",
        ["WiiUFtpGameRunningHint"] = "Schließe Super Mario Maker auf der Wii U, bevor du Level änderst, sonst kann das Spiel die Änderungen beim Speichern überschreiben.",
        ["WiiUFtpHost"] = "Host oder IP-Adresse",
        ["WiiUFtpPort"] = "Port",
        ["WiiUFtpUser"] = "Benutzername (optional)",
        ["WiiUFtpPassword"] = "Passwort (nur für diese Sitzung)",
        ["WiiUFtpHint"] = "Braucht einen FTP-Server auf der Konsole (z. B. das ftpiiu-Plugin). FTP überträgt unverschlüsselt, also nur im vertrauenswürdigen Heimnetz nutzen. Das Passwort wird nie gespeichert.",
        ["WiiUFtpConnect"] = "Verbinden und SMM1 suchen",
        ["WiiUFtpTesting"] = "Prüfe die Übertragung mit einer Testdatei...",
        ["WiiUFtpTestOk"] = "Übertragungstest bestanden (64 KB hin und zurück, Hash stimmt)",
        ["WiiUFtpNoHost"] = "Trag die IP der Wii U unter Settings > Wii U FTP ein.",
        ["WiiUFtpConnecting"] = "Verbinde mit {0}:{1}...",
        ["WiiUFtpNoSmm"] = "Verbunden, aber auf der Konsole wurde kein Super-Mario-Maker-Spielstand gefunden.",
        ["WiiUFtpNoSmmAroma"] = "Verbunden, aber der FTP-Server zeigt nur die SD-Karte und das laufende Spiel. In den ftpiiu-Plugin-Einstellungen (L + Unten + Minus auf dem GamePad) \"Allow access to system files\" einschalten oder Super Mario Maker starten und erneut verbinden.",
        ["WiiUFtpSeeLog"] = "Im Log steht jeder geprüfte Ordner.",
        ["WiiUFtpWaiting"] = "Warte auf die Wii U unter {0}:{1}... (Versuch {2})",
        ["WiiUFtpGaveUp"] = "Die Wii U unter {0}:{1} hat {2} Minuten lang nicht geantwortet. Konsole einschalten, FTP-Server starten und unter Einstellungen > Wii U FTP auf Verbinden klicken.",
        ["BackupTitle"] = "Backup",
        ["BackupMode"] = "Backups",
        ["BackupModeManual"] = "Manuell, mit Erinnerung",
        ["BackupModeAuto"] = "Automatisch",
        ["BackupModeOff"] = "Aus",
        ["BackupInterval"] = "Alle (Stunden)",
        ["BackupReminder"] = "Erinnern nach (Tagen)",
        ["BackupKeep"] = "Behalten (Backups)",
        ["BackupFolder"] = "Backup-Ordner",
        ["BackupBrowse"] = "Auswählen...",
        ["BackupOpen"] = "Öffnen",
        ["BackupIncludeCemu"] = "Auch den Cemu-Spielstand sichern (alle Profile)",
        ["BackupHint"] = "Jedes Backup ist eine ZIP-Datei mit den heruntergeladenen Kursen, Kurspaketen, gesicherten Kursen und Datendateien. Wähle einen Ordner in Google Drive oder OneDrive, um die Backups in der Cloud zu haben.",
        ["BackupNow"] = "Jetzt sichern",
        ["BackupLater"] = "Später",
        ["BackupNever"] = "Noch kein Backup.",
        ["BackupLast"] = "Letztes Backup: {0}",
        ["BackupRunning"] = "Sichere... {0}",
        ["BackupDone"] = "Backup fertig: {0} Dateien in {1}",
        ["BackupFailed"] = "Backup nach {0} fehlgeschlagen: {1}",
        ["BackupReminderTitle"] = "Backup",
        ["BackupReminderMessage"] = "Letztes Backup am {0}. Möchtest du deine Kurse und Profile jetzt sichern?",
        ["BackupReminderNever"] = "Von deinen Kursen und Profilen gibt es noch kein Backup. Jetzt sichern?",
        ["BackupDoneDrive"] = "Backup fertig: {0} Dateien in {1}, auch auf Google Drive hochgeladen",
        ["DriveTitle"] = "Google Drive",
        ["DriveHint"] = "Lädt jedes Backup in den Ordner „SMM1 Level Downloader Backups“ in deinem Google Drive hoch. Die App sieht nur Dateien, die sie selbst angelegt hat. Die Anmeldung bleibt auf diesem Computer, und Backups gehen direkt von hier zu Google.",
        ["DriveUpload"] = "Jedes Backup auf Google Drive hochladen",
        ["DriveConnect"] = "Google Drive verbinden",
        ["DriveDisconnect"] = "Trennen",
        ["DriveCancel"] = "Abbrechen",
        ["DriveWaiting"] = "Warte auf deine Anmeldung im Browser...",
        ["DriveNotConnected"] = "Nicht verbunden",
        ["DriveConnected"] = "Verbunden: {0}",
        ["DriveBrowserDone"] = "Angemeldet. Du kannst diesen Tab schließen und zum SMM1 Level Downloader zurückgehen.",
        ["DriveFailed"] = "Google Drive: {0}",
        ["DriveExpired"] = "Die Anmeldung bei Google Drive ist nicht mehr gültig. Bitte verbinde Google Drive neu.",
        ["DriveUploading"] = "Lade auf Google Drive hoch... {0}",
        ["DriveDownloading"] = "Lade von Google Drive... {0}",
        ["DriveListing"] = "Suche Backups in Google Drive...",
        ["DriveEmpty"] = "In Google Drive gibt es noch keine Backups.",
        ["RestoreFile"] = "Backup wiederherstellen...",
        ["RestoreDrive"] = "Von Google Drive wiederherstellen...",
        ["RestoreTitle"] = "Backup wiederherstellen",
        ["RestorePick"] = "Welches Backup soll wiederhergestellt werden?",
        ["RestoreNext"] = "Weiter",
        ["RestoreNow"] = "Wiederherstellen und neu starten",
        ["RestoreMessage"] = "Backup vom {0} mit {1} Dateien.\n\nEs ersetzt deine Einstellungen und Level-Listen durch die aus dem Backup. Später heruntergeladene Level behalten ihre Dateien, verschwinden aber aus der Liste. Dein jetziger Stand wird vorher gesichert, danach startet die App neu.",
        ["RestoreCemu"] = "Auch den Cemu-Spielstand wiederherstellen (überschreibt den jetzigen)",
        ["RestoreCloseCemu"] = "Bitte schließe zuerst Cemu.",
        ["RestoreInvalid"] = "Diese Datei ist kein Backup des SMM1 Level Downloaders.",
        ["RestorePreparing"] = "Bereite das Backup vor...",
        ["RestoreDone"] = "Wiederhergestellt: {0} ({1} Dateien)",
        ["RestoreFailed"] = "Wiederherstellen fehlgeschlagen: {0}",
        ["WiiUFtpFound"] = "{0} SMM1-Spielstand/-stände gefunden: {1}",
        ["WiiUFtpFailed"] = "Wii U FTP: {0}",
        ["WiiUFtpLoading"] = "Lade {0} von der Wii U: {1}",
        ["WiiUFtpLoaded"] = "{0} Level von der Wii U geladen ({1}).",
        ["WiiUFtpUploading"] = "Lade save.dat auf die Wii U hoch ({0})...",
        ["WiiUFtpSaveNotFound"] = "Kein Wii-U-Spielstand geladen",
        ["WiiUFtpSetupInstructions"] = "Starte einen FTP-Server auf der gemoddeten Wii U, trag ihre IP unter Settings > Wii U FTP ein und drück Refresh. SMM1 wird automatisch gefunden; bei mehreren Benutzern oder Regionen wählst du den Spielstand im Dropdown.",
        ["SaveEditorBackup"] = "Sicherung",
        ["CemuSlotsUsed"] = "{0} von {1} Level-Slots belegt",
        ["UseProxy"] = "Proxy fuer Downloads verwenden",
        ["OpenProxyFile"] = "Proxy-Datei oeffnen",
        ["ApiEndpoint"] = "API-Endpunkt",
        ["SaveSettings"] = "Einstellungen speichern",
        ["ResetSettings"] = "Einstellungen zuruecksetzen",
        ["RefreshAllDownloadedData"] = "Alle geladenen Leveldaten aktualisieren",
        ["ChangeNotes"] = "Aenderungen",
        ["ChangeNotesDescription"] = "Release Notes von GitHub, neueste zuerst.",
        ["ShowPrereleaseChangeNotes"] = "Pre-Releases anzeigen",
        ["ChangeNotesLoading"] = "Aenderungen werden geladen...",
        ["ChangeNotesLoaded"] = "{0} von {1} Release Notes werden angezeigt.",
        ["ChangeNotesEmpty"] = "Keine Aenderungen geladen.",
        ["ChangeNotesLoadFailed"] = "Aenderungen konnten nicht geladen werden: {0}",
        ["ApiChecking"] = "API: Pruefe",
        ["ApiOnline"] = "API: Online",
        ["ApiOffline"] = "API: Offline",
        ["ArchiveChecking"] = "Archive.org: Pruefe",
        ["ArchiveOnline"] = "Archive.org: Online",
        ["ArchiveOffline"] = "Archive.org: Offline",
        ["UpdateAvailable"] = "Update verfuegbar",
        ["InstallUpdate"] = "Update installieren",
        ["OpenReleasePage"] = "Release-Seite oeffnen",
        ["DownloadingUpdate"] = "Update {0} wird geladen...",
        ["UpdateHashMismatch"] = "Das geladene Update stimmt nicht mit dem erwarteten SHA-256-Hash ueberein.",
        ["UpdateExecutableMissing"] = "Die laufende Programmdatei konnte nicht ermittelt werden.",
        ["UpdateRestarting"] = "Update geladen. Neustart zur Installation...",
        ["Version"] = "Version",
        ["SettingsSaved"] = "Einstellungen gespeichert.",
        ["SettingsReset"] = "Einstellungen zurueckgesetzt.",
        ["CreditsTitle"] = "Information",
        ["CreditsDescription"] = "Dies ist ein fanmade Level-Downloader fuer Super Mario Maker 1.",
        ["CreditsArchive"] = "Er nutzt gespeicherte Level aus der Wayback Machine (archive.org).",
        ["CreditsDatabase"] = "Die Levelliste ist in einer Datenbank indexiert, damit Level gesucht werden koennen.",
        ["CreditsNintendo"] = "Super Mario Maker, Mario und alle zugehoerigen Nintendo-Assets gehoeren Nintendo.",
        ["CreditsAbout"] = "Credits",
        ["ToolCreator"] = "Creator of this Tool",
        ["SupportTitle"] = "Projekt unterstuetzen",
        ["SupportDescription"] = "Wenn du bei Serverkosten oder Development Progress helfen moechtest, kannst du das Projekt auf Ko-fi oder GitHub Sponsors unterstuetzen.",
        ["SupportNoBenefits"] = "Support ist komplett freiwillig und schaltet keine Extra-Benefits frei.",
        ["Donate"] = "Unterstützen",
        ["DonateKofiHint"] = "Einmalig oder monatlich, ohne Account",
        ["DonateSponsorsHint"] = "Direkt ueber deinen GitHub-Account unterstuetzen",
        ["CourseViewerCredit"] = "Course Viewer fuer die Level-Anzeige",
        ["PalmettoCredit"] = "Verbesserungen am Level Viewer und Ideen",
        ["NobleD4Credit"] = "Verbesserte Level-Informationen (MARIO-MAKER-D4TA-EDITOR)",
        ["CreditsContributors"] = "Mitwirkende",
        ["SpriteRipsTitle"] = "Sprite-Rips",
        ["SpriteRipsDescription"] = "Sprite-Sheets von The Spriters Resource, genutzt fuer den Course Viewer und die Level-Stil-Anzeige:",
        ["SpriteRipLine"] = "{0}: gerippt von {1}",
        ["SpriteRipBackgrounds"] = "Hintergruende (SMB1, SMB3, SMW)",
        ["SpriteRipCourseStyles"] = "Level-Stil-Icons",
        ["SpriteRipGameStyles"] = "Spielstil-Icons",
        ["SpecialThanksTitle"] = "Special Thanks",
        ["SpecialThanks"] = "Special Thanks an James M***, der das Projekt wieder in den Fokus gerueckt hat und wodurch dieser Rework endlich losging.",
        ["CreditsFeedback"] = "Feedback oder Hilfeanfragen sind jederzeit willkommen.",
        ["PrereleaseWarningTitle"] = "Prerelease-Version",
        ["PrereleaseWarningMessage"] = "Dies ist eine Prerelease-Version. Es koennen Bugs auftreten. Wenn du Bugs findest, melde dich gerne bei mir auf Discord: nintendo_switch.",
        ["ReleaseCandidateWarningTitle"] = "Release Candidate",
        ["ReleaseCandidateWarningMessage"] = "Dies ist ein Release Candidate. Er sollte nahe an einer stabilen Version sein, aber es koennen weiterhin Bugs auftreten. Wenn du Fehler findest, melde sie bitte auf GitHub oder kontaktiere mich auf Discord: nintendo_switch.",
        ["DontShowAgain"] = "Nicht erneut anzeigen"
    };

    private sealed record ReleaseUpdateInfo(
        string? TagName,
        string? HtmlUrl,
        string? AssetName,
        string? AssetDownloadUrl,
        string? Sha256);

    private sealed class ReleaseNoteEntry
    {
        public string Title { get; init; } = "";
        public string Body { get; init; } = "";
        public bool IsPrerelease { get; init; }
        public DateTimeOffset PublishedAt { get; init; }
        public string PublishedText { get; init; } = "";
    }

    private sealed class DownloadState
    {
        public bool IsDownloading { get; set; }
        public bool IsDownloaded { get; set; }
        public string ProgressText { get; set; } = "";
    }
}

public sealed class LoadMoreSearchResultsItem : INotifyPropertyChanged
{
    private string _text = "";
    private bool _isEnabled;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value)
            {
                return;
            }

            _text = value;
            OnPropertyChanged(nameof(Text));
        }
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
            {
                return;
            }

            _isEnabled = value;
            OnPropertyChanged(nameof(IsEnabled));
        }
    }

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
