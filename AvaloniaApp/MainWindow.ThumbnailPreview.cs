using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Thumbnails of search results (every row and the selected course). Source priority: verified local
/// course files, the thumbnail disk cache, the settled in-memory preview package, a matching running
/// acquisition, a new (opt-in, rate-limited) acquisition, then a placeholder. Previews never create
/// course files or touch download history; only validated thumbnails go into the disk cache.
/// </summary>
public partial class MainWindow
{
    private CoursePreviewCoordinator? _previewCoordinator;
    private PreviewIdentity? _previewIdentity;
    private long _searchGeneration;
    private long _previewImageGeneration;
    private Bitmap? _previewThumbnailBitmap;
    private Bitmap? _previewStripBitmap;
    private ThumbnailDiskCache? _thumbnailDiskCache;
    private readonly List<(LevelInfo Level, Bitmap Bitmap)> _rowThumbnailBitmaps = new();
    private readonly List<(LevelInfo Level, Bitmap Bitmap)> _rowCourseStartBitmaps = new();
    private readonly List<(LevelInfo Level, Bitmap Bitmap)> _profileCourseStartBitmaps = new();
    private long _profileGeneration;

    private const int DefaultThumbnailCacheLimitMb = 100;
    private const int MaxThumbnailCacheLimitMb = 10000;

    private long ThumbnailCacheLimitBytes =>
        Math.Clamp(_settings.ThumbnailCacheLimitMb, 0, MaxThumbnailCacheLimitMb) * 1024L * 1024L;

    /// <summary>
    /// Archive budget shared by previews, the local server and the contribution (10 chains per minute);
    /// downloads are charged to it. Saved in the data folder so a restart keeps the limits.
    /// </summary>
    private readonly PreviewPolicy _previewPolicy;

    private void InitializeThumbnailPreview()
    {
        var fetcher = WaybackPreviewFetcher.CreateDefault(ArchiveUserAgent.Value.TrimEnd(')') + "; previews, at most 10 per minute)");
        _previewCoordinator = new CoursePreviewCoordinator(
            _previewPolicy,
            fetcher.FetchAsync,
            () => _settings.DownloadThumbnailsOnSearch,
            action => Dispatcher.UIThread.Post(action));
        _previewCoordinator.Updated += OnPreviewUpdated;
        _previewCoordinator.PackageAcquired += OnPreviewPackageAcquired;
        _thumbnailDiskCache = new ThumbnailDiskCache(Path.Combine(_paths.DataDirectory, "ThumbnailCache"), () => ThumbnailCacheLimitBytes);
        InitializeThumbnailUpscale();
        MainTabs.PropertyChanged += (_, e) =>
        {
            if (e.Property == SelectingItemsControl.SelectedItemProperty)
            {
                // Another tab is a compact presentation: running optional work stops, a settled package stays.
                _previewCoordinator?.SetVisible(ReferenceEquals(MainTabs.SelectedItem, DownloadTab));
                if (ReferenceEquals(MainTabs.SelectedItem, SettingsTab))
                {
                    UpdateThumbnailCacheSizeText();
                }
            }
        };
    }

    private void DisposeThumbnailPreview()
    {
        DisposeThumbnailUpscale();
        _previewCoordinator?.Dispose();
        _previewCoordinator = null;
        _previewIdentity = null;
        _previewImageGeneration++;
        ClearPreviewImages();
        ReleaseRowThumbnails();
        ReleaseProfileCourseStarts();
    }

    /// <summary>A new result set replaces every row, so earlier preview proof no longer applies.</summary>
    private void BeginNewSearchGeneration()
    {
        _searchGeneration++;
        RetireSearchThumbnails();
        _previewCoordinator?.SetBackground(Array.Empty<PreviewIdentity>());
        ReleaseRowThumbnails();
    }

    /// <summary>
    /// A row was added to the results: show its cached thumbnail, or queue it for an archive preview
    /// (runs only with the setting on, after the selection, within the shared 10-per-minute budget).
    /// </summary>
    private void QueueSearchRowThumbnail(LevelInfo level)
    {
        if (level.Thumbnail != null || _previewCoordinator == null || _thumbnailDiskCache == null)
        {
            return;
        }

        var target = ArchiveTarget.TryCreate(level.LevelId, level.Url);
        if (target == null)
        {
            return;
        }

        var identity = new PreviewIdentity(_settings.ApiLink, level, _searchGeneration, target);
        if (_thumbnailDiskCache.Contains(target))
        {
            _ = ShowCachedRowThumbnailAsync(identity, queueOnMiss: true);
            return;
        }

        _previewCoordinator.AddBackground([identity]);
    }

    private async Task ShowCachedRowThumbnailAsync(PreviewIdentity identity, bool queueOnMiss)
    {
        var cache = _thumbnailDiskCache;
        if (cache == null)
        {
            return;
        }

        Bitmap? bitmap = null;
        try
        {
            bitmap = await Task.Run(() =>
            {
                var entry = cache.TryLoad(identity.Target);
                return entry?.Thumbnail == null ? null : TnlThumbnail.Decode(CourseRole.Thumbnail, entry.Thumbnail, out _);
            });
        }
        catch
        {
        }

        if (bitmap == null)
        {
            if (queueOnMiss && identity.Generation == _searchGeneration)
            {
                _previewCoordinator?.AddBackground([identity]);
            }

            return;
        }

        SetRowThumbnail(identity, bitmap);
    }

    private void SetRowThumbnail(PreviewIdentity identity, Bitmap bitmap)
    {
        if (identity.Generation != _searchGeneration || identity.Owner is not LevelInfo level || level.Thumbnail != null)
        {
            bitmap.Dispose();
            return;
        }

        level.Thumbnail = bitmap;
        _rowThumbnailBitmaps.Add((level, bitmap));
    }

    /// <summary>Row thumbnails created here are detached from their rows first, then released.</summary>
    private void ReleaseRowThumbnails()
    {
        foreach (var (level, bitmap) in _rowThumbnailBitmaps)
        {
            if (ReferenceEquals(level.Thumbnail, bitmap))
            {
                level.Thumbnail = null;
            }

            bitmap.Dispose();
        }

        _rowThumbnailBitmaps.Clear();

        ReleaseCourseStarts(_rowCourseStartBitmaps);
    }

    private static void ReleaseCourseStarts(List<(LevelInfo Level, Bitmap Bitmap)> bitmaps)
    {
        foreach (var (level, bitmap) in bitmaps)
        {
            if (ReferenceEquals(level.CourseStartImage, bitmap))
            {
                level.CourseStartImage = null;
            }

            bitmap.Dispose();
        }

        bitmaps.Clear();
    }

    /// <summary>Another profile replaces every profile row.</summary>
    private void ReleaseProfileCourseStarts()
    {
        _profileGeneration++;
        ReleaseCourseStarts(_profileCourseStartBitmaps);
    }

    /// <summary>
    /// Profiles load all their levels at once (world records can be thousands), so a course start is only
    /// rendered when its row scrolls into view.
    /// </summary>
    private async void ProfileLevelsListBox_OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (ProfileLevelsListBox.Items[e.Index] is LevelInfo { Thumbnail: null } level)
        {
            var generation = _profileGeneration;
            await RenderCourseStartAsync(level, _profileCourseStartBitmaps, () => generation == _profileGeneration);
        }
    }

    /// <summary>
    /// The API sends the main course file with every search result: render the course start as a
    /// stand-in until (or instead of) a real thumbnail.
    /// </summary>
    private async Task RenderSearchRowCourseStartAsync(LevelInfo level)
    {
        var generation = _searchGeneration;
        if (await RenderCourseStartAsync(level, _rowCourseStartBitmaps, () => generation == _searchGeneration) &&
            ReferenceEquals(SearchResultsListBox.SelectedItem, level) && SearchThumbnailImage.Source == null)
        {
            ShowCourseStartFallback(level);
        }
    }

    /// <summary>
    /// Renders the course start from the supplied course file, unless the rows were replaced meanwhile.
    /// The bitmap is added to <paramref name="owned"/>, which releases it later.
    /// </summary>
    private async Task<bool> RenderCourseStartAsync(LevelInfo level, List<(LevelInfo Level, Bitmap Bitmap)> owned, Func<bool> isCurrent)
    {
        if (level.SuppliedCourseAsh is not { } ash || level.CourseStartImage != null)
        {
            return false;
        }

        CoursePreview? course;
        try
        {
            course = await Task.Run(() => _courseParser.ParseCompressed(ash));
        }
        catch
        {
            return false;
        }

        if (!isCurrent() || level.CourseStartImage != null)
        {
            return false;
        }

        try
        {
            var bitmap = CoursePreviewControl.RenderStartSection(course);
            level.CourseStartImage = bitmap;
            owned.Add((level, bitmap));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The big preview of the selected course falls back to the rendered course start.</summary>
    private void ShowCourseStartFallback(LevelInfo level)
    {
        if (level.CourseStartImage == null || _previewThumbnailBitmap != null)
        {
            return;
        }

        SearchThumbnailImage.Source = level.CourseStartImage;
        SetPreviewStatus(TP("PreviewCourseStart"));
    }

    /// <summary>Every validated preview package: keep its thumbnails on disk and fill the row.</summary>
    private void OnPreviewPackageAcquired(PreviewIdentity identity, Smm1CoursePackage package)
    {
        var cache = _thumbnailDiskCache;
        _ = Task.Run(() =>
        {
            cache?.Store(identity.Target, package);
            return TnlThumbnail.Decode(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span, out _);
        }).ContinueWith(task =>
        {
            if (task.Status == TaskStatus.RanToCompletion && task.Result != null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_previewCoordinator == null)
                    {
                        task.Result.Dispose();
                        return;
                    }

                    SetRowThumbnail(identity, task.Result);
                });
            }
        }, TaskScheduler.Default);
    }

    private void RetireSearchThumbnails()
    {
        _previewIdentity = null;
        _previewImageGeneration++;
        _previewCoordinator?.Select(null);
        ClearPreviewImages();
        SearchThumbnailPanel.IsVisible = false;
    }

    private void ShowSearchThumbnails(LevelInfo level)
    {
        _previewImageGeneration++;
        ClearPreviewImages();
        SearchThumbnailPanel.IsVisible = true;
        SearchThumbnailImage.Source = level.CourseStartImage;

        var folder = ResolveDownloadedCourseFolder(level);
        if (folder != null)
        {
            // A local course wins; a failed local read never falls back to the archive.
            _previewIdentity = null;
            _previewCoordinator?.Select(null);
            SetPreviewStatus(TP("PreviewLoading"));
            _ = PresentAsync(_previewImageGeneration, () => DecodeLocal(folder));
            return;
        }

        var target = ArchiveTarget.TryCreate(level.LevelId, level.Url);
        if (target == null || _previewCoordinator == null)
        {
            _previewIdentity = null;
            _previewCoordinator?.Select(null);
            SetPreviewStatus(TP("PreviewArchiveUnavailable"));
            return;
        }

        var identity = new PreviewIdentity(_settings.ApiLink, level, _searchGeneration, target);
        var cache = _thumbnailDiskCache;
        if (cache != null && cache.Contains(target))
        {
            // Cached thumbnails need no archive request; a miss (damaged entry) falls back to a preview.
            _previewIdentity = null;
            _previewCoordinator.Select(null);
            _previewCoordinator.RemoveBackground(identity);
            SetPreviewStatus(TP("PreviewLoading"));
            var generation = _previewImageGeneration;
            _ = PresentAsync(generation, () => DecodeCached(cache, target), onMissing: () =>
            {
                if (generation == _previewImageGeneration && ReferenceEquals(SearchResultsListBox.SelectedItem, level))
                {
                    _previewIdentity = identity;
                    ApplyPreviewUpdate(_previewCoordinator?.Select(identity));
                }
            });
            return;
        }

        _previewIdentity = identity;
        ApplyPreviewUpdate(_previewCoordinator.Select(_previewIdentity));
    }

    private void OnPreviewUpdated(PreviewUpdate update)
    {
        if (update.Identity.Matches(_previewIdentity))
        {
            ApplyPreviewUpdate(update);
        }
    }

    private void ApplyPreviewUpdate(PreviewUpdate? update)
    {
        if (update == null)
        {
            return;
        }

        switch (update.State)
        {
            case PreviewState.Ready when update.Package != null:
                if (_previewThumbnailBitmap == null && _previewStripBitmap == null)
                {
                    var package = update.Package;
                    var generation = ++_previewImageGeneration;
                    SetPreviewStatus(TP("PreviewLoading"));
                    _ = PresentAsync(generation, () => DecodePackage(package));
                }

                break;
            case PreviewState.Disabled:
                // With the supplied course there already is a picture, just not the real thumbnail.
                SetPreviewStatus(TP(update.Identity.Owner is LevelInfo { SuppliedCourseAsh: not null }
                    ? "PreviewDisabledWithCourse"
                    : "PreviewDisabled"));
                break;
            case PreviewState.Waiting:
            case PreviewState.Loading:
                SetPreviewStatus(TP("PreviewLoading"));
                break;
            case PreviewState.RateLimited:
                SetPreviewStatus(TP("PreviewRateLimited"));
                break;
            case PreviewState.ArchiveUnavailable:
                SetPreviewStatus(TP("PreviewArchiveUnavailable"));
                break;
            case PreviewState.InvalidPackage:
                SetPreviewStatus(TP("PreviewInvalid"));
                break;
            default:
                SetPreviewStatus(TP("PreviewFailed"));
                break;
        }
    }

    /// <summary>Decoded images plus their TNL bytes, which the upscaler works from.</summary>
    private sealed record DecodedImages(Bitmap? Thumbnail, Bitmap? Strip, bool AnyInvalid,
        byte[]? ThumbnailTnl = null, byte[]? StripTnl = null);

    private static DecodedImages DecodePackage(Smm1CoursePackage package)
    {
        var thumbnail = TnlThumbnail.Decode(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span, out var thumbnailStatus);
        var strip = TnlThumbnail.Decode(CourseRole.Strip, package[CourseRole.Strip].Span, out var stripStatus);
        return new DecodedImages(thumbnail, strip, thumbnailStatus != TnlStatus.Valid || stripStatus != TnlStatus.Valid,
            thumbnail == null ? null : package[CourseRole.Thumbnail].CopyBytes(),
            strip == null ? null : package[CourseRole.Strip].CopyBytes());
    }

    private static DecodedImages DecodeCached(ThumbnailDiskCache cache, ArchiveTarget target)
    {
        var entry = cache.TryLoad(target);
        if (entry == null)
        {
            return new DecodedImages(null, null, false);
        }

        var thumbnail = entry.Thumbnail == null ? null : TnlThumbnail.Decode(CourseRole.Thumbnail, entry.Thumbnail, out _);
        var strip = entry.Strip == null ? null : TnlThumbnail.Decode(CourseRole.Strip, entry.Strip, out _);
        return new DecodedImages(thumbnail, strip, false,
            thumbnail == null ? null : entry.Thumbnail, strip == null ? null : entry.Strip);
    }

    private static DecodedImages DecodeLocal(string folder)
    {
        Bitmap? Read(CourseRole role, out bool invalid, out byte[]? bytes)
        {
            invalid = true;
            bytes = null;
            var path = Path.Combine(folder, CourseRoles.FileName(role));
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != CourseRoles.TnlSize)
                {
                    return null;
                }

                var data = File.ReadAllBytes(path);
                var bitmap = TnlThumbnail.Decode(role, data, out var status);
                invalid = status != TnlStatus.Valid;
                bytes = bitmap == null ? null : data;
                return bitmap;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        var thumbnail = Read(CourseRole.Thumbnail, out var thumbnailInvalid, out var thumbnailBytes);
        var strip = Read(CourseRole.Strip, out var stripInvalid, out var stripBytes);
        return new DecodedImages(thumbnail, strip, thumbnailInvalid || stripInvalid, thumbnailBytes, stripBytes);
    }

    /// <summary>Decodes off the UI thread; a stale result (newer selection) is disposed, never shown.</summary>
    private async Task PresentAsync(long generation, Func<DecodedImages> decode, Action? onMissing = null)
    {
        DecodedImages images;
        try
        {
            images = await Task.Run(decode);
        }
        catch
        {
            images = new DecodedImages(null, null, true);
        }

        if (generation != _previewImageGeneration || _previewCoordinator == null)
        {
            images.Thumbnail?.Dispose();
            images.Strip?.Dispose();
            return;
        }

        if (onMissing != null && images.Thumbnail == null && images.Strip == null)
        {
            onMissing();
            return;
        }

        ClearPreviewImages();
        _previewThumbnailBitmap = images.Thumbnail;
        _previewStripBitmap = images.Strip;
        ShowThumbnailUpscaled(SearchThumbnailImage, images.Thumbnail, images.ThumbnailTnl);
        ShowThumbnailUpscaled(SearchStripImage, images.Strip, images.StripTnl);
        SearchStripBorder.IsVisible = images.Strip != null;
        SetPreviewStatus(images.Thumbnail != null
            ? ""
            : TP(images.AnyInvalid && images.Strip == null ? "PreviewInvalid" : "PreviewUnavailable"));
        if (images.Thumbnail == null && SearchResultsListBox.SelectedItem is LevelInfo selected)
        {
            ShowCourseStartFallback(selected);
        }
    }

    private void ClearPreviewImages()
    {
        SearchThumbnailImage.Source = null;
        SearchStripImage.Source = null;
        SearchStripBorder.IsVisible = false;
        _previewThumbnailBitmap?.Dispose();
        _previewStripBitmap?.Dispose();
        _previewThumbnailBitmap = null;
        _previewStripBitmap = null;
    }

    private void SetPreviewStatus(string text)
    {
        SearchThumbnailStatusText.Text = text;
        SearchThumbnailStatusText.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>
    /// Explicit download: reuses the previewed package of this exact row when available (zero archive
    /// requests), otherwise runs the normal pipeline. A cache problem never blocks the download: it falls
    /// back to the normal archive download once.
    /// </summary>
    private async Task DownloadWithPreviewCacheAsync(LevelInfo level, string? packFolder, IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var coordinator = _previewCoordinator;
        var target = ArchiveTarget.TryCreate(level.LevelId, level.Url);
        // Claim (or adopt) synchronously before DownloadStarted cancels unrelated optional work.
        var claim = coordinator != null && target != null
            ? coordinator.ClaimForDownloadAsync(_settings.ApiLink, level, target)
            : Task.FromResult<Smm1CoursePackage?>(null);
        coordinator?.DownloadStarted();
        try
        {
            Smm1CoursePackage? cached;
            try
            {
                cached = await claim;
            }
            catch
            {
                cached = null;
            }

            if (cached != null)
            {
                try
                {
                    await _downloadService.DownloadAsync(level, packFolder, progress, cancellationToken, cached);
                    return;
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    progress.Report(TP("PreviewCacheFallback"));
                }
            }

            await _downloadService.DownloadAsync(level, packFolder, progress, cancellationToken);
        }
        finally
        {
            coordinator?.DownloadFinished();
        }
    }

    private void DownloadThumbnailsOnSearchCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        _settings.DownloadThumbnailsOnSearch = DownloadThumbnailsOnSearchCheckBox.IsChecked == true;
        _store.SaveSettings(_settings);
        _previewCoordinator?.EnabledChanged();
        if (_previewIdentity != null && SearchResultsListBox.SelectedItem is LevelInfo level)
        {
            ShowSearchThumbnails(level);
        }
    }

    private void ThumbnailCacheLimitUpDown_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        _settings.ThumbnailCacheLimitMb = ReadThumbnailCacheLimitFromUi();
        _store.SaveSettings(_settings);
        var cache = _thumbnailDiskCache;
        _ = Task.Run(() => cache?.EnforceLimit()).ContinueWith(_ => Dispatcher.UIThread.Post(UpdateThumbnailCacheSizeText));
    }

    private int ReadThumbnailCacheLimitFromUi() =>
        (int)Math.Clamp(ThumbnailCacheLimitUpDown.Value ?? DefaultThumbnailCacheLimitMb, 0, MaxThumbnailCacheLimitMb);

    private async void ClearThumbnailCacheButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var cache = _thumbnailDiskCache;
        if (cache == null)
        {
            return;
        }

        ClearThumbnailCacheButton.IsEnabled = false;
        try
        {
            await Task.Run(cache.Clear);
        }
        finally
        {
            ClearThumbnailCacheButton.IsEnabled = true;
        }

        UpdateThumbnailCacheSizeText();
        SetStatus(TP("ThumbnailCacheCleared"));
    }

    private async void UpdateThumbnailCacheSizeText()
    {
        var cache = _thumbnailDiskCache;
        if (cache == null)
        {
            return;
        }

        var bytes = await Task.Run(cache.SizeBytes);
        ThumbnailCacheSizeText.Text = string.Format(TP("ThumbnailCacheUsage"), bytes / (1024.0 * 1024.0));
    }

    private void ApplyThumbnailPreviewTexts()
    {
        DownloadThumbnailsOnSearchCheckBox.Content = TP("DownloadThumbnailsOnSearch");
        DownloadThumbnailsOnSearchHint.Text = TP("DownloadThumbnailsOnSearchHint");
        ThumbnailCacheLimitLabel.Text = TP("ThumbnailCacheLimit");
        ClearThumbnailCacheButton.Content = TP("ClearThumbnailCache");
        UpscaleThumbnailsCheckBox.Content = TP("UpscaleThumbnails");
        UpscaleThumbnailsHint.Text = TP("UpscaleThumbnailsHint");
        UpdateThumbnailCacheSizeText();
    }

    private string TP(string key)
    {
        var de = string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
        return de && PreviewGermanText.TryGetValue(key, out var text) ? text : PreviewEnglishText[key];
    }

    private static readonly Dictionary<string, string> PreviewEnglishText = new()
    {
        ["DownloadThumbnailsOnSearch"] = "Download Thumbnails on search",
        ["DownloadThumbnailsOnSearchHint"] = "Loads the course images of search results from the archive, the selected course first (at most 10 per minute, so a full page takes about two minutes the first time). Downloads always have priority and reuse the loaded course. Images already in the thumbnail cache show without loading.",
        ["ThumbnailCacheLimit"] = "Thumbnail cache size (MB)",
        ["ClearThumbnailCache"] = "Clear thumbnail cache",
        ["ThumbnailCacheUsage"] = "Thumbnail cache in use: {0:0.0} MB",
        ["ThumbnailCacheCleared"] = "Thumbnail cache cleared.",
        ["UpscaleThumbnails"] = "Upscale thumbnails (AI, runs locally)",
        ["UpscaleThumbnailsHint"] = "Sharpens large course images 4x with Real-ESRGAN on this PC. Each image is computed once (about a quarter second) and kept in the thumbnail cache.",
        ["PreviewLoading"] = "Loading thumbnail...",
        ["PreviewDisabled"] = "Enable \"Download Thumbnails on search\" in Settings to see a thumbnail.",
        ["PreviewDisabledWithCourse"] = "Enable \"Download Thumbnails on search\" in Settings to see the actual thumbnail.",
        ["ProfileCourseStart"] = "Download the level to see the actual thumbnail.",
        ["PreviewRateLimited"] = "Preview paused to protect downloads. Select the course again later.",
        ["PreviewArchiveUnavailable"] = "No archived course found for a preview.",
        ["PreviewInvalid"] = "Thumbnail is damaged.",
        ["PreviewUnavailable"] = "Thumbnail unavailable.",
        ["PreviewFailed"] = "Thumbnail could not be loaded.",
        ["PreviewCacheFallback"] = "Previewed course could not be reused, downloading from the archive...",
        ["PreviewCourseStart"] = "Course start (rendered, no thumbnail yet)."
    };

    private static readonly Dictionary<string, string> PreviewGermanText = new()
    {
        ["DownloadThumbnailsOnSearch"] = "Thumbnails bei der Suche laden",
        ["DownloadThumbnailsOnSearchHint"] = "Lädt die Levelbilder der Suchergebnisse aus dem Archiv, das ausgewählte Level zuerst (höchstens 10 pro Minute, eine volle Seite braucht beim ersten Mal also etwa zwei Minuten). Downloads haben immer Vorrang und verwenden das geladene Level weiter. Bilder aus dem Thumbnail-Cache erscheinen ohne Laden.",
        ["ThumbnailCacheLimit"] = "Größe des Thumbnail-Caches (MB)",
        ["ClearThumbnailCache"] = "Thumbnail-Cache leeren",
        ["ThumbnailCacheUsage"] = "Belegter Thumbnail-Cache: {0:0.0} MB",
        ["ThumbnailCacheCleared"] = "Thumbnail-Cache geleert.",
        ["UpscaleThumbnails"] = "Thumbnails hochskalieren (KI, läuft lokal)",
        ["UpscaleThumbnailsHint"] = "Schärft große Levelbilder mit Real-ESRGAN auf diesem PC auf das Vierfache. Jedes Bild wird einmal berechnet (etwa eine Viertelsekunde) und im Thumbnail-Cache gespeichert.",
        ["PreviewLoading"] = "Thumbnail wird geladen...",
        ["PreviewDisabled"] = "Aktiviere \"Thumbnails bei der Suche laden\" in den Einstellungen, um ein Thumbnail zu sehen.",
        ["PreviewDisabledWithCourse"] = "Aktiviere \"Thumbnails bei der Suche laden\" in den Einstellungen, um das echte Thumbnail zu sehen.",
        ["ProfileCourseStart"] = "Lade das Level herunter, um das echte Thumbnail zu sehen.",
        ["PreviewRateLimited"] = "Vorschau pausiert, damit Downloads nicht gebremst werden. Wähle das Level später erneut aus.",
        ["PreviewArchiveUnavailable"] = "Kein archiviertes Level für eine Vorschau gefunden.",
        ["PreviewInvalid"] = "Thumbnail ist beschädigt.",
        ["PreviewUnavailable"] = "Kein Thumbnail vorhanden.",
        ["PreviewFailed"] = "Thumbnail konnte nicht geladen werden.",
        ["PreviewCacheFallback"] = "Vorschau-Level nicht wiederverwendbar, lade aus dem Archiv...",
        ["PreviewCourseStart"] = "Levelanfang (gerendert, noch kein Thumbnail)."
    };
}
