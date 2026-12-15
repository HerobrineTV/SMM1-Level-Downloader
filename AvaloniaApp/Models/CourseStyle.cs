namespace SMMDownloader.Avalonia.Models;

/// <summary>The four Super Mario Maker game styles.</summary>
public enum GameStyle
{
    Unknown,
    Smb1,
    Smb3,
    Smw,
    Nsmbu
}

/// <summary>The six Super Mario Maker course themes.</summary>
public enum CourseTheme
{
    Unknown,
    Overworld,
    Underground,
    Castle,
    Airship,
    Water,
    GhostHouse
}

/// <summary>
/// Game style and course theme of one course. Shared by every list that shows courses
/// (Saved Courses today, Download and CEMU later).
/// </summary>
public readonly record struct CourseStyleInfo(GameStyle GameStyle, CourseTheme Theme)
{
    public static CourseStyleInfo Unknown => new(GameStyle.Unknown, CourseTheme.Unknown);

    public bool IsKnown => GameStyle != GameStyle.Unknown || Theme != CourseTheme.Unknown;

    /// <summary>Builds the info from the raw header values of a course_data.cdt file.</summary>
    public static CourseStyleInfo FromRaw(string? mode, int theme)
    {
        return new CourseStyleInfo(ParseGameStyle(mode), ParseTheme(theme));
    }

    public static GameStyle ParseGameStyle(string? mode)
    {
        return mode?.Trim().ToUpperInvariant() switch
        {
            "M1" => GameStyle.Smb1,
            "M3" => GameStyle.Smb3,
            "MW" => GameStyle.Smw,
            "WU" => GameStyle.Nsmbu,
            _ => GameStyle.Unknown
        };
    }

    public static CourseTheme ParseTheme(int theme)
    {
        return theme switch
        {
            0 => CourseTheme.Overworld,
            1 => CourseTheme.Underground,
            2 => CourseTheme.Castle,
            3 => CourseTheme.Airship,
            4 => CourseTheme.Water,
            5 => CourseTheme.GhostHouse,
            _ => CourseTheme.Unknown
        };
    }
}

/// <summary>Display names for game styles and themes, in the app's two languages.</summary>
public static class CourseStyleNames
{
    /// <summary>Set by the window when the UI language changes.</summary>
    public static bool UseGerman { get; set; }

    public static IReadOnlyList<GameStyle> AllGameStyles { get; } =
        [GameStyle.Smb1, GameStyle.Smb3, GameStyle.Smw, GameStyle.Nsmbu];

    public static IReadOnlyList<CourseTheme> AllThemes { get; } =
    [
        CourseTheme.Overworld, CourseTheme.Underground, CourseTheme.Castle,
        CourseTheme.Airship, CourseTheme.Water, CourseTheme.GhostHouse
    ];

    public static string GameStyleName(GameStyle style)
    {
        return style switch
        {
            GameStyle.Smb1 => "Super Mario Bros.",
            GameStyle.Smb3 => "Super Mario Bros. 3",
            GameStyle.Smw => "Super Mario World",
            GameStyle.Nsmbu => "New Super Mario Bros. U",
            _ => UseGerman ? "Unbekannter Spielstil" : "Unknown game style"
        };
    }

    public static string GameStyleShortName(GameStyle style)
    {
        return style switch
        {
            GameStyle.Smb1 => "SMB1",
            GameStyle.Smb3 => "SMB3",
            GameStyle.Smw => "SMW",
            GameStyle.Nsmbu => "NSMBU",
            _ => "?"
        };
    }

    public static string ThemeName(CourseTheme theme)
    {
        return (theme, UseGerman) switch
        {
            (CourseTheme.Overworld, false) => "Ground",
            (CourseTheme.Overworld, true) => "Oberwelt",
            (CourseTheme.Underground, false) => "Underground",
            (CourseTheme.Underground, true) => "Untergrund",
            (CourseTheme.Castle, false) => "Castle",
            (CourseTheme.Castle, true) => "Schloss",
            (CourseTheme.Airship, false) => "Airship",
            (CourseTheme.Airship, true) => "Luftschiff",
            (CourseTheme.Water, false) => "Underwater",
            (CourseTheme.Water, true) => "Unterwasser",
            (CourseTheme.GhostHouse, false) => "Ghost House",
            (CourseTheme.GhostHouse, true) => "Geisterhaus",
            (_, true) => "Unbekanntes Thema",
            _ => "Unknown theme"
        };
    }
}
