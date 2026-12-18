using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

public sealed class AutostartServiceTests
{
    [Fact]
    public void LinuxEntryIsWrittenAndRemoved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "smm-autostart-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(dir, "autostart", "smm1-level-downloader.desktop");
        try
        {
            var service = new AutostartService("unused", file, () => "/opt/smm \"dl\"/SMMDownloader.Avalonia", windows: false, linux: true);
            Assert.True(service.IsSupported);
            Assert.False(service.IsEnabled());

            Assert.True(service.SetEnabled(true));
            Assert.True(service.IsEnabled());
            var text = File.ReadAllText(file);
            Assert.Contains("Exec=\"/opt/smm \\\"dl\\\"/SMMDownloader.Avalonia\" --autostart", text);
            Assert.StartsWith("[Desktop Entry]\n", text);

            Assert.True(service.SetEnabled(false));
            Assert.False(service.IsEnabled());
            Assert.False(File.Exists(file));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void WindowsEntryGoesToTheGivenRunKey()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var keyPath = @"Software\SMM1LevelDownloaderTests\Run-" + Guid.NewGuid().ToString("N");
        try
        {
            var service = new AutostartService(keyPath, "unused", () => @"C:\Apps\SMM\SMMDownloader.Avalonia.exe", windows: true, linux: false);
            Assert.False(service.IsEnabled());
            Assert.True(service.SetEnabled(true));
            Assert.True(service.IsEnabled());
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath))
            {
                Assert.Equal("\"C:\\Apps\\SMM\\SMMDownloader.Avalonia.exe\" --autostart", key!.GetValue("SMM1LevelDownloader"));
            }

            Assert.True(service.SetEnabled(false));
            Assert.False(service.IsEnabled());
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\SMM1LevelDownloaderTests", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void UnsupportedSystemOffersNothing()
    {
        var service = new AutostartService("unused", "unused", () => "/x", windows: false, linux: false);
        Assert.False(service.IsSupported);
        Assert.False(service.SetEnabled(true));
    }
}
