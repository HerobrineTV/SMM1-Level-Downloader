using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Backups of the downloaded courses and data files: one ZIP per run into a folder of the user's choice
/// (which can be a Google Drive or OneDrive folder). Manual mode reminds after a number of days, auto mode
/// backs up on an interval while the app is open and at start when one is due.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan BackupCheckInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan BackupReminderSnooze = TimeSpan.FromDays(1);

    private BackupService? _backupService;
    private DispatcherTimer? _backupTimer;
    private bool _isLoadingBackupUi = true;
    private bool _backupRunning;

    private BackupService Backups => _backupService ??= new BackupService(_paths.DataDirectory);

    private string BackupFolder =>
        string.IsNullOrWhiteSpace(_settings.Backup.Folder) ? BackupService.DefaultBackupFolder : _settings.Backup.Folder;

    private void InitializeBackupUi()
    {
        _isLoadingBackupUi = true;
        try
        {
            var backup = _settings.Backup;
            BackupModeComboBox.SelectedItem = BackupModeComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), backup.Mode, StringComparison.OrdinalIgnoreCase))
                ?? BackupModeManualItem;
            BackupIntervalUpDown.Value = Math.Clamp(backup.IntervalHours, 1, 720);
            BackupReminderUpDown.Value = Math.Clamp(backup.ReminderDays, 1, 90);
            BackupKeepUpDown.Value = Math.Clamp(backup.KeepCount, 1, 100);
            BackupFolderTextBox.Text = backup.Folder;
            BackupFolderTextBox.Watermark = BackupService.DefaultBackupFolder;
            BackupIncludeCemuCheckBox.IsChecked = backup.IncludeCemuSave;
            InitializeDriveUi();
        }
        finally
        {
            _isLoadingBackupUi = false;
        }

        UpdateBackupUi();
        _backupTimer ??= CreateBackupTimer();
    }

    private DispatcherTimer CreateBackupTimer()
    {
        var timer = new DispatcherTimer { Interval = BackupCheckInterval };
        timer.Tick += (_, _) => _ = RunAutoBackupIfDueAsync();
        timer.Start();
        return timer;
    }

    private void ApplyBackupTexts()
    {
        BackupTitle.Text = T("BackupTitle");
        BackupModeLabel.Text = T("BackupMode");
        BackupModeManualItem.Content = T("BackupModeManual");
        BackupModeAutoItem.Content = T("BackupModeAuto");
        BackupModeOffItem.Content = T("BackupModeOff");
        BackupIntervalLabel.Text = T("BackupInterval");
        BackupReminderLabel.Text = T("BackupReminder");
        BackupKeepLabel.Text = T("BackupKeep");
        BackupFolderLabel.Text = T("BackupFolder");
        BackupBrowseButton.Content = T("BackupBrowse");
        BackupOpenFolderButton.Content = T("BackupOpen");
        BackupIncludeCemuCheckBox.Content = T("BackupIncludeCemu");
        BackupHint.Text = T("BackupHint");
        BackupNowButton.Content = T("BackupNow");
        ApplyDriveTexts();
        UpdateBackupUi();
    }

    private string BackupMode => (BackupModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "manual";

    private void SaveBackupSettingsFromUi()
    {
        if (_isLoadingBackupUi)
        {
            return;
        }

        var backup = _settings.Backup;
        backup.Mode = BackupMode;
        backup.IntervalHours = (int)(BackupIntervalUpDown.Value ?? 24);
        backup.ReminderDays = (int)(BackupReminderUpDown.Value ?? 7);
        backup.KeepCount = (int)(BackupKeepUpDown.Value ?? 10);
        backup.Folder = BackupFolderTextBox.Text?.Trim() ?? "";
        backup.IncludeCemuSave = BackupIncludeCemuCheckBox.IsChecked == true;
        backup.UploadToDrive = DriveUploadCheckBox.IsChecked == true;
        _store.SaveSettings(_settings);
        UpdateBackupUi();
    }

    private void UpdateBackupUi()
    {
        var mode = BackupMode;
        BackupIntervalLabel.IsVisible = BackupIntervalUpDown.IsVisible = mode == "auto";
        BackupReminderLabel.IsVisible = BackupReminderUpDown.IsVisible = mode == "manual";
        BackupNowButton.IsEnabled = !_backupRunning;
        UpdateDriveUi();
        if (_backupRunning)
        {
            return;
        }

        var last = _settings.Backup.LastBackupUtc;
        BackupStatusText.Text = last == null
            ? T("BackupNever")
            : string.Format(CultureInfo.CurrentCulture, T("BackupLast"), last.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
    }

    private void BackupSetting_OnChanged(object? sender, SelectionChangedEventArgs e) => SaveBackupSettingsFromUi();

    private void BackupSetting_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e) => SaveBackupSettingsFromUi();

    private void BackupSetting_OnClick(object? sender, RoutedEventArgs e) => SaveBackupSettingsFromUi();

    private void BackupFolderTextBox_OnLostFocus(object? sender, RoutedEventArgs e) => SaveBackupSettingsFromUi();

    private async void BackupBrowseButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var start = Directory.Exists(BackupFolder) ? await StorageProvider.TryGetFolderFromPathAsync(BackupFolder) : null;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = T("BackupFolder"),
            AllowMultiple = false,
            SuggestedStartLocation = start
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        BackupFolderTextBox.Text = path;
        SaveBackupSettingsFromUi();
    }

    private void BackupOpenFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(BackupFolder);
        DesktopIntegration.OpenPath(BackupFolder);
    }

    private async void BackupNowButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SaveBackupSettingsFromUi();
        await RunBackupAsync(automatic: false);
    }

    /// <summary>At start: an auto backup that is due runs; in manual mode an overdue backup asks once a day.</summary>
    private async Task RunStartupBackupCheckAsync()
    {
        var backup = _settings.Backup;
        var now = DateTime.UtcNow;
        if (backup.Mode == "auto")
        {
            await RunAutoBackupIfDueAsync();
            return;
        }

        if (backup.Mode != "manual" ||
            !BackupService.IsDue(backup.LastBackupUtc, TimeSpan.FromDays(Math.Max(1, backup.ReminderDays)), now) ||
            (backup.LastReminderUtc is { } reminded && now - reminded < BackupReminderSnooze) ||
            !HasAnythingToBackUp())
        {
            return;
        }

        backup.LastReminderUtc = now;
        _store.SaveSettings(_settings);
        var message = backup.LastBackupUtc is { } last
            ? string.Format(CultureInfo.CurrentCulture, T("BackupReminderMessage"),
                last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
            : T("BackupReminderNever");
        if (await ShowConfirmDialogAsync(T("BackupReminderTitle"), message, T("BackupNow"), T("BackupLater")))
        {
            await RunBackupAsync(automatic: false);
        }
    }

    private async Task RunAutoBackupIfDueAsync()
    {
        var backup = _settings.Backup;
        if (backup.Mode == "auto" &&
            BackupService.IsDue(backup.LastBackupUtc, TimeSpan.FromHours(Math.Max(1, backup.IntervalHours)), DateTime.UtcNow) &&
            HasAnythingToBackUp())
        {
            await RunBackupAsync(automatic: true);
        }
    }

    private bool HasAnythingToBackUp()
    {
        try
        {
            return _store.LoadDownloaded().Count > 0 ||
                   (Directory.Exists(_paths.LevelPacksDirectory) && Directory.EnumerateFileSystemEntries(_paths.LevelPacksDirectory).Any());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return true;
        }
    }

    private async Task RunBackupAsync(bool automatic)
    {
        if (_backupRunning)
        {
            return;
        }

        _backupRunning = true;
        UpdateBackupUi();
        var folder = BackupFolder;
        try
        {
            string? cemuRoot = null;
            if (_settings.Backup.IncludeCemuSave)
            {
                var root = CemuSaveService.GetUserSaveRoot(_cemuSaveService.ResolveCemuDirectory());
                cemuRoot = root != null && Directory.Exists(root) ? root : null;
            }

            // Progress only in the settings panel: SetStatus would add a notification for every step.
            var progress = new Progress<string>(text =>
                BackupStatusText.Text = string.Format(CultureInfo.CurrentCulture, T("BackupRunning"), text));
            BackupStatusText.Text = string.Format(CultureInfo.CurrentCulture, T("BackupRunning"), "...");
            var result = await Task.Run(() => Backups.CreateBackupAsync(folder, cemuRoot, CurrentReleaseTag, progress, _lifetimeCts.Token));
            var pruned = BackupService.PruneOldBackups(folder, Math.Max(1, _settings.Backup.KeepCount));

            _settings.Backup.LastBackupUtc = DateTime.UtcNow;
            _store.SaveSettings(_settings);
            AppLog.Info(
                $"{(automatic ? "Automatic" : "Manual")} backup: {result.ZipPath} ({result.FileCount} files, {result.Bytes / 1024 / 1024.0:0.0} MB), " +
                $"{pruned} old backup(s) removed{(result.Skipped.Count > 0 ? ", skipped: " + string.Join("; ", result.Skipped) : "")}.",
                "Backup");
            var uploaded = await UploadBackupToDriveAsync(result.ZipPath);
            _backupRunning = false;
            UpdateBackupUi();
            var done = string.Format(CultureInfo.CurrentCulture, T(uploaded ? "BackupDoneDrive" : "BackupDone"),
                result.FileCount, Path.GetFileName(result.ZipPath));
            BackupStatusText.Text += "  ·  " + done;
            SetStatus(done);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportError(string.Format(CultureInfo.CurrentCulture, T("BackupFailed"), folder, ex.Message), ex);
            BackupStatusText.Text = string.Format(CultureInfo.CurrentCulture, T("BackupFailed"), folder, ex.Message);
        }
        finally
        {
            _backupRunning = false;
            BackupNowButton.IsEnabled = true;
            UpdateDriveUi();
        }
    }
}
