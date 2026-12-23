using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

/// <summary>Notifications, the toast and the log: both lists open as overlays with search and level filters.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ErrorToastDuration = TimeSpan.FromSeconds(9);

    private void InitializeFeedOverlays()
    {
        NotificationsOverlay.AllowDelete = true;
        NotificationsOverlay.AllowOpenLog = true;
        NotificationsOverlay.SetSource(_notifications);
        NotificationsOverlay.EntryDeleted += (_, entry) =>
        {
            _notifications.Remove(entry);
            UpdateNotificationButtonText();
        };
        NotificationsOverlay.ClearRequested += (_, _) =>
        {
            _notifications.Clear();
            NotificationToast.IsVisible = false;
            UpdateNotificationButtonText();
        };
        NotificationsOverlay.OpenLogRequested += (_, _) =>
        {
            NotificationsOverlay.Close();
            OpenLogOverlay(NotificationButton, "error");
        };

        LogOverlay.ShowCopyButton = true;
        LogOverlay.ShowOpenFolderButton = true;
        LogOverlay.SetSource(AppLog.Entries);
        LogOverlay.ClearRequested += (_, _) => AppLog.Entries.Clear();
        LogOverlay.OpenFolderRequested += (_, _) => OpenLogFolder();

        ErrorOverlay.OpenLogRequested += (_, _) => OpenLogOverlay(NotificationButton, "error");

        AppLog.ErrorLogged += OnErrorLogged;
    }

    private void ApplyFeedTexts()
    {
        NotificationsOverlay.SetTexts(
            T("Notifications"), T("FeedSearch"), T("FeedAll"), T("FeedInfo"), T("FeedWarnings"), T("FeedErrors"),
            T("Clear"), T("Close"), T("FeedCopy"), T("OpenLogFolder"), T("FeedEmpty"), FeedCountText);
        LogOverlay.SetTexts(
            T("LogTitle"), T("FeedSearch"), T("FeedAll"), T("FeedInfo"), T("FeedWarnings"), T("FeedErrors"),
            T("Clear"), T("Close"), T("FeedCopy"), T("OpenLogFolder"), T("FeedEmpty"), FeedCountText);
        NotificationsOverlay.OpenLogText = T("OpenLog");
        NotificationsOverlay.DeleteText = T("Delete");
        LogOverlay.OpenLogText = T("OpenLog");
        LogOverlay.ApiFilterText = AppLog.ApiServerSource;
        LogOverlay.DeleteText = T("Delete");
        NotificationToastOpenLogButton.Content = T("OpenLog");
        ErrorOverlay.SetTexts(T("DownloadFailed"), T("ErrorDetails"), T("FeedCopy"), T("OpenLog"), T("Close"));
        LogSettingsTitle.Text = T("LogTitle");
        LogSettingsHint.Text = T("LogSettingsHint");
        OpenLogButton.Content = T("OpenLog");
        OpenLogFolderButton.Content = T("OpenLogFolder");
    }

    private string FeedCountText(int shown, int total) =>
        string.Format(CultureInfo.InvariantCulture, T("FeedCount"), shown, total);

    private void NotificationButton_OnClick(object? sender, RoutedEventArgs e)
    {
        NotificationToast.IsVisible = false;
        NotificationsOverlay.Open(NotificationButton);
    }

    private void OpenLogButton_OnClick(object? sender, RoutedEventArgs e) => OpenLogOverlay(OpenLogButton);

    private void OpenLogFolderButton_OnClick(object? sender, RoutedEventArgs e) => OpenLogFolder();

    private void NotificationToastOpenLogButton_OnClick(object? sender, RoutedEventArgs e)
    {
        NotificationToast.IsVisible = false;
        OpenLogOverlay(NotificationToast, "error");
    }

    private void OpenLogOverlay(Control? origin, string filter = "all") => LogOverlay.Open(origin, filter);

    private void OpenLogFolder()
    {
        if (AppLog.Directory is { } directory)
        {
            Directory.CreateDirectory(directory);
            DesktopIntegration.OpenPath(directory);
        }
    }

    /// <summary>Shows a message as notification and writes it to the log.</summary>
    private void SetStatus(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetStatus(message));
            return;
        }

        AppLog.Info(message);
        AddNotification(new FeedEntry { Message = message });
    }

    /// <summary>
    /// Logs an error with its details. The log raises <see cref="AppLog.ErrorLogged"/>, which shows the
    /// error as a notification with an "Open Log" button.
    /// </summary>
    private void ReportError(string message, Exception? exception = null)
    {
        AppLog.Error(message, exception);
    }

    /// <summary>A readable message for a failed download; the texts of .NET hide the cause of connection problems.</summary>
    private string GetDownloadErrorMessage(Exception exception) => DownloadProblem.Classify(exception) is { } problem
        ? string.Format(CultureInfo.InvariantCulture, T("Connection" + problem), DownloadProblem.GetHost(exception) ?? "archive.org")
        : exception.Message;

    /// <summary>Popup for a failed download with the thrown error and its cause.</summary>
    private void ShowDownloadError(LevelInfo level, string message, Exception exception)
    {
        if (ErrorOverlay.IsOpen)
        {
            return; // the first error stays; all of them are in the notifications and the log
        }

        var hint = DownloadProblem.Classify(exception) != null ? T("ConnectionHint") : null;
        var details = DownloadProblem.Describe(exception);
        var copy = string.Join(Environment.NewLine,
            $"SMM1 Level Downloader {CurrentReleaseTag}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}",
            $"Level {level.LevelId}, server {DownloadProblem.GetHost(exception) ?? "-"}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            message, "", details);
        NotificationToast.IsVisible = false;
        ErrorOverlay.Open($"{level.Name} ({level.LevelId})", message, hint, details, copy);
    }

    private void ReportWarning(string message, Exception? exception = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ReportWarning(message, exception));
            return;
        }

        AppLog.Warning(message, exception: exception);
        AddNotification(new FeedEntry { Level = FeedLevel.Warning, Message = message });
    }

    private void OnErrorLogged(FeedEntry entry)
    {
        AddNotification(new FeedEntry { Time = entry.Time, Level = FeedLevel.Error, Message = entry.Message });
    }

    private void AddNotification(FeedEntry entry)
    {
        _notifications.Insert(0, entry);
        NotificationToastText.Text = entry.Message;
        NotificationToastErrorDot.IsVisible = entry.IsError;
        NotificationToastOpenLogButton.IsVisible = entry.IsError;
        NotificationToast.IsVisible = !NotificationsOverlay.IsOpen && !LogOverlay.IsOpen && !ErrorOverlay.IsOpen;
        UpdateNotificationButtonText();

        var sequence = ++_notificationSequence;
        _ = HideNotificationToastLaterAsync(sequence, entry.IsError ? ErrorToastDuration : ToastDuration);
    }

    private async Task HideNotificationToastLaterAsync(int sequence, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (sequence == _notificationSequence)
            {
                NotificationToast.IsVisible = false;
            }
        });
    }

    private void UpdateNotificationButtonText()
    {
        var errors = _notifications.Count(entry => entry.IsError);
        NotificationButton.Content = errors > 0
            ? $"{T("Notifications")} ({_notifications.Count}, {errors} {T("FeedErrorsShort")})"
            : $"{T("Notifications")} ({_notifications.Count})";
    }
}
