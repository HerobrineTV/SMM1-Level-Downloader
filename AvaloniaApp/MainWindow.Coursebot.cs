using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Coursebot tab (Cemu or a modded Wii U over FTP as source, grid in game order) and the Save Editor
/// tab (Mystery Mushroom costumes, editor parts and options). All writes go through <see cref="SmmSaveFile"/>, which backs
/// up save.dat first and fixes its checksum.
/// </summary>
public partial class MainWindow
{
    private readonly ObservableCollection<CostumeUnlock> _costumes = [];
    private readonly ObservableCollection<CostumeUnlock> _parts = [];
    private readonly ObservableCollection<CostumeUnlock> _visibleCostumes = [];
    private List<WiiUSaveProfile> _ftpProfiles = [];
    private WiiUFtpClient? _ftpClient;
    private string? _ftpRemoteSaveHash;
    private string _coursebotProfilePath = "";
    private bool _coursebotSwapMode;
    private int? _pendingNewSlotPosition;
    private bool _costumesDirty;
    private bool _isLoadingCostumes;
    private bool _isLoadingCoursebotSource;
    private bool _ftpBusy;
    private bool _coursebotUiLoaded;
    private bool _lastFtpUnreachable;
    private bool _ftpAutoConnectDone;
    private CancellationTokenSource? _ftpAutoConnectCts;
    private static readonly TimeSpan FtpAutoConnectWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan FtpAutoConnectInterval = TimeSpan.FromSeconds(10);

    private bool IsFtpSource => GetCoursebotSource() == "ftp";

    private void InitializeCoursebot()
    {
        CoursebotItemsControl.ItemsSource = _coursebotCells;
        CoursebotHiddenItemsControl.ItemsSource = _coursebotHiddenCells;
        CostumeItemsControl.ItemsSource = _visibleCostumes;

        _isLoadingCoursebotSource = true;
        CoursebotSourceComboBox.SelectedIndex = _settings.CoursebotSource == "ftp" ? 1 : 0;
        _isLoadingCoursebotSource = false;

        WiiUFtpHostTextBox.Text = _settings.WiiUFtp.Host;
        WiiUFtpPortUpDown.Value = _settings.WiiUFtp.Port;
        WiiUFtpUserTextBox.Text = _settings.WiiUFtp.User;
        _coursebotUiLoaded = true;
        ApplyCoursebotView();
    }

    private string GetCoursebotSource() =>
        (CoursebotSourceComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "cemu";

    private void SaveCoursebotSettingsFromUi()
    {
        // Before InitializeCoursebot filled the fields they are empty; reading them would wipe the saved connection.
        if (!_coursebotUiLoaded)
        {
            return;
        }

        _settings.CoursebotSource = GetCoursebotSource();
        _settings.WiiUFtp.Host = WiiUFtpHostTextBox.Text?.Trim() ?? "";
        _settings.WiiUFtp.Port = (int)(WiiUFtpPortUpDown.Value ?? 21);
        _settings.WiiUFtp.User = WiiUFtpUserTextBox.Text?.Trim() ?? "";
    }

    // ---- Source and view ------------------------------------------------------------------------

    private void CoursebotSourceComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingCoursebotSource)
        {
            return;
        }

        SaveSettingsFromUi();
        _store.SaveSettings(_settings);
        RefreshCemuLevels();
    }

    private void CoursebotSwapToggle_OnChanged(object? sender, RoutedEventArgs e)
    {
        _coursebotSwapMode = CoursebotSwapToggle.IsChecked == true;
        SelectCoursebotCell(null);
        ApplyCoursebotView();
    }

    private void ApplyCoursebotView()
    {
        var hasSave = _saveFile != null;
        CoursebotGridPanel.IsVisible = hasSave;
        CemuEmptyPanel.IsVisible = !hasSave;
        CoursebotActionsPanel.IsVisible = hasSave;
        SaveEditorRemoveButton.IsVisible = _coursebotSwapMode;
        SaveEditorHint.Text = T(_coursebotSwapMode ? "CoursebotHintSwap" : "CoursebotHintReplace");
    }
    /// <summary>Shows a profile folder (a Cemu profile or the local FTP mirror) in cards and grid.</summary>
    private void ShowCoursebotFolder(string profilePath, string? cemuDirectory)
    {
        _coursebotProfilePath = profilePath;
        var levels = string.IsNullOrWhiteSpace(profilePath)
            ? []
            : _cemuSaveService.LoadLevels(profilePath).Select(EnrichCemuLevelWithSavedMetadata).ToList();
        _cemuNodes.Clear();
        foreach (var level in levels)
        {
            _cemuNodes.Add(ToCemuNode(level));
        }

        UpdateCemuTabEmptyState(cemuDirectory);
        KeepOrResetCemuLevelPage();
        _ = LoadCemuCardDetailsAsync(_cemuNodes.ToList());
        LoadSaveEditor();
        ApplyCoursebotView();
    }

    // ---- Wii U FTP ------------------------------------------------------------------------------

    private WiiUFtpClient? CreateFtpClient()
    {
        SaveCoursebotSettingsFromUi();
        var settings = _settings.WiiUFtp;
        if (string.IsNullOrWhiteSpace(settings.Host))
        {
            return null;
        }

        if (_ftpClient == null || _ftpClient.Host != settings.Host || _ftpClient.Port != settings.Port)
        {
            _ftpClient = new WiiUFtpClient(settings.Host, settings.Port, settings.User, WiiUFtpPasswordTextBox.Text);
        }

        return _ftpClient;
    }

    private WiiUSaveProfile? SelectedFtpProfile =>
        _ftpProfiles.FirstOrDefault(profile => profile.Key == _settings.WiiUFtp.Profile) ?? _ftpProfiles.FirstOrDefault();

    private string GetFtpMirrorPath(WiiUSaveProfile profile) =>
        profile.Storage.Length == 0
            ? Path.Combine(_paths.DataDirectory, "WiiUFtp", profile.TitleId, profile.User)
            : Path.Combine(_paths.DataDirectory, "WiiUFtp", profile.Storage.Replace(' ', '-'), profile.TitleId, profile.User);

    private async void WiiUFtpConnectButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _ftpAutoConnectCts?.Cancel(); // a manual connect replaces the waiting at startup
        _ftpClient = null; // pick up a changed password
        if (await FindFtpProfilesAsync() && IsFtpSource)
        {
            RefreshCemuLevels();
        }
    }

    /// <summary>
    /// Startup only: keeps trying to reach the console for a while (it may still be booting or the FTP plugin not
    /// started yet). Gives up after <see cref="FtpAutoConnectWindow"/>; then the user connects under Settings.
    /// Stops at once when the console answers but has no save, since waiting won't change that.
    /// </summary>
    private async Task<bool> AutoConnectFtpAsync()
    {
        _ftpAutoConnectCts?.Cancel();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _ftpAutoConnectCts = cts;
        var started = DateTime.UtcNow;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                SetStatus(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpWaiting"),
                    _settings.WiiUFtp.Host, _settings.WiiUFtp.Port, attempt));
                if (await FindFtpProfilesAsync())
                {
                    return true;
                }

                if (!_lastFtpUnreachable || cts.IsCancellationRequested)
                {
                    return false;
                }

                if (DateTime.UtcNow - started >= FtpAutoConnectWindow)
                {
                    var gaveUp = string.Format(CultureInfo.InvariantCulture, T("WiiUFtpGaveUp"),
                        _settings.WiiUFtp.Host, _settings.WiiUFtp.Port, (int)FtpAutoConnectWindow.TotalMinutes);
                    AppLog.Info(gaveUp, "WiiU FTP");
                    WiiUFtpStatusText.Text = gaveUp;
                    SetStatus(gaveUp);
                    return false;
                }

                await Task.Delay(FtpAutoConnectInterval, cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_ftpAutoConnectCts, cts))
            {
                _ftpAutoConnectCts = null;
            }
        }
    }

    private void WiiUFtpProfileComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingCemuProfiles || WiiUFtpProfileComboBox.SelectedItem is not WiiUSaveProfile profile)
        {
            return;
        }

        _settings.WiiUFtp.Profile = profile.Key;
        _store.SaveSettings(_settings);
        if (IsFtpSource)
        {
            // Refreshing refills this combo box; Avalonia throws when that happens inside its SelectionChanged.
            Dispatcher.UIThread.Post(RefreshCemuLevels);
        }
    }

    /// <summary>Connects and lists SMM1 saves on the console. Fills both profile dropdowns.</summary>
    private async Task<bool> FindFtpProfilesAsync()
    {
        var client = CreateFtpClient();
        if (client == null)
        {
            WiiUFtpStatusText.Text = T("WiiUFtpNoHost");
            return false;
        }

        _store.SaveSettings(_settings);
        _lastFtpUnreachable = false;
        WiiUFtpStatusText.Text = string.Format(CultureInfo.InvariantCulture, T("WiiUFtpConnecting"), client.Host, client.Port);
        WiiUFtpConnectButton.IsEnabled = false;
        try
        {
            var search = await client.FindSmmSavesAsync(_lifetimeCts.Token);
            _ftpProfiles = search.Profiles.ToList();
            FillFtpProfileLists();
            var report = string.Join(Environment.NewLine, search.Report.Select(line => "  " + line));
            if (_ftpProfiles.Count == 0)
            {
                AppLog.Warning($"No SMM1 save found over FTP on {client.Host}:{client.Port}. Checked:{Environment.NewLine}{report}", "WiiU FTP");
                WiiUFtpStatusText.Text = T(search.LooksLikeRestrictedAroma ? "WiiUFtpNoSmmAroma" : "WiiUFtpNoSmm")
                                         + " " + T("WiiUFtpSeeLog");
                return false;
            }

            AppLog.Info($"Found {_ftpProfiles.Count} SMM1 save(s) over FTP on {client.Host}:{client.Port}:{Environment.NewLine}{report}", "WiiU FTP");

            // Round-trip a test file with a hash check before anything real is written.
            WiiUFtpStatusText.Text = T("WiiUFtpTesting");
            await client.VerifyTransferAsync(SelectedFtpProfile!, _lifetimeCts.Token);
            WiiUFtpStatusText.Text = string.Format(CultureInfo.InvariantCulture, T("WiiUFtpFound"), _ftpProfiles.Count,
                string.Join(", ", _ftpProfiles.Select(profile => profile.DisplayName))) + "  ·  " + T("WiiUFtpTestOk");
            return true;
        }
        catch (Exception ex)
        {
            _lastFtpUnreachable = WiiUFtpClient.IsUnreachable(ex);
            AppLog.Warning($"Wii U FTP search on {client.Host}:{client.Port} failed: {ex.Message}", "WiiU FTP", ex);
            WiiUFtpStatusText.Text = string.Format(CultureInfo.InvariantCulture, T("WiiUFtpFailed"), ex.Message);
            return false;
        }
        finally
        {
            WiiUFtpConnectButton.IsEnabled = true;
        }
    }

    private void FillFtpProfileLists()
    {
        _isLoadingCemuProfiles = true;
        try
        {
            var selected = SelectedFtpProfile;
            if (WiiUFtpProfileComboBox.ItemsSource is not IEnumerable<WiiUSaveProfile> shown || !shown.SequenceEqual(_ftpProfiles))
            {
                WiiUFtpProfileComboBox.ItemsSource = _ftpProfiles.ToList();
            }

            WiiUFtpProfileComboBox.SelectedItem = selected;
            WiiUFtpProfileComboBox.IsEnabled = _ftpProfiles.Count > 1;
            if (IsFtpSource)
            {
                if (!ProfileComboBox.Items.OfType<WiiUSaveProfile>().SequenceEqual(_ftpProfiles) ||
                    ProfileComboBox.Items.Count != _ftpProfiles.Count)
                {
                    ProfileComboBox.Items.Clear();
                    foreach (var profile in _ftpProfiles)
                    {
                        ProfileComboBox.Items.Add(profile);
                    }
                }

                ProfileComboBox.SelectedItem = selected;
            }
        }
        finally
        {
            _isLoadingCemuProfiles = false;
        }
    }

    /// <summary>Downloads the selected console save into the local mirror and shows it.</summary>
    private async Task RefreshFtpCoursebotAsync()
    {
        if (_ftpBusy)
        {
            return;
        }

        _ftpBusy = true;
        RefreshCemuButton.IsEnabled = false;
        try
        {
            // The first load after start waits for the console; later refreshes try once.
            var firstLoad = !_ftpAutoConnectDone;
            _ftpAutoConnectDone = true;
            if (_ftpProfiles.Count == 0 && !await (firstLoad ? AutoConnectFtpAsync() : FindFtpProfilesAsync()))
            {
                ShowCoursebotFolder("", null);
                return;
            }

            FillFtpProfileLists();
            var profile = SelectedFtpProfile!;
            var client = CreateFtpClient()!;
            var mirror = GetFtpMirrorPath(profile);
            var progress = new Progress<string>(text =>
                SetStatus(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpLoading"), profile.DisplayName, text)));
            SetStatus(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpLoading"), profile.DisplayName, "save.dat"));
            _ftpRemoteSaveHash = await client.MirrorProfileAsync(profile, mirror, progress, _lifetimeCts.Token);
            ShowCoursebotFolder(mirror, null);
            SetStatus(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpLoaded"), _cemuNodes.Count, profile.DisplayName));
        }
        catch (Exception ex)
        {
            ShowCoursebotFolder("", null);
            ReportError(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpFailed"), ex.Message), ex);
        }
        finally
        {
            _ftpBusy = false;
            RefreshCemuButton.IsEnabled = true;
        }
    }

    // ---- Coursebot grid -------------------------------------------------------------------------

    /// <summary>Reads save.dat of the current Coursebot source and builds the grid and the costume list.</summary>
    private void LoadSaveEditor(string? status = null)
    {
        _coursebotCells.Clear();
        _coursebotHiddenCells.Clear();
        SelectCoursebotCell(null);
        _saveFile = null;
        var profilePath = _coursebotProfilePath;
        var hasSave = !string.IsNullOrWhiteSpace(profilePath) && File.Exists(Path.Combine(profilePath, "save.dat"));
        SetSaveEditorEnabled(hasSave);
        if (!hasSave)
        {
            CoursebotStatusText.Text = T("SaveEditorNoSave");
            SaveEditorStatusText.Text = T("SaveEditorNoSave");
            CoursebotHiddenPanel.IsVisible = false;
            LoadCostumes();
            return;
        }

        try
        {
            _saveFile = SmmSaveFile.Load(profilePath, Path.Combine(_paths.BackuppedDirectory, "SaveBackups"));
        }
        catch (Exception ex)
        {
            SetSaveEditorEnabled(false);
            CoursebotStatusText.Text = $"save.dat: {ex.Message}";
            SaveEditorStatusText.Text = CoursebotStatusText.Text;
            LoadCostumes();
            return;
        }

        var folders = GetCourseFolderIndexes(profilePath);
        for (var position = 0; position < SmmSaveFile.SlotCount; position++)
        {
            _coursebotCells.Add(CreateCoursebotCell(profilePath, position, _saveFile.GetFolderAt(position)));
        }

        foreach (var folder in folders.Order().Where(folder => _saveFile.GetPosition(folder) == null))
        {
            _coursebotHiddenCells.Add(CreateCoursebotCell(profilePath, -1, folder));
        }

        CoursebotHiddenPanel.IsVisible = _coursebotHiddenCells.Count > 0;
        var used = _coursebotCells.Count(cell => cell.HasCourse);
        CoursebotStatusText.Text = status ?? string.Format(
            CultureInfo.InvariantCulture,
            T("SaveEditorSummary"),
            used,
            SmmSaveFile.SlotCount,
            _coursebotHiddenCells.Count);
        SaveEditorStatusText.Tag = status == null ? null : "message";
        SaveEditorStatusText.Text = status ?? (IsFtpSource ? T("SaveEditorFtpHint") : GetSaveEditorSectionHint());
        LoadCostumes();
    }

    private void SetSaveEditorEnabled(bool enabled)
    {
        SaveEditorUnlockButton.IsEnabled = enabled;
        SaveEditorLockButton.IsEnabled = enabled;
        SaveEditorRemoveButton.IsEnabled = false;
    }

    private static HashSet<int> GetCourseFolderIndexes(string profilePath) =>
        Directory.EnumerateDirectories(profilePath, "course*")
            .Select(Path.GetFileName)
            .Where(name => name != null &&
                           name.Length == 9 &&
                           File.Exists(Path.Combine(profilePath, name, "course_data.cdt")))
            .Select(name => int.TryParse(name!.AsSpan(6), out var index) ? index : -1)
            .Where(index => index is >= 0 and < SmmSaveFile.SlotCount)
            .ToHashSet();

    private CoursebotCell CreateCoursebotCell(string profilePath, int position, int? folder)
    {
        if (folder is not { } index)
        {
            return new CoursebotCell { Position = position };
        }

        var folderPath = Path.Combine(profilePath, $"course{index:000}");
        var node = _cemuNodes.FirstOrDefault(candidate =>
            string.Equals(candidate.Level?.Folder, folderPath, StringComparison.OrdinalIgnoreCase));
        return new CoursebotCell
        {
            Position = position,
            FolderIndex = index,
            Node = node,
            Name = node?.DisplayName ?? (Directory.Exists(folderPath) ? $"course{index:000}" : T("SaveEditorMissingFolder")),
            Thumbnail = node?.Thumbnail as Bitmap ?? _thumbnailLoader.LoadMainCourseThumbnail(folderPath)
        };
    }

    private void SelectCoursebotCell(CoursebotCell? cell)
    {
        if (_selectedCoursebotCell != null)
        {
            _selectedCoursebotCell.IsSelected = false;
        }

        _selectedCoursebotCell = cell;
        if (cell != null)
        {
            cell.IsSelected = true;
        }

        SaveEditorRemoveButton.IsEnabled = cell is { HasCourse: true, Position: >= 0 };
    }

    private void CoursebotCell_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not CoursebotCell cell)
        {
            return;
        }

        if (!_coursebotSwapMode)
        {
            OpenCoursebotSlot(cell);
            return;
        }

        var selected = _selectedCoursebotCell;
        if (selected == null || ReferenceEquals(selected, cell))
        {
            SelectCoursebotCell(selected == null && cell.HasCourse ? cell : null);
            return;
        }

        if (cell.Position < 0)
        {
            // Clicked a course outside the Coursebot: pick that one instead.
            SelectCoursebotCell(cell);
            return;
        }

        var folder = selected.FolderIndex!.Value;
        _ = ApplySaveEditAsync(
            save => save.MoveToPosition(folder, cell.Position),
            () => string.Format(CultureInfo.InvariantCulture, T("SaveEditorMoved"), selected.Name, cell.Position + 1));
    }

    /// <summary>Default click: a course opens its replace page, an empty slot opens it for a new course.</summary>
    private void OpenCoursebotSlot(CoursebotCell cell)
    {
        if (cell.Node != null)
        {
            _pendingNewSlotPosition = null;
            OpenCemuReplacePage(cell.Node);
            return;
        }

        if (!cell.IsEmpty || _saveFile == null)
        {
            return;
        }

        // The slot gets the lowest course folder that neither exists nor is listed in save.dat.
        var used = GetCourseFolderIndexes(_coursebotProfilePath);
        var free = Enumerable.Range(0, SmmSaveFile.SlotCount)
            .FirstOrDefault(index => !used.Contains(index) &&
                                     _saveFile.GetPosition(index) == null &&
                                     !Directory.Exists(Path.Combine(_coursebotProfilePath, $"course{index:000}")), -1);
        if (free < 0)
        {
            SetStatus(T("CoursebotNoFreeFolder"));
            return;
        }

        var name = string.Format(CultureInfo.InvariantCulture, T("CoursebotEmptySlot"), cell.Position + 1);
        var level = new LevelInfo { Name = name, Folder = Path.Combine(_coursebotProfilePath, $"course{free:000}") };
        _pendingNewSlotPosition = cell.Position;
        OpenCemuReplacePage(new SavedLevelNode { DisplayName = name, Level = level });
    }

    /// <summary>
    /// Writes the chosen course into a new folder and puts it on the slot in save.dat. Cemu is checked first,
    /// and save.dat is backed up by <see cref="SmmSaveFile"/>.
    /// </summary>
    private async Task AddCourseToEmptySlotAsync(LevelInfo slotLevel, int position, string replacementFolder)
    {
        var replacement = _selectedCemuReplacementLevel!;
        var confirmed = await ShowConfirmDialogAsync(
            T("CoursebotAddTitle"),
            string.Format(CultureInfo.InvariantCulture, T("CoursebotAddWarning"), replacement.Name, position + 1) + FtpGameRunningNote(),
            T("Add"),
            T("Cancel"));
        var ftp = IsFtpSource;
        if (!confirmed || (!ftp && !await EnsureCemuClosedAsync()))
        {
            return;
        }

        try
        {
            _standardSoundService.EnsureCourseSoundFile(replacementFolder);
            _cemuSaveService.CreateCourse(slotLevel.Folder, replacementFolder);
            var folderName = Path.GetFileName(slotLevel.Folder);
            var folderIndex = int.Parse(folderName.AsSpan(6), CultureInfo.InvariantCulture);
            if (ftp)
            {
                // Course files first, then save.dat: a course folder that save.dat doesn't list yet is harmless.
                try
                {
                    await UploadFtpCourseFolderAsync(slotLevel.Folder);
                }
                catch
                {
                    Directory.Delete(slotLevel.Folder, recursive: true); // keep the mirror equal to the console
                    throw;
                }
            }

            await ApplySaveEditAsync(
                save => save.MoveToPosition(folderIndex, position),
                () => string.Format(CultureInfo.InvariantCulture, T("CoursebotAdded"), replacement.Name, position + 1));
            _pendingNewSlotPosition = null;
            ReloadCoursebotAfterCourseChange();
            LoadSavedLevels();
            var node = _cemuNodes.FirstOrDefault(candidate =>
                string.Equals(candidate.Level?.Folder, slotLevel.Folder, StringComparison.OrdinalIgnoreCase));
            if (node != null)
            {
                OpenCemuReplacePage(node);
            }
        }
        catch (Exception ex)
        {
            ReportError(ex.Message, ex);
        }
    }

    /// <summary>Extra line for confirm dialogs that write to the console.</summary>
    private string FtpGameRunningNote() => IsFtpSource ? "\n\n" + T("WiiUFtpGameRunningHint") : "";

    /// <summary>Reloads the Coursebot from disk after a course changed; for FTP from the mirror, without a new download.</summary>
    private void ReloadCoursebotAfterCourseChange()
    {
        if (IsFtpSource && SelectedFtpProfile is { } profile)
        {
            ShowCoursebotFolder(GetFtpMirrorPath(profile), null);
            return;
        }

        RefreshCemuLevels();
    }

    /// <summary>Uploads one course folder of the local mirror to the same folder on the console.</summary>
    private async Task UploadFtpCourseFolderAsync(string folder)
    {
        var profile = SelectedFtpProfile ?? throw new InvalidOperationException(T("WiiUFtpNoSmm"));
        var client = CreateFtpClient() ?? throw new InvalidOperationException(T("WiiUFtpNoHost"));
        var folderName = Path.GetFileName(folder);
        var progress = new Progress<string>(file =>
            SetStatus(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpUploadingCourse"), folderName, file)));
        await client.UploadCourseAsync(profile, folderName, folder, progress, _lifetimeCts.Token);
        AppLog.Info($"Uploaded {folderName} to {profile.RemotePath} on {client.Host}.", "WiiU FTP");
    }

    /// <summary>
    /// Wii U version of replacing a course: backs up and replaces the course in the local mirror, uploads it, and
    /// puts the mirror back if the upload fails. save.dat stays as it is (same folder, same slot).
    /// </summary>
    private async Task ReplaceFtpCourseAsync(LevelInfo consoleLevel, LevelInfo replacement, string replacementFolder)
    {
        var folder = consoleLevel.Folder;
        string? backupFolder = null;
        try
        {
            _standardSoundService.EnsureCourseSoundFile(replacementFolder);
            backupFolder = _cemuSaveService.BackupAndReplace(consoleLevel, replacement, replacementFolder);
            await UploadFtpCourseFolderAsync(folder);
        }
        catch (Exception ex)
        {
            if (backupFolder != null)
            {
                RestoreFolder(backupFolder, folder);
                try
                {
                    // Some files may already be on the console: put the old course back there too.
                    await UploadFtpCourseFolderAsync(folder);
                }
                catch (Exception restoreError)
                {
                    AppLog.Warning($"Could not put {folder} back on the console: {restoreError.Message}", "WiiU FTP", restoreError);
                }
            }

            ReportError(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpFailed"), ex.Message), ex);
            return;
        }

        _thumbnailLoader.InvalidateCourseThumbnail(folder);
        _thumbnailLoader.InvalidateCourseThumbnail(backupFolder);
        ReloadCoursebotAfterCourseChange();
        LoadSavedLevels();
        var node = _cemuNodes.FirstOrDefault(candidate =>
            string.Equals(candidate.Level?.Folder, folder, StringComparison.OrdinalIgnoreCase));
        if (node?.Level != null)
        {
            _selectedCemuNode = node;
            OpenCemuLevelPage(node.Level);
            LoadCemuReplaceResults(CemuReplaceSearchTextBox.Text?.Trim() ?? "");
        }

        SetStatus(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpCourseReplaced"),
            SelectedFtpProfile?.DisplayName ?? "", backupFolder));
    }

    /// <summary>Makes <paramref name="target"/> an exact copy of the files in <paramref name="source"/> again.</summary>
    private static void RestoreFolder(string source, string target)
    {
        foreach (var file in Directory.GetFiles(target))
        {
            File.Delete(file);
        }

        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        }
    }

    private void SaveEditorRemoveButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedCoursebotCell is { FolderIndex: { } folder } cell)
        {
            _ = ApplySaveEditAsync(
                save => save.RemoveFromCoursebot(folder),
                () => string.Format(CultureInfo.InvariantCulture, T("SaveEditorRemoved"), cell.Name));
        }
    }

    // ---- Unlocks (costumes, editor parts) and options --------------------------------------------

    private enum SaveEditorSection
    {
        Costumes,
        Parts,
        Options
    }

    private SaveEditorSection CurrentSaveEditorSection =>
        (SaveEditorSection)Math.Max(0, SaveEditorSectionStrip.SelectedIndex);

    /// <summary>The checkbox list of the current section (costumes or parts).</summary>
    private ObservableCollection<CostumeUnlock> CurrentUnlockList =>
        CurrentSaveEditorSection == SaveEditorSection.Parts ? _parts : _costumes;

    /// <summary>Reads costumes, parts and options from the loaded save into the editor (drops unsaved edits).</summary>
    private void LoadCostumes()
    {
        _isLoadingCostumes = true;
        try
        {
            _costumes.Clear();
            _parts.Clear();
            if (_saveFile != null)
            {
                for (var bit = 0; bit < CostumeUnlock.Names.Length; bit++)
                {
                    _costumes.Add(new CostumeUnlock
                    {
                        Bit = bit,
                        Name = CostumeUnlock.Names[bit],
                        IsUnlocked = _saveFile.IsCostumeUnlocked(bit)
                    });
                }

                var unlockedParts = _saveFile.GetUnlockedParts();
                var german = string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
                foreach (var part in EditorPart.All)
                {
                    var name = german ? part.German : part.English;
                    _parts.Add(new CostumeUnlock
                    {
                        Bit = part.Id,
                        Name = name,
                        LabelText = name,
                        IsUnlocked = unlockedParts.Contains(part.Id)
                    });
                }

                SaveEditorControlsComboBox.SelectedIndex = _saveFile.JumpDashControls ? 1 : 0;
                SaveEditor3DAudioCheckBox.IsChecked = _saveFile.GamePad3DAudio;
                SaveEditorNotifyOthersCheckBox.IsChecked = _saveFile.NotifyOtherCreators;
                SaveEditorNotifyMineCheckBox.IsChecked = _saveFile.NotifyMyCourses;
            }

            ApplyCostumeFilter();
        }
        finally
        {
            _isLoadingCostumes = false;
        }

        SetCostumesDirty(false);
    }

    private void ApplyCostumeFilter()
    {
        var section = CurrentSaveEditorSection;
        var isList = section != SaveEditorSection.Options;
        SaveEditorListScrollViewer.IsVisible = isList;
        SaveEditorOptionsPanel.IsVisible = !isList;
        SaveEditorSearchTextBox.IsVisible = isList;
        SaveEditorUnlockButton.IsVisible = isList;
        // Locking every part could leave the editor without parts; parts can still be unticked one by one.
        SaveEditorLockButton.IsVisible = section == SaveEditorSection.Costumes;

        var query = SaveEditorSearchTextBox.Text?.Trim() ?? "";
        _visibleCostumes.Clear();
        if (!isList)
        {
            return;
        }

        foreach (var costume in CurrentUnlockList.Where(costume =>
                     query.Length == 0 ||
                     costume.Label.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            _visibleCostumes.Add(costume);
        }
    }

    private void SetCostumesDirty(bool dirty)
    {
        _costumesDirty = dirty;
        SaveEditorSaveButton.IsEnabled = dirty && _saveFile != null;
        SaveEditorDiscardButton.IsEnabled = dirty;
        UpdateSaveEditorSectionStatus();
    }

    private void UpdateSaveEditorSectionStatus()
    {
        var text = CurrentSaveEditorSection switch
        {
            SaveEditorSection.Costumes => string.Format(
                CultureInfo.InvariantCulture,
                T("SaveEditorCostumeStatus"),
                _costumes.Count(costume => costume.IsUnlocked),
                CostumeUnlock.Names.Length),
            SaveEditorSection.Parts => string.Format(
                CultureInfo.InvariantCulture,
                T("SaveEditorCostumeStatus"),
                _parts.Count(part => part.IsUnlocked),
                SmmSaveFile.PartCount),
            _ => T("SaveEditorOptionsStatus")
        };
        SaveEditorUnlockStatus.Text = text + (_costumesDirty ? $"  ·  {T("SaveEditorUnsaved")}" : "");
        if (_saveFile != null && SaveEditorStatusText.Tag is not "message")
        {
            SaveEditorStatusText.Text = IsFtpSource ? T("SaveEditorFtpHint") : GetSaveEditorSectionHint();
        }
    }

    private string GetSaveEditorSectionHint() => CurrentSaveEditorSection switch
    {
        SaveEditorSection.Parts => T("SaveEditorPartsHint"),
        SaveEditorSection.Options => T("SaveEditorOptionsHint"),
        _ => T("SaveEditorCostumeHint")
    };

    private void SaveEditorSectionStrip_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SaveEditorUnlockStatus == null)
        {
            return;
        }

        SaveEditorStatusText.Tag = null;
        SaveEditorSearchTextBox.Text = "";
        SaveEditorSearchTextBox.Watermark = CurrentSaveEditorSection == SaveEditorSection.Parts
            ? T("SaveEditorSearchParts")
            : T("SaveEditorSearch");
        ApplyCostumeFilter();
        UpdateSaveEditorSectionStatus();
    }

    private void SaveEditorSearchTextBox_OnTextChanged(object? sender, TextChangedEventArgs e) => ApplyCostumeFilter();

    // Checkboxes also raise this when the list is rebuilt (section switch, search), so the dirty flag
    // is computed against the loaded save instead of being set on every event.
    private void CostumeCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!_isLoadingCostumes)
        {
            SetCostumesDirty(HasSaveEditorChanges());
        }
    }

    private void SaveEditorOption_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!_isLoadingCostumes && _saveFile != null)
        {
            SetCostumesDirty(HasSaveEditorChanges());
        }
    }

    private bool HasSaveEditorChanges()
    {
        if (_saveFile == null)
        {
            return false;
        }

        var unlockedParts = _saveFile.GetUnlockedParts();
        return _costumes.Any(costume => costume.IsUnlocked != _saveFile.IsCostumeUnlocked(costume.Bit)) ||
               _parts.Any(part => part.IsUnlocked != unlockedParts.Contains(part.Bit)) ||
               (SaveEditorControlsComboBox.SelectedIndex == 1) != _saveFile.JumpDashControls ||
               (SaveEditor3DAudioCheckBox.IsChecked == true) != _saveFile.GamePad3DAudio ||
               (SaveEditorNotifyOthersCheckBox.IsChecked == true) != _saveFile.NotifyOtherCreators ||
               (SaveEditorNotifyMineCheckBox.IsChecked == true) != _saveFile.NotifyMyCourses;
    }

    /// <summary>"Unlock all" / "Lock all" act on the entries currently shown by the search.</summary>
    private void SetVisibleCostumes(bool unlocked)
    {
        _isLoadingCostumes = true;
        foreach (var costume in _visibleCostumes)
        {
            costume.IsUnlocked = unlocked;
        }

        _isLoadingCostumes = false;
        SetCostumesDirty(HasSaveEditorChanges());
    }

    private void SaveEditorUnlockButton_OnClick(object? sender, RoutedEventArgs e) => SetVisibleCostumes(true);

    private void SaveEditorLockButton_OnClick(object? sender, RoutedEventArgs e) => SetVisibleCostumes(false);

    private void SaveEditorDiscardButton_OnClick(object? sender, RoutedEventArgs e) => LoadCostumes();

    /// <summary>Writes costumes, parts and options together; untouched values are written back unchanged.</summary>
    private void SaveEditorSaveButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var costumes = _costumes.Select(costume => (costume.Bit, costume.IsUnlocked)).ToList();
        var parts = _parts.Select(part => (part.Bit, part.IsUnlocked)).ToList();
        var jumpDash = SaveEditorControlsComboBox.SelectedIndex == 1;
        var audio = SaveEditor3DAudioCheckBox.IsChecked == true;
        var notifyOthers = SaveEditorNotifyOthersCheckBox.IsChecked == true;
        var notifyMine = SaveEditorNotifyMineCheckBox.IsChecked == true;
        _ = ApplySaveEditAsync(
            save =>
            {
                foreach (var (bit, unlocked) in costumes)
                {
                    save.SetCostume(bit, unlocked);
                }

                // Locks first, so unlocked parts are appended after the ones that stay.
                foreach (var (part, unlocked) in parts.Where(part => !part.IsUnlocked))
                {
                    save.SetPart(part, unlocked);
                }

                foreach (var (part, unlocked) in parts.Where(part => part.IsUnlocked))
                {
                    save.SetPart(part, unlocked);
                }

                save.JumpDashControls = jumpDash;
                save.GamePad3DAudio = audio;
                save.NotifyOtherCreators = notifyOthers;
                save.NotifyMyCourses = notifyMine;
            },
            () => string.Format(
                CultureInfo.InvariantCulture,
                T("SaveEditorUnlocksSaved"),
                costumes.Count(change => change.IsUnlocked),
                costumes.Count,
                parts.Count(change => change.IsUnlocked),
                parts.Count));
    }

    // ---- Writing --------------------------------------------------------------------------------

    /// <summary>
    /// Edits save.dat (backup first, checksum fixed) and reloads. Cemu: refused while it runs, with a dialog
    /// that can end it. FTP: the file is uploaded, and only if the console's copy didn't change meanwhile.
    /// </summary>
    private async Task ApplySaveEditAsync(Action<SmmSaveFile> edit, Func<string> message)
    {
        if (_saveFile == null)
        {
            return;
        }

        var ftp = IsFtpSource;
        if (!ftp && !await EnsureCemuClosedAsync())
        {
            return;
        }

        var before = File.ReadAllBytes(_saveFile.SavePath);
        try
        {
            edit(_saveFile);
            _saveFile.Save();
            if (ftp)
            {
                var profile = SelectedFtpProfile ?? throw new InvalidOperationException(T("WiiUFtpNoSmm"));
                var client = CreateFtpClient() ?? throw new InvalidOperationException(T("WiiUFtpNoHost"));
                SetStatus(string.Format(CultureInfo.InvariantCulture, T("WiiUFtpUploading"), profile.DisplayName));
                _ftpRemoteSaveHash = await client.UploadSaveAsync(
                    profile,
                    _saveFile.GetBytes(),
                    _ftpRemoteSaveHash ?? "",
                    _lifetimeCts.Token);
            }

            var backup = _saveFile.LastBackupPath;
            var text = message();
            LoadSaveEditor(backup == null ? text : $"{text}  ·  {T("SaveEditorBackup")}: {Path.GetFileName(backup)}");
            SetStatus(text);
        }
        catch (Exception ex)
        {
            if (ftp)
            {
                // The console wasn't changed: put the local mirror back to what is on the console.
                File.WriteAllBytes(_saveFile.SavePath, before);
            }

            LoadSaveEditor($"save.dat: {ex.Message}");
            ReportError($"save.dat: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Cemu keeps the save in memory and writes it back, so it must not run while save.dat changes.
    /// Checked right before every write. Offers to end all Cemu processes.
    /// </summary>
    private async Task<bool> EnsureCemuClosedAsync()
    {
        var processes = Process.GetProcessesByName("Cemu");
        if (processes.Length == 0)
        {
            return true;
        }

        var list = string.Join(
            "\n",
            processes.Select(process =>
            {
                string title;
                try
                {
                    title = string.IsNullOrWhiteSpace(process.MainWindowTitle) ? "Cemu" : process.MainWindowTitle;
                }
                catch
                {
                    title = "Cemu";
                }

                return $"• PID {process.Id}: {title}";
            }));
        var cancelButton = new Button { Content = T("Cancel") };
        var killButton = new Button { Content = T("CemuKillAll") };
        var dialog = DsDialog.Create(
            T("CemuRunningTitle"),
            560,
            [
                DsDialog.Text(string.Format(CultureInfo.InvariantCulture, T("CemuRunningMessage"), processes.Length)),
                DsDialog.Text(list),
                DsDialog.Text(T("CemuKillWarning"))
            ],
            cancelButton,
            killButton);
        cancelButton.Click += (_, _) => dialog.Close(false);
        killButton.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this))
        {
            return false;
        }

        foreach (var process in processes)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(_lifetimeCts.Token).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                // Already gone, or not allowed: the check below decides.
            }
        }

        if (Process.GetProcessesByName("Cemu").Length == 0)
        {
            return true;
        }

        SetStatus(T("CemuKillFailed"));
        return false;
    }
}
