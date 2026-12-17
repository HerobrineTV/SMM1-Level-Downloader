using System.IO.Compression;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

public sealed class BackupServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smm-backup-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Write(string relative, string text = "x")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task BacksUpCoursesAndDataButNotCaches()
    {
        Write("Data/data.json", "{}");
        Write("Data/downloaded.json", "{\"a\":1}");
        Write("Data/DownloadCache/ABCD/course_data.cdt");
        Write("Data/LevelPacks/Pack/course000/course_data.cdt");
        Write("Data/ThumbnailCache/t.png");
        Write("Data/UpdateCache/u.zip");
        Write("Data/logs/log.txt");
        Write("Data/WiiUFtp/1018dc00/80000001/save.dat");
        Write("Data/MyBackups/old.zip"); // backup folder inside the data folder must not back up itself
        Write("Cemu/user/80000001/save.dat");
        Write("Cemu/user/80000001/course000/course_data.cdt");

        var service = new BackupService(Path.Combine(_root, "Data"));
        var target = Path.Combine(_root, "Data", "MyBackups");
        var result = await service.CreateBackupAsync(target, Path.Combine(_root, "Cemu", "user"), "TEST", null, CancellationToken.None);

        using var zip = ZipFile.OpenRead(result.ZipPath);
        var names = zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            [
                "CemuSave/80000001/course000/course_data.cdt",
                "CemuSave/80000001/save.dat",
                "Data/DownloadCache/ABCD/course_data.cdt",
                "Data/LevelPacks/Pack/course000/course_data.cdt",
                "Data/data.json",
                "Data/downloaded.json",
                "backup-info.json"
            ],
            names);
        Assert.Equal(6, result.FileCount);
        Assert.False(File.Exists(result.ZipPath + ".partial"));
        Assert.NotNull(BackupService.TryParseStamp(Path.GetFileName(result.ZipPath)));
    }

    [Fact]
    public void PruneKeepsTheNewest()
    {
        var folder = Path.Combine(_root, "b");
        foreach (var stamp in new[] { "2026-12-01_10-00-00", "2026-12-03_10-00-00", "2026-12-02_10-00-00" })
        {
            Write($"b/{BackupService.FilePrefix}{stamp}.zip");
        }

        Write("b/unrelated.zip");

        Assert.Equal(1, BackupService.PruneOldBackups(folder, keep: 2));
        Assert.Equal(
            [$"{BackupService.FilePrefix}2026-12-03_10-00-00.zip", $"{BackupService.FilePrefix}2026-12-02_10-00-00.zip"],
            BackupService.ListBackups(folder).Select(file => file.Name));
        Assert.True(File.Exists(Path.Combine(folder, "unrelated.zip")));
    }

    [Fact]
    public void DueWhenNeverOrIntervalPassed()
    {
        var now = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(BackupService.IsDue(null, TimeSpan.FromHours(24), now));
        Assert.False(BackupService.IsDue(now.AddHours(-23), TimeSpan.FromHours(24), now));
        Assert.True(BackupService.IsDue(now.AddHours(-24), TimeSpan.FromHours(24), now));
    }
}
