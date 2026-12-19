using System.IO.Compression;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

public sealed class RestoreServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smm-restore-test-" + Guid.NewGuid().ToString("N"));

    private string Data => Path.Combine(_root, "Data");
    private string Cemu => Path.Combine(_root, "Cemu");
    private string Pending => Path.Combine(_root, "RestorePending");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    private async Task<string> BackUpAsync()
    {
        var result = await new BackupService(Data).CreateBackupAsync(Path.Combine(_root, "Backups"), Cemu, "TEST", null, CancellationToken.None);
        return result.ZipPath;
    }

    [Fact]
    public async Task RestoresAtNextStartAndKeepsNewerFiles()
    {
        Write("Data/data.json", """{"language":"de","contribute":{"instanceId":"old"},"backup":{"keepCount":3}}""");
        Write("Data/downloaded.json", "old list");
        Write("Data/google-drive.token", "secret");
        Write("Cemu/80000001/save.dat", "old save");
        var zip = await BackUpAsync();
        using (var archive = ZipFile.OpenRead(zip))
        {
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("token"));
        }

        Write("Data/data.json", """{"language":"en","contribute":{"instanceId":"new"},"backup":{"keepCount":9}}""");
        Write("Data/downloaded.json", "new list");
        Write("Data/DownloadCache/LATER/course_data.cdt", "later");
        Write("Cemu/80000001/save.dat", "new save");

        var service = new RestoreService(Data);
        await service.PrepareAsync(zip, null, CancellationToken.None);
        Assert.Equal("new list", Read("Data/downloaded.json")); // nothing changes while the app runs

        var outcome = service.ApplyPending();
        Assert.NotNull(outcome);
        Assert.Null(outcome.Error);
        Assert.Equal(2, outcome.FileCount);
        Assert.Equal("old list", Read("Data/downloaded.json"));
        Assert.Equal("later", Read("Data/DownloadCache/LATER/course_data.cdt"));
        Assert.Equal("new save", Read("Cemu/80000001/save.dat"));
        var settings = Read("Data/data.json");
        Assert.Contains("\"de\"", settings);
        Assert.Contains("\"new\"", settings); // identity and backup settings stay
        Assert.Contains("9", settings);
        Assert.False(Directory.Exists(Pending));
        Assert.Null(service.ApplyPending());
    }

    [Fact]
    public async Task RestoresTheCemuSaveOnlyWhenAsked()
    {
        Write("Data/downloaded.json", "x");
        Write("Cemu/80000001/save.dat", "old save");
        var zip = await BackUpAsync();
        Write("Cemu/80000001/save.dat", "new save");

        var service = new RestoreService(Data);
        await service.PrepareAsync(zip, Cemu, CancellationToken.None);
        Assert.Null(service.ApplyPending()!.Error);
        Assert.Equal("old save", Read("Cemu/80000001/save.dat"));
    }

    [Theory]
    [InlineData("Data/../../evil.txt")]
    [InlineData("Data/../CemuSave/evil.txt")]
    public async Task RefusesPathsOutsideTheSection(string entryName)
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "bad.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            AddEntry(archive, "backup-info.json", """{"App":"SMM1 Level Downloader","Version":"x","CreatedUtc":"2026-12-19T00:00:00Z","FileCount":1,"Bytes":1,"IncludesCemuSave":false}""");
            AddEntry(archive, entryName, "evil");
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => new RestoreService(Data).PrepareAsync(zip, null, CancellationToken.None));
        Assert.False(Directory.Exists(Pending));
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
    }

    [Fact]
    public void OtherZipIsNotABackup()
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "other.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            AddEntry(archive, "readme.txt", "x");
        }

        Assert.Null(RestoreService.ReadManifest(zip));
    }

    private static void AddEntry(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }
}
