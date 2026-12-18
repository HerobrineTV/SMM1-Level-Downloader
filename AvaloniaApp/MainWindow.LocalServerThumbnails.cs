using Avalonia.Threading;
using SkiaSharp;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Services;
using SMMDownloader.Avalonia.Services.Thumbnails;
using SMMDownloader.LocalServer.Courses;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Thumbnails for courses the local server builds from database data: the original pictures when the
/// thumbnail cache has them, otherwise pictures rendered from the course like the course viewer shows it.
/// </summary>
public partial class MainWindow
{
    private const int StripBlockPixels = 3; // the game's strip: 3 px per block, 27 blocks high (81 px)

    private async Task<CourseThumbnails?> LocalServerThumbnailsAsync(ApiLevel level, byte[] main, CancellationToken token)
    {
        byte[]? strip = null, thumbnail = null;
        if (_thumbnailDiskCache != null && ArchiveTarget.TryCreate(level.Id, level.Url) is { } target
            && _thumbnailDiskCache.TryLoad(target) is { } cached)
        {
            strip = cached.Strip;
            thumbnail = cached.Thumbnail;
        }
        if (strip != null && thumbnail != null) return new CourseThumbnails(strip, thumbnail);

        var course = _courseParser.Parse(main);
        var widthBlocks = Math.Clamp(course.WidthBlocks, 24, 720 / StripBlockPixels);
        var (stripPng, thumbnailPng) = await Dispatcher.UIThread.InvokeAsync(() => (
            strip == null ? ToPng(CoursePreviewControl.RenderStartSection(course, widthBlocks, 27)) : null,
            thumbnail == null ? ToPng(CoursePreviewControl.RenderStartSection(course, 24, 18)) : null));

        return await Task.Run(() =>
        {
            strip ??= TnlFromPng(stripPng!, widthBlocks * StripBlockPixels, 27 * StripBlockPixels, CourseRole.Strip);
            thumbnail ??= TnlFromPng(thumbnailPng!, 320, 240, CourseRole.Thumbnail);
            return strip != null && thumbnail != null ? new CourseThumbnails(strip, thumbnail) : null;
        }, token);
    }

    private static byte[] ToPng(global::Avalonia.Media.Imaging.RenderTargetBitmap bitmap)
    {
        using (bitmap)
        using (var stream = new MemoryStream())
        {
            bitmap.Save(stream);
            return stream.ToArray();
        }
    }

    /// <summary>Scales the picture and stores it as a baseline JPEG in a TNL file that fits the game's 51200 bytes.</summary>
    private static byte[]? TnlFromPng(byte[] png, int width, int height, CourseRole role)
    {
        using var source = SKBitmap.Decode(png);
        if (source == null) return null;
        using var scaled = source.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque), SKFilterQuality.High);
        if (scaled == null) return null;
        using var image = SKImage.FromBitmap(scaled);
        for (var quality = 90; quality >= 40; quality -= 10)
        {
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            if (data == null) return null;
            var tnl = CourseBuilder.WrapTnl(data.ToArray());
            if (tnl == null) continue;
            if (TnlThumbnail.Check(role, tnl).IsValid) return tnl;
            AppLog.Info($"Local server: rendered {role} thumbnail was rejected ({TnlThumbnail.Check(role, tnl).Status})");
            return null;
        }
        return null;
    }
}
