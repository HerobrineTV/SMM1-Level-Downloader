using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Tests;

public sealed class ThumbnailDiskCacheTests : IDisposable
{
    private const long EntryBytes = 2L * CourseRoles.TnlSize;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "smm-thumb-cache-" + Guid.NewGuid().ToString("N"));
    private long _limit = 100L * 1024 * 1024;

    public ThumbnailDiskCacheTests() => SyntheticCourse.EnsureAvalonia();

    private ThumbnailDiskCache Cache() => new(_directory, () => _limit);

    private static ArchiveTarget Target(long id) =>
        ArchiveTarget.TryCreate(id, $"https://d2sno3mhmk1ekx.cloudfront.net/10.WUP_AMAJ_datastore/ds/1/data/{id:D11}-00001")!;

    private static Smm1CoursePackage Package(int seed = 1) => Smm1CoursePackage.Validate(SyntheticCourse.Package(seed), CancellationToken.None);

    [Fact]
    public void StoredThumbnailsLoadBackByteForByte()
    {
        var cache = Cache();
        var package = Package();

        cache.Store(Target(1), package);
        var entry = cache.TryLoad(Target(1));

        Assert.True(cache.Contains(Target(1)));
        Assert.Equal(package[CourseRole.Thumbnail].CopyBytes(), entry!.Thumbnail);
        Assert.Equal(package[CourseRole.Strip].CopyBytes(), entry.Strip);
        Assert.Equal(EntryBytes, cache.SizeBytes());
        Assert.Null(cache.TryLoad(Target(2)));
    }

    [Fact]
    public void SignedQueryDoesNotSplitTheCache()
    {
        var cache = Cache();
        cache.Store(Target(7), Package());
        var signed = ArchiveTarget.TryCreate(7, Target(7).Url + "?Expires=1&Signature=abc&Key-Pair-Id=K")!;

        Assert.NotNull(cache.TryLoad(signed));
    }

    [Fact]
    public void LeastRecentlyUsedEntryIsEvictedFirst()
    {
        _limit = EntryBytes * 2;
        var cache = Cache();
        cache.Store(Target(1), Package());
        cache.Store(Target(2), Package());
        Directory.SetLastWriteTimeUtc(Path.Combine(_directory, "00000000001"), DateTime.UtcNow.AddHours(-2));
        Directory.SetLastWriteTimeUtc(Path.Combine(_directory, "00000000002"), DateTime.UtcNow.AddHours(-3));
        Assert.NotNull(cache.TryLoad(Target(2))); // touching makes 2 the most recent

        cache.Store(Target(3), Package());

        Assert.False(cache.Contains(Target(1)));
        Assert.True(cache.Contains(Target(2)));
        Assert.True(cache.Contains(Target(3)));
        Assert.True(cache.SizeBytes() <= _limit);
    }

    [Fact]
    public void LoweringTheLimitAndClearingFreeSpace()
    {
        var cache = Cache();
        for (var id = 1; id <= 4; id++)
        {
            cache.Store(Target(id), Package());
        }

        _limit = EntryBytes;
        cache.EnforceLimit();
        Assert.Equal(EntryBytes, cache.SizeBytes());

        cache.Clear();
        Assert.Equal(0, cache.SizeBytes());

        _limit = 0;
        cache.Store(Target(9), Package());
        Assert.False(cache.Contains(Target(9)));
    }

    [Fact]
    public void DamagedEntryIsDiscardedNotShown()
    {
        var cache = Cache();
        cache.Store(Target(5), Package());
        var file = Path.Combine(_directory, "00000000005", "thumbnail1.tnl");
        var bytes = File.ReadAllBytes(file);
        bytes[100] ^= 0xFF;
        File.WriteAllBytes(file, bytes);

        var entry = cache.TryLoad(Target(5));

        Assert.Null(entry!.Thumbnail); // CRC mismatch: never decoded
        Assert.NotNull(entry.Strip);

        File.WriteAllBytes(Path.Combine(_directory, "00000000005", "thumbnail0.tnl"), new byte[10]);
        Assert.Null(cache.TryLoad(Target(5)));
        Assert.False(cache.Contains(Target(5)));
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
