using System.Buffers.Binary;
using System.Text.Json;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Services;

public sealed class LevelDownloadService(
    ProjectPaths paths,
    JsonStore store,
    HttpMessageHandler? handler = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    /// <summary>The capture to download; <paramref name="LaterUrl"/> is the last capture, if there is another one.</summary>
    internal sealed record ArchiveLocation(string Url, string? LaterUrl = null);

    /// <summary>The capture is an error page the archive saved: no reason to slow down, and trying again is useless.</summary>
    private sealed class ArchivedErrorException(System.Net.HttpStatusCode status)
        : HttpRequestException($"The archived copy is an error page ({(int)status}).", null, status);

    /// <summary>The archive answered 503 for one capture although the lookup worked.</summary>
    private sealed class CaptureUnavailableException()
        : HttpRequestException("The archived copy answers 503.", null, System.Net.HttpStatusCode.ServiceUnavailable);

    private static readonly TimeSpan WaybackAttemptTimeout = TimeSpan.FromSeconds(15);
    private static readonly byte[] AshHeader = "ASH0"u8.ToArray();
    private static readonly string[] PartBaseNames = ["thumbnail0", "course_data", "course_data_sub", "thumbnail1"];
    private static readonly string[] OutputNames = ["thumbnail0.tnl", "course_data.cdt", "course_data_sub.cdt", "thumbnail1.tnl"];
    private readonly HttpClient _httpClient = handler == null ? new() : new(handler);

    /// <summary>
    /// The packed archive file of a finished download, right before it is deleted (the opt-in
    /// contribution sends it along if the level database lacks the level). Raised on a worker thread.
    /// </summary>
    public event Action<LevelInfo, byte[]>? PackedCourseDownloaded;

    /// <summary>
    /// The shared archive budget (saved across restarts). Every Wayback request of a download is charged
    /// to it, and a download waits while the Wayback Machine asked for a pause.
    /// </summary>
    public PreviewPolicy? ArchivePolicy { get; set; }

    /// <summary>Longest pause a download waits for; a longer one ends the download with a clear message.</summary>
    private static readonly TimeSpan MaxArchiveWait = TimeSpan.FromMinutes(5);

    /// <summary>Waits while the Wayback Machine asked all archive traffic to pause.</summary>
    private async Task WaitForArchivePauseAsync(CancellationToken cancellationToken)
    {
        if (ArchivePolicy is not { } policy)
        {
            return;
        }

        var remaining = policy.CooldownUntil - policy.Now;
        if (remaining <= TimeSpan.Zero)
        {
            return;
        }

        if (remaining > MaxArchiveWait)
        {
            throw new HttpRequestException(
                $"The Wayback Machine asked for a pause until {policy.CooldownUntil.ToLocalTime():HH:mm}. Please try again after that.");
        }

        AppLog.Info($"The Wayback Machine asked for a pause; waiting {remaining.TotalSeconds:0} s.");
        await _delay(remaining, cancellationToken);
    }

    public async Task DownloadAsync(
        LevelInfo level,
        string? packFolder,
        IProgress<string> status,
        CancellationToken cancellationToken,
        Smm1CoursePackage? cachedPackage = null)
    {
        var targetRoot = string.IsNullOrWhiteSpace(packFolder)
            ? paths.DownloadCacheDirectory
            : Path.Combine(paths.LevelPacksDirectory, packFolder);
        var targetDirectory = string.IsNullOrWhiteSpace(packFolder)
            ? Path.Combine(targetRoot, level.LevelId.ToString())
            : Path.Combine(targetRoot, GetCourseFolderName(level));

        if (Directory.Exists(targetDirectory))
        {
            throw new InvalidOperationException("Level folder already exists.");
        }

        var packedFile = Path.Combine(targetRoot, GetPackedFileName(level));
        try
        {
            Directory.CreateDirectory(targetRoot);
            if (cachedPackage != null)
            {
                // The previewed capture was already fetched and validated: no archive request is needed.
                status.Report("Using previewed course package...");
                await File.WriteAllBytesAsync(packedFile, cachedPackage.CopyRaw(), cancellationToken);
            }
            else
            {
                status.Report("Fetching Wayback Machine URL...");
                var archiveUrl = await FetchArchiveUrlWithRetriesAsync(level.Url, cancellationToken);
                if (archiveUrl == null)
                {
                    throw new InvalidOperationException("No archived version found on Wayback Machine.");
                }

                status.Report("Downloading packed course file...");
                await DownloadFileAsync(level.LevelId, archiveUrl, packedFile, cancellationToken);
            }

            await Task.Run(() =>
            {
                status.Report("Splitting course file...");
                SplitAshFile(packedFile, targetDirectory);

                status.Report("Preparing course files...");
                PrepareCourseParts(targetDirectory, status, cancellationToken);
                if (cachedPackage != null)
                {
                    VerifyPublishedMembers(targetDirectory, cachedPackage);
                }

                status.Report("Patching course files...");
                CourseFilePatcher.PatchFolder(targetDirectory, level.LevelId, level.CreatorMiiData);
            }, cancellationToken);

            if (PackedCourseDownloaded is { } downloaded)
            {
                downloaded(level, await File.ReadAllBytesAsync(packedFile, cancellationToken));
            }

            File.Delete(packedFile);
            level.Pack = ResolvePackName(packFolder);
            level.Folder = targetDirectory;
            AddDownloadedLevel(level, packFolder);
            status.Report("Download complete.");
        }
        catch
        {
            CleanupFailedDownload(level, packFolder, packedFile, targetDirectory);
            throw;
        }
    }

    public void Delete(LevelInfo level)
    {
        var packs = store.LoadLevelPacks();
        var target = ResolveLevelFolder(level, packs);

        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }

        var downloaded = store.LoadDownloaded();
        downloaded.Remove(level.LevelId.ToString());
        if (!string.IsNullOrWhiteSpace(level.Pack))
        {
            downloaded.Remove($"{level.LevelId}_{level.Pack}");
        }

        store.SaveDownloaded(downloaded);
    }

    public void CleanupFailedDownload(LevelInfo level, string? packFolder)
    {
        var targetRoot = string.IsNullOrWhiteSpace(packFolder)
            ? paths.DownloadCacheDirectory
            : Path.Combine(paths.LevelPacksDirectory, packFolder);
        var targetDirectory = string.IsNullOrWhiteSpace(packFolder)
            ? Path.Combine(targetRoot, level.LevelId.ToString())
            : Path.Combine(targetRoot, GetCourseFolderName(level));
        var packedFile = Path.Combine(targetRoot, GetPackedFileName(level));
        CleanupFailedDownload(level, packFolder, packedFile, targetDirectory);
    }

    private void CleanupFailedDownload(LevelInfo level, string? packFolder, string packedFile, string targetDirectory)
    {
        if (File.Exists(packedFile))
        {
            File.Delete(packedFile);
        }

        if (Directory.Exists(targetDirectory))
        {
            Directory.Delete(targetDirectory, true);
        }

        var downloaded = store.LoadDownloaded();
        downloaded.Remove(level.LevelId.ToString());
        var packName = ResolvePackName(packFolder);
        if (!string.IsNullOrWhiteSpace(packName))
        {
            downloaded.Remove($"{level.LevelId}_{packName}");
        }

        foreach (var key in downloaded
                     .Where(item => item.Value.LevelId == level.LevelId &&
                                    (string.IsNullOrWhiteSpace(packName) ||
                                     string.Equals(item.Value.Pack, packName, StringComparison.OrdinalIgnoreCase)))
                     .Select(item => item.Key)
                     .ToList())
        {
            downloaded.Remove(key);
        }

        store.SaveDownloaded(downloaded);
        level.Pack = null;
        level.Folder = "";
    }

    public void RemovePackFolder(string packName, string packFolder)
    {
        var packRoot = Path.Combine(paths.LevelPacksDirectory, packFolder);
        var downloaded = store.LoadDownloaded();

        if (Directory.Exists(packRoot))
        {
            foreach (var courseDirectory in Directory.EnumerateDirectories(packRoot).ToList())
            {
                var levelId = TryReadLevelIdFromFolder(courseDirectory);
                if (levelId <= 0)
                {
                    continue;
                }

                var targetDirectory = Path.Combine(paths.DownloadCacheDirectory, levelId.ToString());
                if (!Directory.Exists(targetDirectory))
                {
                    Directory.CreateDirectory(paths.DownloadCacheDirectory);
                    Directory.Move(courseDirectory, targetDirectory);
                }

                var packKey = $"{levelId}_{packName}";
                downloaded.TryGetValue(packKey, out var level);
                if (level == null)
                {
                    level = downloaded.Values.FirstOrDefault(item =>
                        item.LevelId == levelId &&
                        string.Equals(item.Pack, packName, StringComparison.OrdinalIgnoreCase));
                }

                if (level != null)
                {
                    downloaded.Remove(packKey);
                    foreach (var duplicateKey in downloaded
                                 .Where(item => item.Value.LevelId == levelId &&
                                                string.Equals(item.Value.Pack, packName, StringComparison.OrdinalIgnoreCase))
                                 .Select(item => item.Key)
                                 .ToList())
                    {
                        downloaded.Remove(duplicateKey);
                    }

                    level.Pack = null;
                    level.Folder = targetDirectory;
                    downloaded[levelId.ToString()] = level;
                }
            }

            if (Directory.Exists(packRoot))
            {
                Directory.Delete(packRoot, true);
            }
        }

        var packs = store.LoadLevelPacks();
        packs.Remove(packName);
        store.SaveLevelPacks(packs);
        store.SaveDownloaded(downloaded);
    }

    public void MoveToPack(LevelInfo level, string? targetPackName)
    {
        targetPackName = string.IsNullOrWhiteSpace(targetPackName) ? null : targetPackName.Trim();
        var sourcePackName = string.IsNullOrWhiteSpace(level.Pack) ? null : level.Pack.Trim();
        var packs = store.LoadLevelPacks();
        if (!string.IsNullOrWhiteSpace(targetPackName) && !packs.TryGetValue(targetPackName, out _))
        {
            throw new InvalidOperationException($"Level pack '{targetPackName}' does not exist.");
        }

        var sourceDirectory = ResolveLevelFolder(level, packs);
        var targetDirectory = ResolveMoveTargetFolder(level, targetPackName, packs);
        var sameDirectory = string.Equals(
            Path.GetFullPath(sourceDirectory),
            Path.GetFullPath(targetDirectory),
            StringComparison.OrdinalIgnoreCase);

        if (!sameDirectory)
        {
            if (!Directory.Exists(sourceDirectory))
            {
                throw new DirectoryNotFoundException($"Level folder was not found: {sourceDirectory}");
            }

            if (Directory.Exists(targetDirectory))
            {
                throw new InvalidOperationException("The level already exists in the target folder.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetDirectory) ?? paths.DownloadCacheDirectory);
            Directory.Move(sourceDirectory, targetDirectory);
        }

        var downloaded = store.LoadDownloaded();
        var sourceKey = string.IsNullOrWhiteSpace(sourcePackName)
            ? level.LevelId.ToString()
            : $"{level.LevelId}_{sourcePackName}";
        var targetKey = string.IsNullOrWhiteSpace(targetPackName)
            ? level.LevelId.ToString()
            : $"{level.LevelId}_{targetPackName}";
        downloaded.Remove(sourceKey);
        downloaded.Remove(targetKey);
        foreach (var key in downloaded
                     .Where(item => item.Value.LevelId == level.LevelId &&
                                    (string.Equals(item.Value.Pack ?? "", sourcePackName ?? "", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(item.Value.Pack ?? "", targetPackName ?? "", StringComparison.OrdinalIgnoreCase)))
                     .Select(item => item.Key)
                     .ToList())
        {
            downloaded.Remove(key);
        }

        level.Pack = targetPackName;
        level.Folder = targetDirectory;
        downloaded[targetKey] = level;
        store.SaveDownloaded(downloaded);
    }

    public async Task ResetOfficialCoursesAsync(IProgress<string> status, CancellationToken cancellationToken)
    {
        var source = Path.Combine(paths.OfficialCoursesDirectory, "OriginalFiles");
        var target = Path.Combine(paths.OfficialCoursesDirectory, "CourseFiles");
        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }

        Directory.CreateDirectory(target);
        if (!Directory.Exists(source))
        {
            Directory.CreateDirectory(source);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = Path.GetFileName(file);
            status.Report($"Resetting official course {id}...");
            await Task.Run(() =>
            {
                SplitAshFile(file, Path.Combine(target, id));
                PrepareCourseParts(Path.Combine(target, id), status, cancellationToken);
            }, cancellationToken);
        }
    }

    private async Task<ArchiveLocation?> FetchArchiveUrlWithRetriesAsync(string originalUrl, CancellationToken cancellationToken)
    {
        Exception? lastException = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var result = await FetchArchiveUrlAsync(originalUrl, cancellationToken);
                if (result != null)
                {
                    return result;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = new TimeoutException($"Wayback Machine URL lookup timed out after {WaybackAttemptTimeout.TotalSeconds:0} seconds.");
            }
            catch (HttpRequestException ex)
            {
                lastException = ex;
                if (DownloadProblem.Classify(ex) == ConnectionProblemKind.Certificate)
                {
                    break; // it stays refused
                }
            }

            if (attempt < 2)
            {
                // gently: 10 s, then 30 s (the pause the archive asks for comes on top)
                await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 10 : 30), cancellationToken);
            }
        }

        if (lastException != null)
        {
            throw new InvalidOperationException(
                $"Could not fetch a Wayback Machine URL for {originalUrl}. Last error: {lastException.Message}",
                lastException);
        }

        return null;
    }

    private async Task<ArchiveLocation?> FetchArchiveUrlAsync(string originalUrl, CancellationToken cancellationToken)
    {
        Exception? sparklineException = null;
        try
        {
            var sparklineResult = await FetchArchiveUrlFromSparklineAsync(originalUrl, cancellationToken);
            if (sparklineResult != null)
            {
                return sparklineResult;
            }
        }
        catch (Exception ex) when (IsRetryableWaybackException(ex, cancellationToken))
        {
            sparklineException = ex;
        }

        try
        {
            return await FetchArchiveUrlFromAvailabilityAsync(originalUrl, cancellationToken);
        }
        catch (Exception ex) when (IsRetryableWaybackException(ex, cancellationToken))
        {
            throw sparklineException ?? ex;
        }
    }

    private async Task<ArchiveLocation?> FetchArchiveUrlFromSparklineAsync(string originalUrl, CancellationToken cancellationToken)
    {
        var encoded = Uri.EscapeDataString(originalUrl);
        var apiUrl = $"https://web.archive.org/__wb/sparkline?output=json&url={encoded}&collection=web";
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        AddWaybackHeaders(request);
        request.Headers.TryAddWithoutValidation("Referer", $"https://web.archive.org/web/20240000000000*/{encoded}");
        using var response = await SendWaybackRequestAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("first_ts", out var firstTs) ||
            firstTs.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var timestamp = firstTs.GetString();
        if (string.IsNullOrWhiteSpace(timestamp))
        {
            return null;
        }

        var last = document.RootElement.TryGetProperty("last_ts", out var lastTs) && lastTs.ValueKind == JsonValueKind.String
            ? lastTs.GetString()
            : null;
        return new ArchiveLocation(
            BuildWaybackDownloadUrl(timestamp, originalUrl),
            string.IsNullOrWhiteSpace(last) || last == timestamp ? null : BuildWaybackDownloadUrl(last, originalUrl));
    }

    private async Task<ArchiveLocation?> FetchArchiveUrlFromAvailabilityAsync(string originalUrl, CancellationToken cancellationToken)
    {
        var encoded = Uri.EscapeDataString(originalUrl);
        var apiUrl = $"https://archive.org/wayback/available?url={encoded}";
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        AddWaybackHeaders(request);
        request.Headers.TryAddWithoutValidation("Referer", $"https://web.archive.org/web/*/{encoded}");
        using var response = await SendWaybackRequestAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("archived_snapshots", out var snapshots) ||
            !snapshots.TryGetProperty("closest", out var closest) ||
            !closest.TryGetProperty("available", out var available) ||
            available.ValueKind != JsonValueKind.True ||
            !closest.TryGetProperty("timestamp", out var timestampElement))
        {
            return null;
        }

        var timestamp = timestampElement.GetString();
        return string.IsNullOrWhiteSpace(timestamp)
            ? null
            : new ArchiveLocation(BuildWaybackDownloadUrl(timestamp, originalUrl));
    }

    /// <summary>
    /// Waits for a URL lookup slot of the shared budget: downloads go first, but never past the hard limit
    /// (25 lookups per minute for the whole app), so the archive's per-connection limit cannot be reached.
    /// </summary>
    private async Task AcquireLookupAsync(CancellationToken cancellationToken)
    {
        if (ArchivePolicy is not { } policy)
        {
            return;
        }

        await WaitForArchivePauseAsync(cancellationToken);
        var logged = false;
        // first in the queue: while this waits, nothing else starts
        using var queued = policy.Queue(ArchivePriority.OwnDownload);
        while (!policy.TryStartLookup(out var wait))
        {
            if (wait > MaxArchiveWait)
            {
                await WaitForArchivePauseAsync(cancellationToken); // throws with the time it ends
            }

            if (!logged)
            {
                AppLog.Info($"Archive limit reached for this minute; the download waits {wait.TotalSeconds:0} s.");
                logged = true;
            }

            await Task.Delay(wait, cancellationToken);
        }
    }

    private async Task<HttpResponseMessage> SendWaybackRequestAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await AcquireLookupAsync(cancellationToken);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(WaybackAttemptTimeout);
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, timeoutCts.Token);
        }
        catch (HttpRequestException ex)
        {
            DownloadProblem.SetHost(ex, request.RequestUri);
            throw;
        }

        // the lookup itself was counted when it started; a 429/503 pauses all archive traffic
        ArchivePolicy?.Charge(startsChain: false, response.Content.Headers.ContentLength ?? 0, response.StatusCode, response.Headers.RetryAfter);
        return response;
    }

    private static void AddWaybackHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("User-Agent", ArchiveUserAgent.Value);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "de,en-US;q=0.7,en;q=0.3");
        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
    }

    private static string BuildWaybackDownloadUrl(string timestamp, string originalUrl)
    {
        return $"https://web.archive.org/web/{timestamp}if_/{originalUrl}";
    }

    private static bool IsRetryableWaybackException(Exception ex, CancellationToken cancellationToken)
    {
        return !cancellationToken.IsCancellationRequested &&
               (ex is OperationCanceledException or HttpRequestException);
    }

    /// <summary>
    /// Downloads the packed course file. The Wayback Machine answers 503/502/504/429 when it is busy or
    /// wants fewer requests: wait 30 s, then 90 s (and at least as long as the shared pause it asked for) and
    /// try again, twice at most. Every attempt is charged to the shared archive budget.
    /// A broken archive entry is no slow-down: an archived error page is replaced by the last capture, and a 503 of
    /// this one level is tried once more after a minute. A connection that fails or breaks off is tried again after
    /// 5 s and 15 s, except for a refused certificate, which stays refused.
    /// </summary>
    internal async Task DownloadFileAsync(long levelId, ArchiveLocation location, string outputPath, CancellationToken cancellationToken)
    {
        TimeSpan[] waits = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90)];
        var (url, later) = location;
        TimeSpan[] connectionWaits = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];
        var connectionTries = 0;
        var triedAgain = false;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await DownloadFileOnceAsync(levelId, url, outputPath, cancellationToken);
                return;
            }
            catch (ArchivedErrorException ex)
            {
                if (later == null)
                {
                    throw new HttpRequestException(
                        $"The Wayback Machine only has an error page ({(int)ex.StatusCode!}) for this level, not the course file.",
                        ex, ex.StatusCode);
                }

                AppLog.Info($"Level {levelId}: the first archived copy is an error page ({(int)ex.StatusCode!}); trying the last one.");
                url = later;
                later = null;
                attempt--; // no wait and no try used up: this is a different capture
            }
            catch (CaptureUnavailableException ex)
            {
                if (triedAgain)
                {
                    throw new HttpRequestException(
                        "The archived copy of this level cannot be read right now (503). Other levels still work; please try this one again later.",
                        ex, ex.StatusCode);
                }

                triedAgain = true;
                AppLog.Info($"Level {levelId}: the archived copy answers 503 although the lookup works; one more try in {WaybackPreviewFetcher.BrokenCaptureWait.TotalSeconds:0} s.");
                await _delay(WaybackPreviewFetcher.BrokenCaptureWait, cancellationToken);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.ServiceUnavailable
                                                      or System.Net.HttpStatusCode.BadGateway
                                                      or System.Net.HttpStatusCode.GatewayTimeout
                                                      or System.Net.HttpStatusCode.TooManyRequests)
            {
                if (attempt >= waits.Length)
                {
                    throw new HttpRequestException(
                        $"The Wayback Machine is busy right now ({(int)ex.StatusCode!}). Please try again in a few minutes.",
                        ex, ex.StatusCode);
                }

                // the shared pause (set by a 429/503) is waited for before the next request as well
                AppLog.Info($"The Wayback Machine answered {(int)ex.StatusCode!}; trying again in {waits[attempt].TotalSeconds:0} s at the earliest.");
                await _delay(waits[attempt], cancellationToken);
            }
            catch (Exception ex) when (IsRetryableWaybackException(ex, cancellationToken) &&
                                       connectionTries < connectionWaits.Length &&
                                       DownloadProblem.Classify(ex) is { } problem and not ConnectionProblemKind.Certificate)
            {
                var wait = connectionWaits[connectionTries++];
                attempt--; // the waits for a busy archive are counted separately
                AppLog.Warning($"Level {levelId}: no connection to the Wayback Machine ({problem}); trying again in {wait.TotalSeconds:0} s.", exception: ex);
                await _delay(wait, cancellationToken);
            }
        }
    }

    private async Task DownloadFileOnceAsync(long levelId, string url, string outputPath, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", ArchiveUserAgent.Value);
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
        request.Headers.TryAddWithoutValidation("Accept-Language", "de,en-US;q=0.7,en;q=0.3");
        request.Headers.TryAddWithoutValidation("Connection", "keep-alive");
        request.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");

        await WaitForArchivePauseAsync(cancellationToken);
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (Exception ex)
        {
            DownloadProblem.SetHost(ex, request.RequestUri);
            ArchivePolicy?.Charge(startsChain: false, 0);
            throw;
        }

        using (response)
        {
            if (WaybackPreviewFetcher.IsArchivedError(response))
            {
                ArchivePolicy?.Charge(startsChain: false, 0);
                throw new ArchivedErrorException(response.StatusCode);
            }

            // a 503 for this one level is no slow-down yet; one with Retry-After or for a second level is
            if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter == null &&
                ArchivePolicy?.CaptureUnavailable(levelId) != true)
            {
                ArchivePolicy?.Charge(startsChain: false, 0);
                throw new CaptureUnavailableException();
            }

            if (!response.IsSuccessStatusCode)
            {
                ArchivePolicy?.Charge(startsChain: false, 0, response.StatusCode, response.Headers.RetryAfter);
                throw new HttpRequestException(
                    $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    null, response.StatusCode);
            }

            ArchivePolicy?.CaptureArrived();
            long bytes = 0;
            try
            {
                // read completely first, so a broken connection is not mixed up with a disk error
                var data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                bytes = data.Length;
                await File.WriteAllBytesAsync(outputPath, data, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                DownloadProblem.SetHost(ex, request.RequestUri);
                throw;
            }
            finally
            {
                ArchivePolicy?.Charge(startsChain: false, bytes);
            }
        }
    }

    private void SplitAshFile(string inputFile, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);
        if (File.Exists(paths.SoundFile))
        {
            File.Copy(paths.SoundFile, Path.Combine(targetDirectory, "sound.bwv"), true);
        }

        var data = File.ReadAllBytes(inputFile);
        var starts = FindAshParts(data).ToList();
        if (starts.Count == 0)
        {
            throw new InvalidDataException("No ASH course parts found in downloaded file.");
        }

        for (var i = 0; i < starts.Count && i < PartBaseNames.Length; i++)
        {
            var start = starts[i];
            var end = i + 1 < starts.Count ? starts[i + 1] : data.Length;
            File.WriteAllBytes(Path.Combine(targetDirectory, PartBaseNames[i]), data[start..end]);
        }
    }

    private void PrepareCourseParts(string targetDirectory, IProgress<string> status, CancellationToken cancellationToken)
    {
        for (var i = 0; i < PartBaseNames.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.Combine(targetDirectory, PartBaseNames[i]);
            if (!File.Exists(source))
            {
                continue;
            }

            var output = Path.Combine(targetDirectory, OutputNames[i]);
            status.Report($"Decompressing {OutputNames[i]}...");
            try
            {
                AshExtractor.ExtractFile(source, output);
            }
            catch (InvalidDataException) when (IsOptionalThumbnailPart(i))
            {
                status.Report($"Skipping damaged optional thumbnail {OutputNames[i]}.");
            }

            File.Delete(source);
        }
    }

    /// <summary>Independently re-reads the published members and compares them with the validated package.</summary>
    private static void VerifyPublishedMembers(string targetDirectory, Smm1CoursePackage package)
    {
        foreach (var member in package.Members)
        {
            var path = Path.Combine(targetDirectory, CourseRoles.FileName(member.Role));
            var hash = File.Exists(path)
                ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))
                : "";
            if (!string.Equals(hash, member.Sha256, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Published {CourseRoles.FileName(member.Role)} does not match the previewed package.");
            }
        }
    }

    private static bool IsOptionalThumbnailPart(int partIndex)
    {
        return partIndex is 0 or 3;
    }

    private void AddDownloadedLevel(LevelInfo level, string? packFolder)
    {
        var downloaded = store.LoadDownloaded();
        var packName = ResolvePackName(packFolder);
        var key = string.IsNullOrWhiteSpace(packName) ? level.LevelId.ToString() : $"{level.LevelId}_{packName}";
        downloaded[key] = level;
        store.SaveDownloaded(downloaded);
    }

    private string ResolveLevelFolder(LevelInfo level, Dictionary<string, string> packs)
    {
        if (!string.IsNullOrWhiteSpace(level.Folder) && Directory.Exists(level.Folder))
        {
            return level.Folder;
        }

        if (string.IsNullOrWhiteSpace(level.Pack))
        {
            return Path.Combine(paths.DownloadCacheDirectory, level.LevelId.ToString());
        }

        var packFolder = packs.GetValueOrDefault(level.Pack, level.Pack);
        var packRoot = Path.Combine(paths.LevelPacksDirectory, packFolder);
        var namedFolder = Path.Combine(packRoot, GetCourseFolderName(level));
        return Directory.Exists(namedFolder)
            ? namedFolder
            : Path.Combine(packRoot, level.LevelId.ToString());
    }

    private string ResolveMoveTargetFolder(LevelInfo level, string? targetPackName, Dictionary<string, string> packs)
    {
        if (string.IsNullOrWhiteSpace(targetPackName))
        {
            return Path.Combine(paths.DownloadCacheDirectory, level.LevelId.ToString());
        }

        var packFolder = packs[targetPackName];
        return Path.Combine(paths.LevelPacksDirectory, packFolder, GetCourseFolderName(level));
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

    private string? ResolvePackName(string? packFolder)
    {
        if (string.IsNullOrWhiteSpace(packFolder))
        {
            return null;
        }

        var packs = store.LoadLevelPacks();
        return packs.FirstOrDefault(item => item.Value == packFolder).Key ?? packFolder;
    }

    private static string GetPackedFileName(LevelInfo level)
    {
        if (Uri.TryCreate(level.Url, UriKind.Absolute, out var uri))
        {
            var fileName = Path.GetFileName(uri.LocalPath).TrimStart('0');
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }
        }

        return $"{level.LevelId}-00001";
    }

    private static string GetCourseFolderName(LevelInfo level)
    {
        var safeName = SanitizeFolderName(string.IsNullOrWhiteSpace(level.Name) ? level.LevelId.ToString() : level.Name);
        return $"{safeName}_{level.LevelId}";
    }

    private static string SanitizeFolderName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var chars = value
            .Trim()
            .Select(character => invalid.Contains(character) ? '_' : character)
            .Select(character => char.IsControl(character) ? '_' : character);
        var sanitized = string.Concat(chars).Trim(' ', '.', '_');
        return string.IsNullOrWhiteSpace(sanitized) ? "Unnamed_Course" : sanitized;
    }

    private static IEnumerable<int> FindAshParts(byte[] data)
    {
        for (var i = 0; i <= data.Length - AshHeader.Length; i++)
        {
            if (data.AsSpan(i, AshHeader.Length).SequenceEqual(AshHeader))
            {
                if (IsPlausibleAshStart(data, i))
                {
                    yield return i;
                }
            }
        }
    }

    private static bool IsPlausibleAshStart(byte[] data, int start)
    {
        if (start < 0 || start + 0x10 > data.Length)
        {
            return false;
        }

        var decompressedSize = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 4, 4)) & 0x00FFFFFFu;
        if (decompressedSize == 0)
        {
            return false;
        }

        var secondStreamOffset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 8, 4));
        return secondStreamOffset >= 0x10 && start + secondStreamOffset + 4 <= data.Length;
    }
}
