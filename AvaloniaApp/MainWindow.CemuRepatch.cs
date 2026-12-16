using System.Diagnostics;
using System.Globalization;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Every time the Cemu save is loaded, downloaded courses and their copies in the Cemu save are checked
/// again and get the course ID, the downloaded flag, the creator's Mii and a valid CRC written in where
/// one of them is missing or wrong (see <see cref="CourseFilePatcher"/>). Courses that are already right
/// are not touched. Cemu copies are only written while Cemu is closed; courses that are being downloaded
/// right now are left alone, and the API is only asked for missing Miis while no download runs.
/// </summary>
public partial class MainWindow
{
    private const int MaxRepatchMiiFetchesPerRun = 20;

    private readonly SemaphoreSlim _coursePatchLock = new(1, 1);
    private readonly HashSet<long> _repatchMiiFetchTried = [];
    private bool _cemuRepatchRunning;
    private bool _cemuRepatchAgain;
    private bool _suppressCemuRepatch;

    private sealed record RepatchTarget(string Folder, LevelInfo Level, bool IsCemuCopy);

    private void QueueCemuCourseRepatch()
    {
        if (_suppressCemuRepatch || IsFtpSource)
        {
            return;
        }

        if (_cemuRepatchRunning)
        {
            _cemuRepatchAgain = true;
            return;
        }

        _ = RunCemuCourseRepatchAsync(_lifetimeCts.Token);
    }

    private async Task RunCemuCourseRepatchAsync(CancellationToken cancellationToken)
    {
        _cemuRepatchRunning = true;
        try
        {
            do
            {
                _cemuRepatchAgain = false;
                bool cemuCopiesWaiting;
                await _coursePatchLock.WaitAsync(cancellationToken);
                try
                {
                    cemuCopiesWaiting = await RepatchCoursesAsync(cancellationToken);
                }
                finally
                {
                    _coursePatchLock.Release();
                }

                if (cemuCopiesWaiting)
                {
                    await WaitUntilCemuClosedAsync(cancellationToken);
                    _cemuRepatchAgain = true;
                }
            }
            while (_cemuRepatchAgain && !cancellationToken.IsCancellationRequested);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportError($"Updating the course data in the Cemu save failed: {ex.Message}", ex);
        }
        finally
        {
            _cemuRepatchRunning = false;
        }
    }

    private static bool IsCemuRunning()
    {
        var processes = Process.GetProcessesByName("Cemu");
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    // Cemu keeps the save open and may write its own copy back, so wait until it is closed.
    private async Task WaitUntilCemuClosedAsync(CancellationToken cancellationToken)
    {
        var announced = false;
        while (IsCemuRunning())
        {
            if (!announced)
            {
                announced = true;
                SetStatus(T("CemuRepatchWaiting"));
                AppLog.Info("Cemu is running; course data is checked again once it is closed.", "Repatch");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }
    }

    /// <summary>Returns true when Cemu copies still need data but Cemu is running.</summary>
    private async Task<bool> RepatchCoursesAsync(CancellationToken cancellationToken)
    {
        var downloaded = _store.LoadDownloaded();
        if (downloaded.Count == 0)
        {
            return false;
        }

        var busy = _downloadStates.Where(pair => pair.Value.IsDownloading).Select(pair => pair.Key).ToHashSet();
        var sources = downloaded.Values
            .Where(level => level.LevelId > 0 && !busy.Contains(level.LevelId))
            .Select(level => (Level: level, Folder: ResolveCourseFolder(level)))
            .Where(item => Directory.Exists(item.Folder))
            .ToList();
        var cemuDirectory = _cemuSaveService.ResolveCemuDirectory();
        var profilePaths = string.IsNullOrWhiteSpace(cemuDirectory)
            ? []
            : _cemuSaveService.LoadProfiles(cemuDirectory)
                .Select(profile => _cemuSaveService.GetProfilePath(cemuDirectory, profile))
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        var candidates = await Task.Run(() => FindRepatchCandidates(sources, profilePaths, cancellationToken), cancellationToken);
        if (candidates.Count == 0)
        {
            return false;
        }

        await FetchMissingMiisForRepatchAsync(candidates, downloaded, cancellationToken);

        // Cemu might have been started while the Miis were fetched.
        var cemuRunning = IsCemuRunning();
        var (patchedDownloads, patchedCemu) = await Task.Run(() =>
        {
            int downloads = 0, cemu = 0;
            foreach (var target in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (target.IsCemuCopy && cemuRunning)
                {
                    continue;
                }

                var mii = CourseFilePatcher.TryDecodeMiiStoreData(target.Level.CreatorMiiData);
                if (!FolderNeedsRepatch(target.Folder, target.Level, mii) || !TryPatchCourseFolder(target.Folder, target.Level))
                {
                    continue;
                }

                AppLog.Info(
                    $"Wrote course data of {target.Level.LevelId} into {(target.IsCemuCopy ? "Cemu course " : "")}{target.Folder}.",
                    "Repatch");
                if (target.IsCemuCopy)
                {
                    cemu++;
                }
                else
                {
                    downloads++;
                }
            }

            return (downloads, cemu);
        }, cancellationToken);

        var cemuCopiesWaiting = cemuRunning && candidates.Any(target =>
            target.IsCemuCopy &&
            FolderNeedsRepatch(target.Folder, target.Level, CourseFilePatcher.TryDecodeMiiStoreData(target.Level.CreatorMiiData)));
        if (patchedDownloads == 0 && patchedCemu == 0)
        {
            return cemuCopiesWaiting;
        }

        SetStatus(string.Format(CultureInfo.InvariantCulture, T("CemuRepatchDone"), patchedDownloads, patchedCemu));
        _suppressCemuRepatch = true;
        try
        {
            if (patchedDownloads > 0)
            {
                LoadSavedLevels();
            }

            if (patchedCemu > 0)
            {
                RefreshCemuLevels();
            }
        }
        finally
        {
            _suppressCemuRepatch = false;
        }

        return cemuCopiesWaiting;
    }

    /// <summary>
    /// Downloaded folders and Cemu copies whose course data is missing or wrong, plus those that still
    /// lack a creator Mii that may be fetched. Cemu copies are found by their course data, or by the
    /// level ID of a course the game marked as downloaded.
    /// </summary>
    private static List<RepatchTarget> FindRepatchCandidates(
        List<(LevelInfo Level, string Folder)> sources,
        List<string> profilePaths,
        CancellationToken cancellationToken)
    {
        var result = new List<RepatchTarget>();
        var byBody = new Dictionary<string, LevelInfo>(StringComparer.Ordinal);
        var byId = new Dictionary<long, LevelInfo>();
        foreach (var (level, folder) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadCourseBodyKey(folder) is { } key)
            {
                byBody.TryAdd(key, level);
            }

            byId.TryAdd(level.LevelId, level);
            if (NeedsRepatchOrMii(folder, level))
            {
                result.Add(new RepatchTarget(folder, level, false));
            }
        }

        foreach (var profilePath in profilePaths)
        {
            IEnumerable<string> folders;
            try
            {
                folders = Directory.EnumerateDirectories(profilePath, "course*").ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var folder in folders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var header = CourseHeaderReader.ReadFromFolder(folder);
                if (header.IsOfficialCourse)
                {
                    continue;
                }

                LevelInfo? level = null;
                if (ReadCourseBodyKey(folder) is { } key)
                {
                    byBody.TryGetValue(key, out level);
                }

                if (level == null && header.IsDownloaded && header.LevelId > 0)
                {
                    byId.TryGetValue(header.LevelId, out level);
                }

                if (level == null)
                {
                    continue;
                }

                // Another ID means another upload of the same course; the ID without the flag is the
                // player's own uploaded course. Leave both as they are.
                if (header.LevelId != 0 && header.LevelId != level.LevelId ||
                    header.LevelId == level.LevelId && !header.IsDownloaded)
                {
                    continue;
                }

                if (NeedsRepatchOrMii(folder, level))
                {
                    result.Add(new RepatchTarget(folder, level, true));
                }
            }
        }

        return result;
    }

    private static bool NeedsRepatchOrMii(string folder, LevelInfo level)
    {
        var mii = CourseFilePatcher.TryDecodeMiiStoreData(level.CreatorMiiData);
        return FolderNeedsRepatch(folder, level, mii) ||
               mii == null && CourseHeaderReader.ReadFromFolder(folder).CreatorMiiData == null;
    }

    private static bool FolderNeedsRepatch(string folder, LevelInfo level, byte[]? mii)
    {
        try
        {
            return CourseFilePatcher.FolderNeedsPatch(folder, level.LevelId, mii);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Asks the API for creator Miis the download didn't store, gently and only while no download runs.
    /// Each level is asked at most once per app start.
    /// </summary>
    private async Task FetchMissingMiisForRepatchAsync(
        List<RepatchTarget> candidates,
        Dictionary<string, LevelInfo> downloaded,
        CancellationToken cancellationToken)
    {
        var missing = candidates
            .Select(target => target.Level)
            .Where(level => CourseFilePatcher.TryDecodeMiiStoreData(level.CreatorMiiData) == null &&
                            !_repatchMiiFetchTried.Contains(level.LevelId))
            .DistinctBy(level => level.LevelId)
            .Take(MaxRepatchMiiFetchesPerRun)
            .ToList();
        var fetched = 0;
        foreach (var level in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_downloadStates.Values.Any(state => state.IsDownloading))
            {
                return;
            }

            if (fetched++ > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(900), cancellationToken);
            }

            _repatchMiiFetchTried.Add(level.LevelId);
            LevelInfo? fresh;
            try
            {
                fresh = await _apiClient.GetLevelAsync(_settings, level.LevelId, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                AppLog.Warning($"Could not ask the API for the creator Mii of {level.LevelId}: {ex.Message}", "Repatch");
                return;
            }

            if (string.IsNullOrWhiteSpace(fresh?.CreatorMiiData) ||
                CourseFilePatcher.TryDecodeMiiStoreData(fresh.CreatorMiiData) == null)
            {
                continue;
            }

            // Every entry of this level (also the ones in level packs) gets the Mii. Read the list again,
            // a download may have finished in the meantime.
            foreach (var entry in downloaded.Values.Where(entry => entry.LevelId == level.LevelId))
            {
                entry.CreatorMiiData = fresh.CreatorMiiData;
            }

            var current = _store.LoadDownloaded();
            foreach (var entry in current.Values.Where(entry => entry.LevelId == level.LevelId))
            {
                entry.CreatorMiiData = fresh.CreatorMiiData;
            }

            _store.SaveDownloaded(current);
        }
    }
}
