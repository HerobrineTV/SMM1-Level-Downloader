using System.Net;

namespace SMMDownloader.LocalServer;

/// <summary>Where the local server listens and which account the console gets.</summary>
public sealed record LocalServerOptions
{
    /// <summary>Address every part binds to. 127.0.0.1 keeps it on this computer.</summary>
    public IPAddress BindAddress { get; init; } = IPAddress.Loopback;

    /// <summary>Address handed to the console in tokens and URLs (normally the bind address).</summary>
    public string? PublicHost { get; init; }

    /// <summary>HTTP port of the account service and the course file server.</summary>
    public int HttpPort { get; init; } = 8383;

    public int SmmAuthPort { get; init; } = 59900;
    public int SmmSecurePort { get; init; } = 59921;
    public int FriendsAuthPort { get; init; } = 60000;
    public int FriendsSecurePort { get; init; } = 60021;

    /// <summary>Principal id the console plays as on this server.</summary>
    public uint UserPid { get; init; } = 1337;

    /// <summary>NEX password of that principal (only meaningful between the console and this server).</summary>
    public string UserPassword { get; init; } = "password";

    /// <summary>Folder for cached course files (created if missing).</summary>
    public string CacheDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMMDownloader", "LocalServer", "courses");

    /// <summary>Base address of the SMM1 level API.</summary>
    public string ApiBaseUrl { get; init; } = Courses.LevelApi.DefaultBaseUrl;

    /// <summary>Set to false to run without network access to the API and the archive (cache only).</summary>
    public bool FetchCourses { get; init; } = true;

    /// <summary>
    /// For a game without updates: only courses saved before this day are handed to the console. Courses from
    /// later game versions can use parts an old version does not know, and the game crashes on them.
    /// </summary>
    public DateTime? LatestCourseDate { get; init; }

    /// <summary>
    /// The player's own Nintendo Network ID: "your uploaded courses" in the game shows the courses this NNID
    /// uploaded to Nintendo's servers back then (the local account has a different player id).
    /// </summary>
    public string? OwnNnid { get; init; }

    /// <summary>
    /// Game versions with their release day (Nintendo support page and news reports). A game plays courses
    /// saved before the next version came out; newer courses can use parts it does not know and crash it.
    /// </summary>
    public static readonly IReadOnlyList<(string Version, DateTime Released)> GameVersions =
    [
        ("1.00", new(2015, 9, 10)),
        ("1.10", new(2015, 9, 23)),
        ("1.20", new(2015, 11, 4)),
        ("1.30", new(2015, 12, 21)),
        ("1.42", new(2016, 4, 6)),
        ("1.45", new(2016, 11, 30)),
        ("1.46", new(2017, 4, 27)),
        ("1.47", new(2017, 11, 7)),
    ];

    /// <summary>The newest course date a game version can load, or null for the latest version (all courses).</summary>
    public static DateTime? LatestCourseDateFor(string? version)
    {
        var index = GameVersions.ToList().FindIndex(v => v.Version == version?.Trim());
        return index < 0 || index == GameVersions.Count - 1 ? null : GameVersions[index + 1].Released;
    }

    public string Host => PublicHost ?? BindAddress.ToString();
}
