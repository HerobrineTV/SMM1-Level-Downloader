using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace SMMDownloader.Avalonia.Services;

/// <summary>What one backup contains, written into the ZIP as backup-info.json.</summary>
public sealed record BackupManifest(string App, string Version, DateTime CreatedUtc, int FileCount, long Bytes, bool IncludesCemuSave);

/// <summary>Result of a finished backup.</summary>
public sealed record BackupResult(string ZipPath, int FileCount, long Bytes, IReadOnlyList<string> Skipped);

/// <summary>
/// Backs up the downloaded courses and the app's data files (course packs, saved/backed-up courses, settings,
/// lists) into one ZIP per run, optionally with the SMM1 save of Cemu. Caches that the app can rebuild
/// (thumbnails, update downloads, Wii U mirror, logs) are left out. Old ZIPs beyond the kept count are deleted.
/// </summary>
public sealed class BackupService(string dataDirectory)
{
    public const string FilePrefix = "SMM1-Backup_";
    private const string TimestampFormat = "yyyy-MM-dd_HH-mm-ss";

    // Rebuildable or machine-specific: not worth the space in every backup.
    private static readonly string[] ExcludedDataFolders = ["ThumbnailCache", "UpdateCache", "logs", "WiiUFtp"];

    // The Google sign-in must never end up in a ZIP, and the archive limits only count for now.
    private static readonly string[] ExcludedDataFiles = [GoogleSignInStore.FileName, "wayback-limits.json"];

    public static string DefaultBackupFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SMM1 Level Downloader Backups");

    /// <summary>Creates the ZIP in <paramref name="targetFolder"/>. The file only appears there once it is complete.</summary>
    public async Task<BackupResult> CreateBackupAsync(
        string targetFolder,
        string? cemuUserRoot,
        string version,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetFolder);
        var stamp = DateTime.Now.ToString(TimestampFormat, CultureInfo.InvariantCulture);
        var finalPath = Path.Combine(targetFolder, $"{FilePrefix}{stamp}.zip");
        var tempPath = finalPath + ".partial";

        var entries = CollectFiles(cemuUserRoot, Path.GetFullPath(targetFolder)).ToList();
        var skipped = new List<string>();
        long bytes = 0;
        var count = 0;
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (source, entryName) = entries[i];
                    if (i % 25 == 0)
                    {
                        progress?.Report($"{i + 1}/{entries.Count}");
                    }

                    try
                    {
                        // ReadWrite share: the app (or Cemu) may have a file open; a copy of what is there is fine.
                        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                        entry.LastWriteTime = File.GetLastWriteTime(source);
                        await using var output = entry.Open();
                        await input.CopyToAsync(output, ct);
                        bytes += input.Length;
                        count++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skipped.Add($"{entryName}: {ex.Message}");
                    }
                }

                var manifest = new BackupManifest("SMM1 Level Downloader", version, DateTime.UtcNow, count, bytes, cemuUserRoot != null);
                var info = zip.CreateEntry("backup-info.json");
                await using (var infoStream = info.Open())
                {
                    await JsonSerializer.SerializeAsync(infoStream, manifest, new JsonSerializerOptions { WriteIndented = true }, ct);
                }
            }

            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        return new BackupResult(finalPath, count, bytes, skipped);
    }

    /// <summary>Deletes the oldest backups so that at most <paramref name="keep"/> remain. Returns how many were deleted.</summary>
    public static int PruneOldBackups(string folder, int keep)
    {
        if (keep < 1 || !Directory.Exists(folder))
        {
            return 0;
        }

        var old = ListBackups(folder).Skip(keep).ToList();
        foreach (var file in old)
        {
            TryDelete(file.FullName);
        }

        return old.Count;
    }

    /// <summary>The backups in a folder, newest first (by the time stamp in the name).</summary>
    public static IReadOnlyList<FileInfo> ListBackups(string folder) =>
        !Directory.Exists(folder)
            ? []
            : new DirectoryInfo(folder)
                .GetFiles($"{FilePrefix}*.zip")
                .Where(file => TryParseStamp(file.Name) != null)
                .OrderByDescending(file => TryParseStamp(file.Name))
                .ToList();

    public static DateTime? TryParseStamp(string fileName)
    {
        if (!fileName.StartsWith(FilePrefix, StringComparison.Ordinal) || !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var stamp = fileName[FilePrefix.Length..^4];
        return DateTime.TryParseExact(stamp, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value
            : null;
    }

    /// <summary>True when an auto backup is due: never made, or the last one is at least <paramref name="interval"/> old.</summary>
    public static bool IsDue(DateTime? lastBackupUtc, TimeSpan interval, DateTime nowUtc) =>
        lastBackupUtc == null || nowUtc - lastBackupUtc.Value >= interval;

    /// <summary>False for files of the data folder that neither belong into a backup nor may come back from one.</summary>
    public static bool IsBackedUp(string relativePath)
    {
        var parts = relativePath.Split('/', '\\');
        return !(parts.Length == 1 ? ExcludedDataFiles : ExcludedDataFolders).Contains(parts[0], StringComparer.OrdinalIgnoreCase);
    }

    private IEnumerable<(string Source, string EntryName)> CollectFiles(string? cemuUserRoot, string targetFolder)
    {
        var dataRoot = dataDirectory;
        var target = targetFolder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Directory.Exists(dataRoot))
        {
            foreach (var file in Directory.EnumerateFiles(dataRoot, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFullPath(file).StartsWith(target, StringComparison.OrdinalIgnoreCase))
                {
                    continue; // the backup folder itself was put inside the data folder
                }

                var relative = Path.GetRelativePath(dataRoot, file);
                if (!IsBackedUp(relative))
                {
                    continue;
                }

                yield return (file, "Data/" + relative.Replace('\\', '/'));
            }
        }

        if (!string.IsNullOrWhiteSpace(cemuUserRoot) && Directory.Exists(cemuUserRoot))
        {
            foreach (var file in Directory.EnumerateFiles(cemuUserRoot, "*", SearchOption.AllDirectories))
            {
                yield return (file, "CemuSave/" + Path.GetRelativePath(cemuUserRoot, file).Replace('\\', '/'));
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
