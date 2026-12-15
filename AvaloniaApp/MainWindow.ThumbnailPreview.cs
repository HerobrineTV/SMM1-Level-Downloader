using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Thumbnails of the selected search result. Source priority: verified local course files, the
/// settled in-memory preview package, a matching running acquisition, a new (opt-in, rate-limited)
/// acquisition, then a placeholder. Previews never create course files or touch download history.
/// </summary>
public partial class MainWindow
{
    private CoursePreviewCoordinator? _previewCoordinator;
    private PreviewIdentity? _previewIdentity;
    private long _searchGeneration;
    private long _previewImageGeneration;
    private Bitmap? _previewThumbnailBitmap;
    private Bitmap? _previewStripBitmap;

    private void InitializeThumbnailPreview()
    {
        var fetcher = WaybackPreviewFetcher.CreateDefault();
        _previewCoordinator = new CoursePreviewCoordinator(
            new PreviewPolicy(),
            fetcher.FetchAsync,
            () => _settings.DownloadThumbnailsOnSearch,
            action => Dispatcher.UIThread.Post(action));
        _previewCoordinator.Updated += OnPreviewUpdated;
        MainTabs.PropertyChanged += (_, e) =>
        {
            if (e.Property == SelectingItemsControl.SelectedItemProperty)
            {
                // Another tab is a compact presentation: running optional work stops, a settled package stays.
                _previewCoordinator?.SetVisible(ReferenceEquals(MainTabs.SelectedItem, DownloadTab));
            }
        };
    }

    private void DisposeThumbnailPreview()
    {
        _previewCoordinator?.Dispose();
        _previewCoordinator = null;
        _previewIdentity = null;
        _previewImageGeneration++;
        ClearPreviewImages();
    }

    /// <summary>A new result set replaces every row, so earlier preview proof no longer applies.</summary>
    private void BeginNewSearchGeneration()
    {
        _searchGeneration++;
        RetireSearchThumbnails();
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

        _previewIdentity = new PreviewIdentity(_settings.ApiLink, level, _searchGeneration, target);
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
                SetPreviewStatus(TP("PreviewDisabled"));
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

    private sealed record DecodedImages(Bitmap? Thumbnail, Bitmap? Strip, bool AnyInvalid);

    private static DecodedImages DecodePackage(Smm1CoursePackage package)
    {
        var thumbnail = TnlThumbnail.Decode(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span, out var thumbnailStatus);
        var strip = TnlThumbnail.Decode(CourseRole.Strip, package[CourseRole.Strip].Span, out var stripStatus);
        return new DecodedImages(thumbnail, strip, thumbnailStatus != TnlStatus.Valid || stripStatus != TnlStatus.Valid);
    }

    private static DecodedImages DecodeLocal(string folder)
    {
        Bitmap? Read(CourseRole role, out bool invalid)
        {
            invalid = true;
            var path = Path.Combine(folder, CourseRoles.FileName(role));
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != CourseRoles.TnlSize)
                {
                    return null;
                }

                var bitmap = TnlThumbnail.Decode(role, File.ReadAllBytes(path), out var status);
                invalid = status != TnlStatus.Valid;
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

        var thumbnail = Read(CourseRole.Thumbnail, out var thumbnailInvalid);
        var strip = Read(CourseRole.Strip, out var stripInvalid);
        return new DecodedImages(thumbnail, strip, thumbnailInvalid || stripInvalid);
    }

    /// <summary>Decodes off the UI thread; a stale result (newer selection) is disposed, never shown.</summary>
    private async Task PresentAsync(long generation, Func<DecodedImages> decode)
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

        ClearPreviewImages();
        _previewThumbnailBitmap = images.Thumbnail;
        _previewStripBitmap = images.Strip;
        SearchThumbnailImage.Source = images.Thumbnail;
        SearchStripImage.Source = images.Strip;
        SearchStripBorder.IsVisible = images.Strip != null;
        SetPreviewStatus(images.Thumbnail != null
            ? ""
            : TP(images.AnyInvalid && images.Strip == null ? "PreviewInvalid" : "PreviewUnavailable"));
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

    private void ApplyThumbnailPreviewTexts()
    {
        DownloadThumbnailsOnSearchCheckBox.Content = TP("DownloadThumbnailsOnSearch");
        DownloadThumbnailsOnSearchHint.Text = TP("DownloadThumbnailsOnSearchHint");
    }

    private string TP(string key)
    {
        var de = string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
        return de && PreviewGermanText.TryGetValue(key, out var text) ? text : PreviewEnglishText[key];
    }

    private static readonly Dictionary<string, string> PreviewEnglishText = new()
    {
        ["DownloadThumbnailsOnSearch"] = "Download Thumbnails on search",
        ["DownloadThumbnailsOnSearchHint"] = "Loads the course images of the selected search result from the archive (at most 10 per minute). Downloads always have priority and reuse the loaded course.",
        ["PreviewLoading"] = "Loading thumbnail...",
        ["PreviewDisabled"] = "Enable \"Download Thumbnails on search\" in Settings to see a thumbnail.",
        ["PreviewRateLimited"] = "Preview paused to protect downloads. Select the course again later.",
        ["PreviewArchiveUnavailable"] = "No archived course found for a preview.",
        ["PreviewInvalid"] = "Thumbnail is damaged.",
        ["PreviewUnavailable"] = "Thumbnail unavailable.",
        ["PreviewFailed"] = "Thumbnail could not be loaded.",
        ["PreviewCacheFallback"] = "Previewed course could not be reused, downloading from the archive..."
    };

    private static readonly Dictionary<string, string> PreviewGermanText = new()
    {
        ["DownloadThumbnailsOnSearch"] = "Thumbnails bei der Suche laden",
        ["DownloadThumbnailsOnSearchHint"] = "Lädt die Levelbilder des ausgewählten Suchergebnisses aus dem Archiv (höchstens 10 pro Minute). Downloads haben immer Vorrang und verwenden das geladene Level weiter.",
        ["PreviewLoading"] = "Thumbnail wird geladen...",
        ["PreviewDisabled"] = "Aktiviere \"Thumbnails bei der Suche laden\" in den Einstellungen, um ein Thumbnail zu sehen.",
        ["PreviewRateLimited"] = "Vorschau pausiert, damit Downloads nicht gebremst werden. Wähle das Level später erneut aus.",
        ["PreviewArchiveUnavailable"] = "Kein archiviertes Level für eine Vorschau gefunden.",
        ["PreviewInvalid"] = "Thumbnail ist beschädigt.",
        ["PreviewUnavailable"] = "Kein Thumbnail vorhanden.",
        ["PreviewFailed"] = "Thumbnail konnte nicht geladen werden.",
        ["PreviewCacheFallback"] = "Vorschau-Level nicht wiederverwendbar, lade aus dem Archiv..."
    };
}
