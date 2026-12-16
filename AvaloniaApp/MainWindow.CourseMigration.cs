using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

/// <summary>
/// One-time update after the course-file patch was introduced: courses downloaded with older versions get
/// the creator's Mii, the downloaded flag and the course ID written into their files (see
/// <see cref="CourseFilePatcher"/>). Copies of those courses in the Cemu save are found by their course
/// data and patched too, once Cemu is closed.
/// </summary>
public partial class MainWindow
{
    // Everything after the header (which holds CRC, ID, flag and Mii) is the course itself.
    private const int CourseBodyOffset = 0xD8;

    private async Task RunStartupCourseTasksAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Shares the files with the check that runs whenever the Cemu save is loaded.
            await _coursePatchLock.WaitAsync(cancellationToken);
            try
            {
                await PatchPreviouslyDownloadedCoursesAsync(cancellationToken);
            }
            finally
            {
                _coursePatchLock.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            ReportError($"Updating previously downloaded courses failed: {ex.Message}", ex);
        }

        await QueueStartupDownloadedDataRefreshAsync(cancellationToken);
    }

    private async Task PatchPreviouslyDownloadedCoursesAsync(CancellationToken cancellationToken)
    {
        if (_settings.CourseFilesPatched && _settings.CemuCourseFilesPatched)
        {
            return;
        }

        var downloaded = _store.LoadDownloaded();
        if (downloaded.Count == 0)
        {
            _settings.CourseFilesPatched = true;
            _settings.CemuCourseFilesPatched = true;
            _store.SaveSettings(_settings);
            return;
        }

        SetStatus(T("CourseFileMigrationRunning"));
        AppLog.Info($"Course file update started for {downloaded.Count} downloaded course(s).", "Migration");

        // 1. Creator Miis: stored with the download in most cases, otherwise asked from the API.
        var apiReachable = true;
        var fetched = 0;
        foreach (var (key, level) in downloaded.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_settings.CourseFilesPatched || CourseFilePatcher.TryDecodeMiiStoreData(level.CreatorMiiData) != null)
            {
                continue;
            }

            if (fetched > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(900), cancellationToken);
            }

            fetched++;
            var fresh = await FetchLevelWithQueueRetryAsync(level.LevelId, cancellationToken);
            if (fresh == null)
            {
                apiReachable = false;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(fresh.CreatorMiiData))
            {
                level.CreatorMiiData = fresh.CreatorMiiData;
                downloaded[key] = level;
                _store.SaveDownloaded(downloaded);
            }
            else
            {
                AppLog.Warning($"The API has no creator Mii for {level.LevelId}.", "Migration");
            }
        }

        // 2. Downloaded folders (also inside level packs), and their course data for finding Cemu copies.
        var sources = downloaded.Values
            .Select(level => (Level: level, Folder: ResolveCourseFolder(level)))
            .Where(item => Directory.Exists(item.Folder))
            .ToList();
        var patchDownloads = !_settings.CourseFilesPatched;
        var (patchedDownloads, bodyKeys) = await Task.Run(() =>
        {
            var keys = new Dictionary<string, LevelInfo>(StringComparer.Ordinal);
            var patched = 0;
            foreach (var (level, folder) in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadCourseBodyKey(folder) is { } key)
                {
                    keys.TryAdd(key, level);
                }

                if (patchDownloads && TryPatchCourseFolder(folder, level))
                {
                    patched++;
                }
            }

            return (patched, keys);
        }, cancellationToken);

        if (patchDownloads)
        {
            // Without the API some Miis are missing; the files still got flag and ID. Try the Miis again next start.
            _settings.CourseFilesPatched = apiReachable;
            _store.SaveSettings(_settings);
        }

        // 3. Copies in the Cemu save. Cemu must be closed, or it may write its own copy back.
        var patchedCemu = 0;
        if (!_settings.CemuCourseFilesPatched)
        {
            if (Process.GetProcessesByName("Cemu").Length > 0)
            {
                SetStatus(T("CourseFileMigrationCemuRunning"));
            }
            else
            {
                patchedCemu = await Task.Run(() => PatchCemuCopies(bodyKeys, cancellationToken), cancellationToken);
                _settings.CemuCourseFilesPatched = true;
                _store.SaveSettings(_settings);
            }
        }

        var message = string.Format(CultureInfo.InvariantCulture, T("CourseFileMigrationDone"), patchedDownloads, patchedCemu);
        SetStatus(message);
        if (patchedDownloads > 0 || patchedCemu > 0)
        {
            LoadSavedLevels();
            RefreshCemuLevels();
        }
    }

    private int PatchCemuCopies(Dictionary<string, LevelInfo> bodyKeys, CancellationToken cancellationToken)
    {
        var cemuDirectory = _cemuSaveService.ResolveCemuDirectory();
        if (bodyKeys.Count == 0 || string.IsNullOrWhiteSpace(cemuDirectory))
        {
            return 0;
        }

        var patched = 0;
        foreach (var profile in _cemuSaveService.LoadProfiles(cemuDirectory))
        {
            var profilePath = _cemuSaveService.GetProfilePath(cemuDirectory, profile);
            if (!Directory.Exists(profilePath))
            {
                continue;
            }

            foreach (var folder in Directory.EnumerateDirectories(profilePath, "course*"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var header = CourseHeaderReader.ReadFromFolder(folder);

                // Only plain copies of archive courses: the player's own uploaded courses carry their ID,
                // courses the game downloaded itself are flagged already.
                if (header.IsDownloaded || header.LevelId != 0 || header.IsOfficialCourse)
                {
                    continue;
                }

                if (ReadCourseBodyKey(folder) is { } key &&
                    bodyKeys.TryGetValue(key, out var level) &&
                    TryPatchCourseFolder(folder, level))
                {
                    AppLog.Info($"Patched Cemu course {Path.GetFileName(folder)} ({profile}) as {level.LevelId}.", "Migration");
                    patched++;
                }
            }
        }

        return patched;
    }

    private static bool TryPatchCourseFolder(string folder, LevelInfo level)
    {
        try
        {
            return CourseFilePatcher.PatchFolder(folder, level.LevelId, level.CreatorMiiData) > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentOutOfRangeException)
        {
            AppLog.Warning($"Could not patch {folder}: {ex.Message}", "Migration", ex);
            return false;
        }
    }

    private static string? ReadCourseBodyKey(string folder)
    {
        try
        {
            var path = Path.Combine(folder, "course_data.cdt");
            if (!File.Exists(path))
            {
                return null;
            }

            var data = File.ReadAllBytes(path);
            return data.Length <= CourseBodyOffset
                ? null
                : Convert.ToHexString(SHA256.HashData(data.AsSpan(CourseBodyOffset)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
