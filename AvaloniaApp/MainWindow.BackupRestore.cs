using System.Diagnostics;
using System.Globalization;
using System.Net;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

/// <summary>Google Drive as a second place for the backups, and restoring a backup from a file or from the Drive.</summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan DriveSignInTimeout = TimeSpan.FromMinutes(5);

    private RestoreOutcome? _restoreOutcome;
    private GoogleDriveClient? _drive;
    private CancellationTokenSource? _driveSignInCts;
    private bool _restoreRunning;

    private void InitializeDriveUi()
    {
        if (_drive == null && GoogleOAuthClient.LoadEmbedded() is { } client)
        {
            _drive = new GoogleDriveClient(client, new GoogleSignInStore(_paths.DataDirectory));
        }

        DriveUploadCheckBox.IsChecked = _settings.Backup.UploadToDrive;
    }

    private void ApplyDriveTexts()
    {
        DriveTitle.Text = T("DriveTitle");
        DriveHint.Text = T("DriveHint");
        DriveUploadCheckBox.Content = T("DriveUpload");
        RestoreFileButton.Content = T("RestoreFile");
        RestoreDriveButton.Content = T("RestoreDrive");
    }

    private void UpdateDriveUi()
    {
        var signedIn = _drive?.IsSignedIn == true;
        var busy = _backupRunning || _restoreRunning;
        DrivePanel.IsVisible = _drive != null;
        DriveConnectButton.Content = T(_driveSignInCts != null ? "DriveCancel" : signedIn ? "DriveDisconnect" : "DriveConnect");
        DriveConnectButton.IsEnabled = !busy;
        DriveStatusText.Text =
            _driveSignInCts != null ? T("DriveWaiting") :
            !signedIn ? T("DriveNotConnected") :
            string.Format(CultureInfo.CurrentCulture, T("DriveConnected"), _drive!.Email ?? "Google Drive");
        DriveUploadCheckBox.IsVisible = signedIn;
        RestoreDriveButton.IsVisible = signedIn;
        RestoreFileButton.IsEnabled = RestoreDriveButton.IsEnabled = !busy;
    }

    private async void DriveConnectButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_driveSignInCts != null)
        {
            await _driveSignInCts.CancelAsync();
            return;
        }

        if (_drive == null)
        {
            return;
        }

        try
        {
            if (_drive.IsSignedIn)
            {
                await _drive.SignOutAsync(_lifetimeCts.Token);
                return;
            }

            _driveSignInCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            _driveSignInCts.CancelAfter(DriveSignInTimeout);
            UpdateDriveUi();
            var page = "<!doctype html><meta charset=\"utf-8\"><title>SMM1 Level Downloader</title>" +
                       $"<body style=\"font-family:sans-serif;text-align:center;margin-top:15vh\"><p>{WebUtility.HtmlEncode(T("DriveBrowserDone"))}</p>";
            await _drive.SignInAsync(DesktopIntegration.OpenUrl, page, _driveSignInCts.Token);
            AppLog.Info("Google Drive connected.", "Backup");
            Activate();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportError(string.Format(CultureInfo.CurrentCulture, T("DriveFailed"), ex.Message), ex);
        }
        finally
        {
            _driveSignInCts?.Dispose();
            _driveSignInCts = null;
            UpdateDriveUi();
        }
    }

    /// <summary>Uploads a finished backup if a Drive is connected. The local backup stays valid when this fails.</summary>
    private async Task<bool> UploadBackupToDriveAsync(string zipPath)
    {
        var backup = _settings.Backup;
        if (_drive?.IsSignedIn != true || !backup.UploadToDrive)
        {
            return false;
        }

        try
        {
            if (backup.DriveDeviceId.Length == 0)
            {
                backup.DriveDeviceId = Guid.NewGuid().ToString("N");
                _store.SaveSettings(_settings);
            }

            var progress = new Progress<double>(value =>
                BackupStatusText.Text = string.Format(CultureInfo.CurrentCulture, T("DriveUploading"), value.ToString("P0", CultureInfo.CurrentCulture)));
            await _drive.UploadAsync(zipPath, backup.DriveDeviceId, progress, _lifetimeCts.Token);
            var pruned = await _drive.PruneAsync(backup.DriveDeviceId, backup.KeepCount, _lifetimeCts.Token);
            AppLog.Info($"Uploaded {Path.GetFileName(zipPath)} to Google Drive, {pruned} old backup(s) moved to the Drive trash.", "Backup");
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_lifetimeCts.IsCancellationRequested)
        {
            ReportDriveError(ex);
            return false;
        }
    }

    private void ReportDriveError(Exception ex) =>
        ReportError(ex is GoogleSignInExpiredException
            ? T("DriveExpired")
            : string.Format(CultureInfo.CurrentCulture, T("DriveFailed"), ex.Message), ex);

    private async void RestoreFileButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var start = Directory.Exists(BackupFolder) ? await StorageProvider.TryGetFolderFromPathAsync(BackupFolder) : null;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("RestoreTitle"),
            AllowMultiple = false,
            SuggestedStartLocation = start,
            FileTypeFilter = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            await RunRestoreAsync(() => RestoreFromZipAsync(path));
        }
    }

    private async void RestoreDriveButton_OnClick(object? sender, RoutedEventArgs e) =>
        await RunRestoreAsync(RestoreFromDriveAsync);

    private async Task RunRestoreAsync(Func<Task> restore)
    {
        if (_backupRunning || _restoreRunning)
        {
            return;
        }

        // also keeps an automatic backup from starting in between
        _restoreRunning = _backupRunning = true;
        UpdateBackupUi();
        try
        {
            await restore();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is GoogleSignInExpiredException or HttpRequestException)
        {
            ReportDriveError(ex);
        }
        catch (Exception ex)
        {
            ReportError(string.Format(CultureInfo.CurrentCulture, T("RestoreFailed"), ex.Message), ex);
        }
        finally
        {
            _restoreRunning = _backupRunning = false;
            UpdateBackupUi();
        }
    }

    private async Task RestoreFromDriveAsync()
    {
        BackupStatusText.Text = T("DriveListing");
        var backups = await _drive!.ListBackupsAsync(null, _lifetimeCts.Token);
        if (backups.Count == 0)
        {
            SetStatus(T("DriveEmpty"));
            return;
        }

        var list = new ComboBox
        {
            MinWidth = 420,
            ItemsSource = backups.Select(backup =>
                $"{BackupService.TryParseStamp(backup.Name)!.Value.ToString("g", CultureInfo.CurrentCulture)}  ·  {backup.Size / 1024 / 1024.0:0.0} MB").ToList(),
            SelectedIndex = 0
        };
        var cancel = new Button { Content = T("DriveCancel") };
        var next = new Button { Content = T("RestoreNext") };
        var dialog = DsDialog.Create(T("RestoreTitle"), 500, [DsDialog.Text(T("RestorePick")), list], cancel, next);
        cancel.Click += (_, _) => dialog.Close(false);
        next.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this))
        {
            return;
        }

        var chosen = backups[list.SelectedIndex];
        var folder = Directory.CreateTempSubdirectory("smm1-restore-");
        try
        {
            var path = Path.Combine(folder.FullName, chosen.Name);
            var progress = new Progress<double>(value =>
                BackupStatusText.Text = string.Format(CultureInfo.CurrentCulture, T("DriveDownloading"), value.ToString("P0", CultureInfo.CurrentCulture)));
            await _drive.DownloadAsync(chosen, path, progress, _lifetimeCts.Token);
            await RestoreFromZipAsync(path);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private async Task RestoreFromZipAsync(string zipPath)
    {
        if (await Task.Run(() => RestoreService.ReadManifest(zipPath)) is not { } manifest)
        {
            throw new InvalidDataException(T("RestoreInvalid"));
        }

        var cemuRoot = manifest.IncludesCemuSave ? CemuSaveService.GetUserSaveRoot(_cemuSaveService.ResolveCemuDirectory()) : null;
        var withCemu = new CheckBox { Content = T("RestoreCemu"), IsVisible = cemuRoot != null };
        var message = string.Format(CultureInfo.CurrentCulture, T("RestoreMessage"),
            manifest.CreatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), manifest.FileCount);
        var cancel = new Button { Content = T("DriveCancel") };
        var confirm = new Button { Content = T("RestoreNow") };
        var dialog = DsDialog.Create(T("RestoreTitle"), 520, [DsDialog.Text(message), withCemu], cancel, confirm);
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this))
        {
            return;
        }

        var targetCemu = withCemu.IsChecked == true ? cemuRoot : null;
        if (targetCemu != null && IsCemuRunning())
        {
            throw new InvalidOperationException(T("RestoreCloseCemu"));
        }

        // The current state first, so a wrong choice can be undone. Not pruned: that could delete the chosen backup.
        var progress = new Progress<string>(text =>
            BackupStatusText.Text = string.Format(CultureInfo.CurrentCulture, T("BackupRunning"), text));
        var folder = BackupFolder;
        var safety = await Task.Run(() => Backups.CreateBackupAsync(
            folder, targetCemu != null && Directory.Exists(targetCemu) ? targetCemu : null, CurrentReleaseTag, progress, _lifetimeCts.Token));
        AppLog.Info($"Backup before restoring: {safety.ZipPath}", "Backup");

        BackupStatusText.Text = T("RestorePreparing");
        var restore = new RestoreService(_paths.DataDirectory);
        await Task.Run(() => restore.PrepareAsync(zipPath, targetCemu, _lifetimeCts.Token));
        RestartApp();
    }

    /// <summary>Starts the app again and closes this one; the new process waits until this one is gone.</summary>
    private void RestartApp()
    {
        var executable = AutostartService.CurrentExecutable() ?? throw new InvalidOperationException(T("UpdateExecutableMissing"));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add(Program.RestartArgument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Process.Start(start)?.Dispose();
        Close();
    }

    private void ReportRestoreOutcome()
    {
        if (_restoreOutcome is not { } outcome)
        {
            return;
        }

        _restoreOutcome = null;
        if (outcome.Error != null)
        {
            ReportError(string.Format(CultureInfo.CurrentCulture, T("RestoreFailed"), outcome.Error.Message), outcome.Error);
            return;
        }

        AppLog.Info($"Restored {outcome.BackupName} ({outcome.FileCount} files).", "Backup");
        SetStatus(string.Format(CultureInfo.CurrentCulture, T("RestoreDone"), outcome.BackupName, outcome.FileCount));
    }
}
