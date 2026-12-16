using System.Globalization;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>
/// Size-limited disk cache of the two original TNL thumbnails per course, keyed by retrieval ID. Only TNL members that passed validation are stored, and every read is validated
/// again. Upscaled copies (hd-*) live alongside and share the limit. Least recently used entries are evicted
/// first. Course data is never stored here.
/// </summary>
public sealed class ThumbnailDiskCache
{
    private const string ThumbnailFile = "thumbnail1.tnl";
    private const string StripFile = "thumbnail0.tnl";
    private const string UpscaledFile = "x4.webp";
    private readonly object _gate = new();
    private readonly Func<long> _limitBytes;

    public ThumbnailDiskCache(string directory, Func<long> limitBytes)
    {
        Directory = directory;
        _limitBytes = limitBytes;
    }

    public string Directory { get; }

    public sealed record Entry(byte[]? Thumbnail, byte[]? Strip);

    /// <summary>Cheap existence check without the lock, safe for the UI thread; TryLoad still validates.</summary>
    public bool Contains(ArchiveTarget target) => System.IO.Directory.Exists(EntryPath(target));

    /// <summary>Returns the validated thumbnails of a cached course, or null when nothing usable is cached.</summary>
    public Entry? TryLoad(ArchiveTarget target)
    {
        lock (_gate)
        {
            var path = EntryPath(target);
            if (!System.IO.Directory.Exists(path))
            {
                return null;
            }

            var thumbnail = ReadValid(Path.Combine(path, ThumbnailFile), CourseRole.Thumbnail);
            var strip = ReadValid(Path.Combine(path, StripFile), CourseRole.Strip);
            if (thumbnail == null && strip == null)
            {
                TryDelete(path); // damaged or tampered entry
                return null;
            }

            try
            {
                System.IO.Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (IOException)
            {
            }

            return new Entry(thumbnail, strip);
        }
    }

    /// <summary>Stores the valid thumbnail members of a validated package, then enforces the size limit.</summary>
    public void Store(ArchiveTarget target, Smm1CoursePackage package)
    {
        var thumbnail = package[CourseRole.Thumbnail];
        var strip = package[CourseRole.Strip];
        var thumbnailValid = TnlThumbnail.Check(CourseRole.Thumbnail, thumbnail.Span).IsValid;
        var stripValid = TnlThumbnail.Check(CourseRole.Strip, strip.Span).IsValid;
        if (!thumbnailValid && !stripValid || _limitBytes() <= 0)
        {
            return;
        }

        lock (_gate)
        {
            var path = EntryPath(target);
            var staging = path + ".tmp";
            try
            {
                TryDelete(staging);
                System.IO.Directory.CreateDirectory(staging);
                if (thumbnailValid)
                {
                    File.WriteAllBytes(Path.Combine(staging, ThumbnailFile), thumbnail.CopyBytes());
                }

                if (stripValid)
                {
                    File.WriteAllBytes(Path.Combine(staging, StripFile), strip.CopyBytes());
                }

                TryDelete(path);
                System.IO.Directory.Move(staging, path);
                System.IO.Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(staging);
                return;
            }

            EnforceLimitLocked();
        }
    }

    /// <summary>A previously upscaled image (see <see cref="ThumbnailUpscaler"/>), or null.</summary>
    public byte[]? TryLoadUpscaled(string key)
    {
        lock (_gate)
        {
            var path = UpscaledPath(key);
            var file = Path.Combine(path, UpscaledFile);
            try
            {
                if (!File.Exists(file))
                {
                    return null;
                }

                var bytes = File.ReadAllBytes(file);
                System.IO.Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                return bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>Upscaled images share the size limit and the least-recently-used order with the thumbnails.</summary>
    public void StoreUpscaled(string key, byte[] encoded)
    {
        if (_limitBytes() <= 0)
        {
            return;
        }

        lock (_gate)
        {
            var path = UpscaledPath(key);
            try
            {
                System.IO.Directory.CreateDirectory(path);
                var file = Path.Combine(path, UpscaledFile);
                File.WriteAllBytes(file + ".tmp", encoded);
                File.Move(file + ".tmp", file, overwrite: true);
                System.IO.Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(path);
                return;
            }

            EnforceLimitLocked();
        }
    }

    public long SizeBytes()
    {
        lock (_gate)
        {
            return Entries().Sum(entry => entry.Size);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (System.IO.Directory.Exists(Directory))
            {
                foreach (var entry in System.IO.Directory.EnumerateDirectories(Directory))
                {
                    TryDelete(entry);
                }
            }
        }
    }

    /// <summary>Evicts least recently used entries until the cache fits the configured limit.</summary>
    public void EnforceLimit()
    {
        lock (_gate)
        {
            EnforceLimitLocked();
        }
    }

    private void EnforceLimitLocked()
    {
        var limit = Math.Max(0, _limitBytes());
        var entries = Entries().OrderBy(entry => entry.LastUsed).ToList();
        var total = entries.Sum(entry => entry.Size);
        foreach (var entry in entries)
        {
            if (total <= limit)
            {
                break;
            }

            TryDelete(entry.Path);
            total -= entry.Size;
        }
    }

    private IEnumerable<(string Path, long Size, DateTime LastUsed)> Entries()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            yield break;
        }

        foreach (var path in System.IO.Directory.EnumerateDirectories(Directory))
        {
            long size;
            DateTime lastUsed;
            try
            {
                size = new DirectoryInfo(path).EnumerateFiles().Sum(file => file.Length);
                lastUsed = System.IO.Directory.GetLastWriteTimeUtc(path);
            }
            catch (IOException)
            {
                continue;
            }

            yield return (path, size, lastUsed);
        }
    }

    // The datastore object behind a retrieval ID never changes; signed query strings may differ between
    // results, so the entry is keyed by the retrieval ID alone.
    private string EntryPath(ArchiveTarget target) =>
        Path.Combine(Directory, target.LevelId.ToString("D11", CultureInfo.InvariantCulture));

    private string UpscaledPath(string key)
    {
        if (key.Length != 32 || !key.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Upscale keys are 32 hex digits.", nameof(key));
        }

        return Path.Combine(Directory, "hd-" + key);
    }

    private static byte[]? ReadValid(string path, CourseRole role)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != CourseRoles.TnlSize)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(path);
            return TnlThumbnail.Check(role, bytes).IsValid ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (System.IO.Directory.Exists(path))
            {
                System.IO.Directory.Delete(path, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
