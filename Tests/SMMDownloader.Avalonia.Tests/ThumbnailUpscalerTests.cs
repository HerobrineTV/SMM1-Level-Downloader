using SkiaSharp;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Tests;

public sealed class ThumbnailUpscalerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "smm-upscale-" + Guid.NewGuid().ToString("N"));
    private static readonly string Model = Path.Combine(AppContext.BaseDirectory, "Assets", "Upscale", "realesr-general-x4v3.onnx");

    public ThumbnailUpscalerTests() => SyntheticCourse.EnsureAvalonia();

    [Fact]
    public async Task UpscalesFourTimesAndReusesTheCachedResult()
    {
        Assert.True(File.Exists(Model), "the model must be copied next to the app");
        var cache = new ThumbnailDiskCache(_directory, () => 100L * 1024 * 1024);
        using var upscaler = new ThumbnailUpscaler(Model, cache);
        var tnl = SyntheticCourse.Tnl(SyntheticCourse.Jpeg(120, 81, SKColors.CornflowerBlue));

        using var first = await upscaler.UpscaleAsync(tnl, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal(480, first!.PixelSize.Width);
        Assert.Equal(324, first.PixelSize.Height);
        Assert.Single(Directory.GetDirectories(_directory, "hd-*"));

        // Second call is served from the cache: with the model gone it still works.
        using var fromCache = await new ThumbnailUpscaler(Path.Combine(_directory, "missing.onnx"), cache)
            .UpscaleAsync(tnl, CancellationToken.None);
        Assert.NotNull(fromCache);
        Assert.Equal(480, fromCache!.PixelSize.Width);
    }

    [Fact]
    public async Task RejectsNonJpegInputAndMissingModel()
    {
        var cache = new ThumbnailDiskCache(_directory, () => 100L * 1024 * 1024);
        using var missing = new ThumbnailUpscaler(Path.Combine(_directory, "missing.onnx"), cache);

        Assert.Null(await missing.UpscaleAsync(new byte[51200], CancellationToken.None));
        Assert.Null(await missing.UpscaleAsync(SyntheticCourse.Tnl(SyntheticCourse.Jpeg(32, 32, SKColors.Red)), CancellationToken.None));
        Assert.False(ThumbnailUpscaler.TryGetJpeg([1, 2, 3], out _));
    }

    [Fact]
    public void UpscaledEntriesShareTheLimitAndAreCleared()
    {
        var cache = new ThumbnailDiskCache(_directory, () => 1000);
        cache.StoreUpscaled(new string('a', 32), new byte[600]);
        cache.StoreUpscaled(new string('b', 32), new byte[600]);

        Assert.Null(cache.TryLoadUpscaled(new string('a', 32))); // evicted, over the limit
        Assert.NotNull(cache.TryLoadUpscaled(new string('b', 32)));
        cache.Clear();
        Assert.Equal(0, cache.SizeBytes());
        Assert.Throws<ArgumentException>(() => cache.StoreUpscaled("../x", new byte[1]));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
