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

    [JsonPropertyName("useProxy")]
    public bool UseProxy { get; set; }

    [JsonPropertyName("hideViewerInfo")]
    public bool HideViewerInfo { get; set; }

    [JsonPropertyName("firstStartRegistered")]
    public bool FirstStartRegistered { get; set; }

    [JsonPropertyName("lastFullRefresh")]
    public string LastFullRefresh { get; set; } = "";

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
    public bool SearchExact { get; set; }
}
