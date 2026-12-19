using System.Text;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Starts the downloader when the user logs in. The entry itself is the source of truth (no copy in
/// the settings): Windows uses the per-user Run key, Linux an XDG autostart .desktop file. Nothing
/// needs admin rights. Other systems are not supported.
/// </summary>
public sealed class AutostartService
{
    public const string StartArgument = "--autostart";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SMM1LevelDownloader";

    private readonly string _runKeyPath;
    private readonly string _desktopFile;
    private readonly Func<string?> _executable;
    private readonly bool _windows;
    private readonly bool _linux;

    public AutostartService()
        : this(RunKeyPath, DefaultDesktopFile(), CurrentExecutable, OperatingSystem.IsWindows(), OperatingSystem.IsLinux())
    {
    }

    /// <summary>For tests: another registry key, another .desktop path, a fixed executable.</summary>
    internal AutostartService(string runKeyPath, string desktopFile, Func<string?> executable, bool windows, bool linux)
    {
        _runKeyPath = runKeyPath;
        _desktopFile = desktopFile;
        _executable = executable;
        _windows = windows;
        _linux = linux;
    }

    public bool IsSupported => (_windows || _linux) && !string.IsNullOrEmpty(_executable());

    public bool IsEnabled()
    {
        try
        {
            if (_windows && OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(_runKeyPath);
                return key?.GetValue(ValueName) is string { Length: > 0 };
            }

            return _linux && File.Exists(_desktopFile);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not read the autostart entry: {ex.Message}", "Autostart");
            return false;
        }
    }

    /// <summary>Adds or removes the entry. Returns false (and logs) when the system refused.</summary>
    public bool SetEnabled(bool enabled)
    {
        var exe = _executable();
        if (string.IsNullOrEmpty(exe))
        {
            return false;
        }

        try
        {
            if (_windows && OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true);
                if (enabled)
                {
                    key.SetValue(ValueName, $"\"{exe}\" {StartArgument}");
                }
                else
                {
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                }

                return true;
            }

            if (_linux)
            {
                if (enabled)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_desktopFile)!);
                    File.WriteAllText(_desktopFile, DesktopEntry(exe), new UTF8Encoding(false));
                }
                else if (File.Exists(_desktopFile))
                {
                    File.Delete(_desktopFile);
                }

                return true;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not change the autostart entry: {ex.Message}", "Autostart");
        }

        return false;
    }

    /// <summary>After an update or a move the entry may point to an old path: write it again.</summary>
    public void RefreshIfEnabled()
    {
        if (IsSupported && IsEnabled())
        {
            SetEnabled(true);
        }
    }

    internal static string DesktopEntry(string exe) =>
        "[Desktop Entry]\n" +
        "Type=Application\n" +
        "Name=SMM1 Level Downloader\n" +
        $"Exec=\"{exe.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" {StartArgument}\n" +
        "X-GNOME-Autostart-enabled=true\n" +
        "Terminal=false\n";

    private static string DefaultDesktopFile()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config))
        {
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        return Path.Combine(config, "autostart", "smm1-level-downloader.desktop");
    }

    /// <summary>An AppImage runs from a temporary mount; the autostart has to start the AppImage itself.</summary>
    internal static string? CurrentExecutable() =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage : Environment.ProcessPath;
}
