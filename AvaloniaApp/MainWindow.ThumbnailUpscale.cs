using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Large course thumbnails: the original image shows at once, then a locally upscaled (Real-ESRGAN x4)
/// version replaces it when ready. Upscaled images are cached on disk, so each one is computed once.
/// </summary>
public partial class MainWindow
{
    private const string UpscaleModelFile = "realesr-general-x4v3.onnx";
    private ThumbnailUpscaler? _thumbnailUpscaler;
    private readonly Dictionary<Image, UpscaleSlot> _upscaleSlots = new();

    private sealed class UpscaleSlot
    {
        public int Version;
        public BitmapInterpolationMode DefaultMode;
        public Bitmap? Upscaled;
        public CancellationTokenSource? Cancel;
    }

    private void InitializeThumbnailUpscale()
    {
        if (_thumbnailDiskCache == null)
        {
            return;
        }

        var model = Path.Combine(AppContext.BaseDirectory, "Assets", "Upscale", UpscaleModelFile);
        _thumbnailUpscaler = new ThumbnailUpscaler(model, _thumbnailDiskCache);
    }

    private void DisposeThumbnailUpscale()
    {
        foreach (var slot in _upscaleSlots.Values)
        {
            slot.Cancel?.Cancel();
        }

        _thumbnailUpscaler?.Dispose();
        _thumbnailUpscaler = null;
    }

    /// <summary>
    /// Shows <paramref name="original"/> in <paramref name="target"/> and, when upscaling is on, swaps in the
    /// upscaled image built from <paramref name="source"/> (a TNL file or JPEG) once it is ready.
    /// </summary>
    private void ShowThumbnailUpscaled(Image target, IImage? original, byte[]? source)
    {
        if (!_upscaleSlots.TryGetValue(target, out var slot))
        {
            slot = new UpscaleSlot { DefaultMode = RenderOptions.GetBitmapInterpolationMode(target) };
            _upscaleSlots[target] = slot;
        }

        var version = ++slot.Version;
        slot.Cancel?.Cancel();
        slot.Cancel = null;
        RenderOptions.SetBitmapInterpolationMode(target, slot.DefaultMode);
        target.Source = original;
        var previous = slot.Upscaled;
        slot.Upscaled = null;
        previous?.Dispose();

        var upscaler = _thumbnailUpscaler;
        if (original == null || source == null || upscaler == null || !_settings.UpscaleThumbnails)
        {
            return;
        }

        var cancel = new CancellationTokenSource();
        slot.Cancel = cancel;
        _ = SwapInUpscaledAsync(target, slot, version, original, source, upscaler, cancel.Token);
    }

    private async Task SwapInUpscaledAsync(Image target, UpscaleSlot slot, int version, IImage original, byte[] source,
        ThumbnailUpscaler upscaler, CancellationToken cancellationToken)
    {
        Bitmap? upscaled;
        try
        {
            upscaled = await upscaler.UpscaleAsync(source, cancellationToken);
        }
        catch
        {
            return;
        }

        if (upscaled == null)
        {
            return;
        }

        // Only replace the image this call put there; a newer selection or a cleared panel wins.
        if (version != slot.Version || !ReferenceEquals(target.Source, original) || !_settings.UpscaleThumbnails)
        {
            upscaled.Dispose();
            return;
        }

        slot.Upscaled = upscaled;
        RenderOptions.SetBitmapInterpolationMode(target, BitmapInterpolationMode.HighQuality);
        target.Source = upscaled;
    }

    private static byte[]? ReadThumbnailFile(string? folder, string fileName)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        try
        {
            var path = Path.Combine(folder, fileName);
            var info = new FileInfo(path);
            return info.Exists && info.Length <= 4 * 1024 * 1024 ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void UpscaleThumbnailsCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        _settings.UpscaleThumbnails = UpscaleThumbnailsCheckBox.IsChecked == true;
        _store.SaveSettings(_settings);
    }
}
