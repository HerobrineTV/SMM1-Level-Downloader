using System.Globalization;

namespace SMMDownloader.Avalonia.Models;

public enum FeedLevel
{
    Info,
    Warning,
    Error
}

/// <summary>One line of the notification list or the log: what happened, when and how bad it was.</summary>
public sealed class FeedEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public FeedLevel Level { get; init; } = FeedLevel.Info;
    public string Source { get; init; } = "";
    public string Message { get; init; } = "";

    /// <summary>Exception text or other details; shown under the message in the log.</summary>
    public string Details { get; init; } = "";

    public string TimeText => Time.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public string DateTimeText => Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public bool IsInfo => Level == FeedLevel.Info;
    public bool IsWarning => Level == FeedLevel.Warning;
    public bool IsError => Level == FeedLevel.Error;
    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);
    public bool HasSource => !string.IsNullOrWhiteSpace(Source);
    public string LevelText => Level switch
    {
        FeedLevel.Warning => "WARN",
        FeedLevel.Error => "ERROR",
        _ => "INFO"
    };

    /// <summary>Set by the overlay that shows the entry: whether rows get a delete button.</summary>
    public bool CanDelete { get; set; }

    /// <summary>Set by the overlay that shows the entry: whether error rows get an "Open Log" button.</summary>
    public bool CanOpenLog { get; set; }

    public bool ShowOpenLog => CanOpenLog && IsError;

    public bool Matches(string search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        return Message.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               Source.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               Details.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               TimeText.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    public string ToLogLine()
    {
        var source = HasSource ? $" [{Source}]" : "";
        var line = $"{DateTimeText} {LevelText,-5}{source} {Message}";
        return HasDetails ? line + Environment.NewLine + Details : line;
    }
}
