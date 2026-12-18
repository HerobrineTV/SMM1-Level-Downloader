using System.Collections.ObjectModel;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// App-wide log. Every entry goes to a daily text file (Data/Logs/log-yyyy-MM-dd.txt, the last 14 days
/// are kept) and into <see cref="Entries"/> for the log overlay. Safe to call from any thread.
/// </summary>
public static class AppLog
{
    private const int MaxEntriesInMemory = 3000;
    private const int KeptLogDays = 14;
    private static readonly object FileLock = new();
    private static string? _directory;

    /// <summary>Entries of this session, newest first. Only changed on the UI thread.</summary>
    public static ObservableCollection<FeedEntry> Entries { get; } = [];

    /// <summary>Log source (and filter in the log window) for the answers of the project's own API server.</summary>
    public const string ApiServerSource = "API Server";

    /// <summary>Raised on the UI thread for every entry with level <see cref="FeedLevel.Error"/>.</summary>
    public static event Action<FeedEntry>? ErrorLogged;

    public static string? Directory => _directory;

    public static string? CurrentFile => _directory == null
        ? null
        : Path.Combine(_directory, $"log-{DateTime.Now:yyyy-MM-dd}.txt");

    public static void Initialize(string directory)
    {
        _directory = directory;
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            var old = new DirectoryInfo(directory)
                .GetFiles("log-*.txt")
                .OrderByDescending(file => file.Name, StringComparer.Ordinal)
                .Skip(KeptLogDays);
            foreach (var file in old)
            {
                file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void Info(string message, string source = "") => Write(FeedLevel.Info, message, source, null);

    public static void Warning(string message, string source = "", Exception? exception = null) =>
        Write(FeedLevel.Warning, message, source, exception);

    public static void Error(string message, Exception? exception = null, string source = "") =>
        Write(FeedLevel.Error, message, source, exception);

    private static void Write(FeedLevel level, string message, string source, Exception? exception)
    {
        var entry = new FeedEntry
        {
            Time = DateTime.Now,
            Level = level,
            Source = source,
            Message = message,
            Details = exception?.ToString() ?? ""
        };

        AppendToFile(entry);
        if (Dispatcher.UIThread.CheckAccess())
        {
            Add(entry);
        }
        else
        {
            Dispatcher.UIThread.Post(() => Add(entry));
        }
    }

    private static void Add(FeedEntry entry)
    {
        Entries.Insert(0, entry);
        while (Entries.Count > MaxEntriesInMemory)
        {
            Entries.RemoveAt(Entries.Count - 1);
        }

        if (entry.IsError)
        {
            ErrorLogged?.Invoke(entry);
        }
    }

    private static void AppendToFile(FeedEntry entry)
    {
        var file = CurrentFile;
        if (file == null)
        {
            return;
        }

        try
        {
            lock (FileLock)
            {
                File.AppendAllText(file, entry.ToLogLine() + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }
    }
}
