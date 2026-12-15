using Avalonia;
using System.Runtime.InteropServices;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

internal static class Program
{
    private const string AppUserModelId = "TastelessStudios.SMM1LevelDownloader";

    [STAThread]
    public static void Main(string[] args)
    {
        if (UpdateInstaller.TryHandleUpdateArgs(args))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        }

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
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
