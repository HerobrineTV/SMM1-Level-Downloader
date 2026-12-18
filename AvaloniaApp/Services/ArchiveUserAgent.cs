namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// The User-Agent every request to the Internet Archive sends, so the archive can tell who is asking
/// (the Internet Archive asks automated tools to identify themselves). No keys or personal data.
/// </summary>
public static class ArchiveUserAgent
{
    public const string ProjectUrl = "https://github.com/HerobrineTV/SMM1-Level-Downloader";

    /// <summary>Set once at start with the release tag.</summary>
    public static string Value { get; set; } = $"SMM1-Level-Downloader (+{ProjectUrl})";
}
