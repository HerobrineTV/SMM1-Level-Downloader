using System.Text.RegularExpressions;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Order of the release tags: Pre-Alpha-V1.0.1, Alpha-V1.0.1, Pre_1__V2.0.0, RC2_V2.0.0, V2.0.0.
/// The version number counts first, then the stage, then the number of the stage. A test build
/// (RC3_V2.0.0-test1) comes before the release it is named after.
/// </summary>
public static partial class ReleaseVersion
{
    private const int FinalStage = 4;
    private const int NoTestBuild = int.MaxValue;

    /// <summary>
    /// True for test builds and everything before a final release. These installations look for pre-releases
    /// as well, whatever the release channel setting says.
    /// </summary>
    public static bool IsPrerelease(string tag) =>
        Parse(tag) is { } version && (version.Stage < FinalStage || version.TestNumber != NoTestBuild);

    /// <summary>
    /// True when <paramref name="tag"/> is a later release than <paramref name="currentTag"/>, so a test build
    /// that is not on GitHub yet is not offered an older release. A tag in an unknown format counts as newer.
    /// </summary>
    public static bool IsNewer(string tag, string currentTag)
    {
        if (string.Equals(tag, currentTag, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Parse(tag) is not { } candidate || Parse(currentTag) is not { } current || candidate.CompareTo(current) > 0;
    }

    private static (Version Version, int Stage, int StageNumber, int TestNumber)? Parse(string tag)
    {
        var match = TagPattern().Match(tag.Trim());
        if (!match.Success)
        {
            return null;
        }

        int Number(string group) => int.TryParse(match.Groups[group].Value, out var value) ? value : 0;
        var stage = match.Groups["stage"].Value.ToLowerInvariant() switch
        {
            "pre-alpha" => 0,
            "alpha" => 1,
            "pre" => 2,
            "rc" => 3,
            _ => FinalStage
        };
        return (new Version(Number("major"), Number("minor"), Number("patch")), stage, Number("number"),
            match.Groups["test"].Success ? Number("test") : NoTestBuild);
    }

    [GeneratedRegex(@"^(?:(?<stage>pre-alpha|alpha|pre|rc)[-_]*(?<number>\d+)?[-_]*)?v(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?:-test(?<test>\d+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
