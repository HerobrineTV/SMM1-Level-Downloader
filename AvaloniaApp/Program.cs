using Avalonia;
using System.Runtime.InteropServices;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

internal static class Program
{
    /// <summary>Followed by the id of the process that is closing for a restart.</summary>
    public const string RestartArgument = "--restart-after";

    private const string AppUserModelId = "TastelessStudios.SMM1LevelDownloader";

    [STAThread]
    public static void Main(string[] args)
    {
        if (UpdateInstaller.TryHandleUpdateArgs(args))
        {
            return;
        }

        WaitForPreviousInstance(args);
        LegacyLayoutCleanup.Run();

        if (OperatingSystem.IsWindows())
        {
            SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error("Unhandled error", e.ExceptionObject as Exception, "App");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("Unobserved task error", e.Exception, "App");
            e.SetObserved();
        };

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    /// <summary>After a restart the old process must be gone before the data folder is touched.</summary>
    private static void WaitForPreviousInstance(string[] args)
    {
        var index = Array.IndexOf(args, RestartArgument);
        if (index < 0 || index + 1 >= args.Length || !int.TryParse(args[index + 1], out var processId))
        {
            return;
        }

        try
        {
            using var previous = System.Diagnostics.Process.GetProcessById(processId);
            previous.WaitForExit(TimeSpan.FromSeconds(30));
        }
        catch (ArgumentException)
        {
            // already closed
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Popups (dropdowns, tooltips) render inside the window instead of opening a native window,
            // so the first open of a dropdown does not stall and popups follow the app theme.
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
    }

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(
        [MarshalAs(UnmanagedType.LPWStr)] string appId);
}
