using System.Text.Json.Serialization;

namespace SMMDownloader.Avalonia.Models;

public sealed class AppSettings
{
    [JsonPropertyName("BackupLevels")]
    public bool BackupLevels { get; set; }

    [JsonPropertyName("selectedProfile")]
    public string SelectedProfile { get; set; } = "";

    [JsonPropertyName("useAPILink")]
    public bool UseApiLink { get; set; } = true;

    [JsonPropertyName("APILink")]
    public string ApiLink { get; set; } = "https://api.bobac-analytics.com/smm1";

    [JsonPropertyName("lastSearchPhrase")]
    public string LastSearchPhrase { get; set; } = "";

    [JsonPropertyName("language")]
    public string Language { get; set; } = "en";

    [JsonPropertyName("recentFoundLevels")]
    public Dictionary<string, LevelInfo> RecentFoundLevels { get; set; } = [];

    /// <summary>How many levels the Random button loads at once (the API allows up to 20).</summary>
    [JsonPropertyName("randomLevelCount")]
    public int RandomLevelCount { get; set; } = 1;

    [JsonPropertyName("useProxy")]
    public bool UseProxy { get; set; }

    /// <summary>Opt-in for automatic archive previews of the selected search result. Off by default.</summary>
    [JsonPropertyName("downloadThumbnailsOnSearch")]
    public bool DownloadThumbnailsOnSearch { get; set; }

    /// <summary>Upper bound of the thumbnail disk cache in MB (0 keeps nothing).</summary>
    [JsonPropertyName("thumbnailCacheLimitMb")]
    public int ThumbnailCacheLimitMb { get; set; } = 100;

    /// <summary>Sharpen large course thumbnails with the local Real-ESRGAN model. On by default.</summary>
    [JsonPropertyName("upscaleThumbnails")]
    public bool UpscaleThumbnails { get; set; } = true;

    /// <summary>Start the local SMM server together with the app.</summary>
    [JsonPropertyName("localServerAutoStart")]
    public bool LocalServerAutoStart { get; set; }

    /// <summary>Old setting "game has no update"; read once and turned into <see cref="LocalServerGameVersion"/> 1.00.</summary>
    [JsonPropertyName("localServerNoUpdate")]
    public bool LocalServerNoUpdate { get; set; }

    /// <summary>The player's game version: the local server only hands out courses it can load.</summary>
    [JsonPropertyName("localServerGameVersion")]
    public string LocalServerGameVersion { get; set; } = "1.47";

    /// <summary>The player's Nintendo Network ID: the game's "your courses" list shows its uploads.</summary>
    [JsonPropertyName("localServerNnid")]
    public string LocalServerNnid { get; set; } = "";

    [JsonPropertyName("hideViewerInfo")]
    public bool HideViewerInfo { get; set; }

    [JsonPropertyName("firstStartRegistered")]
    public bool FirstStartRegistered { get; set; }

    [JsonPropertyName("lastFullRefresh")]
    public string LastFullRefresh { get; set; } = "";

    /// <summary>One-time update of courses downloaded before the course files were patched (Mii, flag, ID).</summary>
    [JsonPropertyName("courseFilesPatched")]
    public bool CourseFilesPatched { get; set; }

    /// <summary>Same update for copies of downloaded courses in the Cemu save (done once Cemu was closed).</summary>
    [JsonPropertyName("cemuCourseFilesPatched")]
    public bool CemuCourseFilesPatched { get; set; }

    [JsonPropertyName("hidePrereleaseWarning")]
    public bool HidePrereleaseWarning { get; set; }

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "system";

    [JsonPropertyName("releaseChannel")]
    public string ReleaseChannel { get; set; } = "stable";

    [JsonPropertyName("debug")]
    public DebugSettings Debug { get; set; } = new();

    [JsonPropertyName("searchParams")]
    public SearchParams SearchParams { get; set; } = new();

    /// <summary>"cemu" or "ftp": where the Coursebot tab and Save Editor read the SMM1 save from.</summary>
    [JsonPropertyName("coursebotSource")]
    public string CoursebotSource { get; set; } = "cemu";

    [JsonPropertyName("wiiUFtp")]
    public WiiUFtpSettings WiiUFtp { get; set; } = new();

    [JsonPropertyName("backup")]
    public BackupSettings Backup { get; set; } = new();

    [JsonPropertyName("contribute")]
    public ContributeSettings Contribute { get; set; } = new();
}

/// <summary>Opt-in: fetch a few levels per minute that the database lacks and send them to the project's server.</summary>
public sealed class ContributeSettings
{
    /// <summary>Off by default; only the user turns it on (settings or the one-time question).</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>The one-time question after the update was answered (either way).</summary>
    [JsonPropertyName("asked")]
    public bool Asked { get; set; }

    /// <summary>Installation id handed out by the server; also kept outside the data folder.</summary>
    [JsonPropertyName("instanceId")]
    public string InstanceId { get; set; } = "";

    [JsonPropertyName("token")]
    public string Token { get; set; } = "";

    /// <summary>Levels this installation added to the database, as the server last reported (shown offline too).</summary>
    [JsonPropertyName("contributedLevels")]
    public int ContributedLevels { get; set; }

    /// <summary>Stored levels of this installation that a second one confirmed.</summary>
    [JsonPropertyName("verifiedLevels")]
    public int VerifiedLevels { get; set; }

    /// <summary>
    /// Also send levels the user downloads (and the database lacks). On by default, but only in effect while
    /// <see cref="Enabled"/> is on, which the user has to turn on (opt-in).
    /// </summary>
    [JsonPropertyName("uploadDownloads")]
    public bool UploadDownloads { get; set; } = true;

    /// <summary>
    /// Levels per minute the contribution fetches from the archive (1 to 30, default 3). The shared archive
    /// budget (10 chains per minute for the whole app) caps it further; downloads always come first.
    /// </summary>
    [JsonPropertyName("levelsPerMinute")]
    public int LevelsPerMinute { get; set; } = 3;

    /// <summary>Downloaded levels waiting to be fetched again from the archive and sent ("upload all my downloaded levels").</summary>
    [JsonPropertyName("backfill")]
    public List<BackfillLevel> Backfill { get; set; } = [];

    /// <summary>Pause after the Wayback Machine asked to slow down; kept so a restart does not end it early.</summary>
    [JsonPropertyName("pausedUntil")]
    public DateTimeOffset? PausedUntil { get; set; }

    /// <summary>Length of the next such pause in minutes (doubles each time, back to 15 after a success).</summary>
    [JsonPropertyName("backoffMinutes")]
    public int BackoffMinutes { get; set; }

    /// <summary>After the archive slowed us down: the levels per minute that still worked, until <see cref="RateCapUntil"/>.</summary>
    [JsonPropertyName("rateCap")]
    public int? RateCap { get; set; }

    [JsonPropertyName("rateCapUntil")]
    public DateTimeOffset? RateCapUntil { get; set; }

    /// <summary>When the last level was handled, so a restart keeps the 3 per minute.</summary>
    [JsonPropertyName("lastStepAt")]
    public DateTimeOffset? LastStepAt { get; set; }
}

/// <summary>A downloaded level whose original course file is sent to the database later.</summary>
public sealed class BackfillLevel
{
    [JsonPropertyName("id")]
    public long LevelId { get; set; }

    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("tries")]
    public int Tries { get; set; }
}

/// <summary>Backups of the downloaded courses and data files (ZIP per run into a folder of the user's choice).</summary>
public sealed class BackupSettings
{
    /// <summary>"manual" (reminder after <see cref="ReminderDays"/>), "auto" (every <see cref="IntervalHours"/>) or "off".</summary>
    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "manual";

    /// <summary>Target folder; empty = Documents\SMM1 Level Downloader Backups. Can be a Google Drive/OneDrive folder.</summary>
    [JsonPropertyName("folder")]
    public string Folder { get; set; } = "";

    [JsonPropertyName("intervalHours")]
    public int IntervalHours { get; set; } = 24;

    [JsonPropertyName("reminderDays")]
    public int ReminderDays { get; set; } = 7;

    /// <summary>How many backup ZIPs are kept; older ones are deleted.</summary>
    [JsonPropertyName("keepCount")]
    public int KeepCount { get; set; } = 10;

    /// <summary>Also back up the SMM1 save of Cemu (all profiles), if Cemu is found.</summary>
    [JsonPropertyName("includeCemuSave")]
    public bool IncludeCemuSave { get; set; } = true;

    [JsonPropertyName("lastBackupUtc")]
    public DateTime? LastBackupUtc { get; set; }

    /// <summary>Also upload every backup to the connected Google Drive.</summary>
    [JsonPropertyName("uploadToDrive")]
    public bool UploadToDrive { get; set; } = true;

    /// <summary>Random id that marks this installation's uploads, so only its own old backups are removed from the Drive.</summary>
    [JsonPropertyName("driveDeviceId")]
    public string DriveDeviceId { get; set; } = "";

    /// <summary>When the manual-mode reminder was last shown; it asks at most once a day.</summary>
    [JsonPropertyName("lastReminderUtc")]
    public DateTime? LastReminderUtc { get; set; }
}

/// <summary>Wii U FTP connection. The password is never stored.</summary>
public sealed class WiiUFtpSettings
{
    [JsonPropertyName("host")]
    public string Host { get; set; } = "";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 21;

    [JsonPropertyName("user")]
    public string User { get; set; } = "";

    /// <summary>Selected save, "titleId/user"; empty = first one found.</summary>
    [JsonPropertyName("profile")]
    public string Profile { get; set; } = "";
}

public sealed class DebugSettings
{
    [JsonPropertyName("levelViewer")]
    public bool LevelViewer { get; set; }

    [JsonPropertyName("tileRegions")]
    public bool TileRegions { get; set; }

    [JsonPropertyName("showGrid")]
    public bool ShowGrid { get; set; } = true;
}

public sealed class SearchParams
{
    public bool LevelName { get; set; }
    public bool LevelID { get; set; }
    public bool CreatorName { get; set; }
    public bool CreatorID { get; set; }
    public SearchFilters Filters { get; set; } = new();
}

public sealed class SearchFilters
{
    public int? MinStars { get; set; }
    public int? MaxStars { get; set; }
    public double? MinClearRate { get; set; }
    public double? MaxClearRate { get; set; }
    public int? MinAttempts { get; set; }
    public int? MaxAttempts { get; set; }
    public int? MinClears { get; set; }
    public int? MaxClears { get; set; }
    public int? MinObjects { get; set; }
    public int? MaxObjects { get; set; }
    public int? MinTimeLimit { get; set; }
    public int? MaxTimeLimit { get; set; }

    /// <summary>Upload date range, inclusive, as yyyy-MM-dd.</summary>
    public string? UploadFrom { get; set; }
    public string? UploadTo { get; set; }

    /// <summary>API codes M1, M3, MW, WU; empty means all.</summary>
    public List<string> GameStyles { get; set; } = [];

    /// <summary>Theme numbers 0-5 (ground ... ghost house); empty means all.</summary>
    public List<int> Themes { get; set; } = [];

    /// <summary>Only levels whose course file the database already stores.</summary>
    public bool OnlyWithCourseFile { get; set; }

    public string OrderBy { get; set; } = "entry";
    public string OrderDirection { get; set; } = "desc";

    public bool HasRangeFilter => ActiveRangeFilterCount > 0;

    /// <summary>How many filters are set (sorting does not count).</summary>
    public int ActiveRangeFilterCount =>
        new object?[]
            {
                MinStars, MaxStars, MinClearRate, MaxClearRate, MinAttempts, MaxAttempts, MinClears, MaxClears,
                MinObjects, MaxObjects, MinTimeLimit, MaxTimeLimit,
                string.IsNullOrEmpty(UploadFrom) ? null : UploadFrom,
                string.IsNullOrEmpty(UploadTo) ? null : UploadTo
            }
            .Count(value => value != null) +
        (GameStyles.Count > 0 ? 1 : 0) + (Themes.Count > 0 ? 1 : 0) + (OnlyWithCourseFile ? 1 : 0);

    public SearchFilters Clone()
    {
        var copy = (SearchFilters)MemberwiseClone();
        copy.GameStyles = [.. GameStyles];
        copy.Themes = [.. Themes];
        return copy;
    }

    public string ToQueryString()
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var parts = new List<string>();
        void Add(string key, IFormattable? value)
        {
            if (value != null)
            {
                parts.Add($"{key}={value.ToString(null, culture)}");
            }
        }

        Add("minstars", MinStars);
        Add("maxstars", MaxStars);
        Add("minclearrate", MinClearRate);
        Add("maxclearrate", MaxClearRate);
        Add("minattempts", MinAttempts);
        Add("maxattempts", MaxAttempts);
        Add("minclears", MinClears);
        Add("maxclears", MaxClears);
        Add("minobjects", MinObjects);
        Add("maxobjects", MaxObjects);
        Add("mintimelimit", MinTimeLimit);
        Add("maxtimelimit", MaxTimeLimit);
        if (!string.IsNullOrEmpty(UploadFrom)) parts.Add("uploadfrom=" + UploadFrom);
        if (!string.IsNullOrEmpty(UploadTo)) parts.Add("uploadto=" + UploadTo);
        if (GameStyles.Count > 0) parts.Add("gamestyle=" + string.Join(",", GameStyles));
        if (Themes.Count > 0) parts.Add("theme=" + string.Join(",", Themes.Select(t => t.ToString(culture))));
        if (OnlyWithCourseFile) parts.Add("hascoursefile=1");

        if (!string.IsNullOrWhiteSpace(OrderBy) && OrderBy != "entry")
        {
            parts.Add($"orderby={Uri.EscapeDataString(OrderBy)}");
        }

        if (OrderDirection == "asc")
        {
            parts.Add("order=asc");
        }

        return string.Join("&", parts);
    }
}
