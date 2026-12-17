using SMMDownloader.Avalonia.Services;
using Xunit;

namespace SMMDownloader.Avalonia.Tests;

public class LegacyLayoutCleanupTests
{
    [Fact]
    public void FileListIsEmbeddedAndHasOnlyPlainNames()
    {
        var names = LegacyLayoutCleanup.ReadFileList();

        Assert.Contains("Avalonia.dll", names);
        Assert.DoesNotContain("SMMDownloader.Avalonia.exe", names);
        Assert.All(names, name => Assert.Equal(Path.GetFileName(name), name));
    }

    [Fact]
    public void DeletesOnlyListedFilesInTheFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "legacy-cleanup-" + Guid.NewGuid().ToString("N"));
        var install = Path.Combine(root, "install");
        Directory.CreateDirectory(Path.Combine(install, "Assets"));
        File.WriteAllText(Path.Combine(install, "Avalonia.dll"), "");
        File.WriteAllText(Path.Combine(install, "mine.txt"), "");
        File.WriteAllText(Path.Combine(install, "Assets", "Avalonia.dll"), "");
        File.WriteAllText(Path.Combine(root, "outside.dll"), "");
        try
        {
            var deleted = LegacyLayoutCleanup.DeleteListedFiles(install, ["Avalonia.dll", "../outside.dll", "missing.dll"]);

            Assert.Equal(1, deleted);
            Assert.False(File.Exists(Path.Combine(install, "Avalonia.dll")));
            Assert.True(File.Exists(Path.Combine(install, "mine.txt")));
            Assert.True(File.Exists(Path.Combine(install, "Assets", "Avalonia.dll")));
            Assert.True(File.Exists(Path.Combine(root, "outside.dll")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
