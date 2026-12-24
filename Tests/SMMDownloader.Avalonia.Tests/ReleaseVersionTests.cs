using SMMDownloader.Avalonia.Services;
using Xunit;

namespace SMMDownloader.Avalonia.Tests;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("RC2_V2.0.0", "RC3_V2.0.0", false)]
    [InlineData("RC1_V2.0.0", "RC3_V2.0.0", false)]
    [InlineData("RC3_V2.0.0", "RC3_V2.0.0", false)]
    [InlineData("RC4_V2.0.0", "RC3_V2.0.0", true)]
    [InlineData("RC10_V2.0.0", "RC9_V2.0.0", true)]
    [InlineData("V2.0.0", "RC3_V2.0.0", true)]
    [InlineData("RC3_V2.0.0", "V2.0.0", false)]
    [InlineData("RC1_V2.0.1", "V2.0.0", true)]
    [InlineData("Pre_1__V2.0.0", "RC1_V2.0.0", false)]
    [InlineData("Pre_1__V2.0.0", "Pre_0__V2.0.0", true)]
    [InlineData("V1.0", "RC3_V2.0.0", false)]
    [InlineData("Alpha-V1.0.1", "Pre-Alpha-V1.0.1", true)]
    [InlineData("RC3_V2.0.0", "RC3_V2.0.0-test1", true)]
    [InlineData("RC3_V2.0.0-test2", "RC3_V2.0.0-test1", true)]
    [InlineData("RC3_V2.0.0-test10", "RC3_V2.0.0-test9", true)]
    [InlineData("RC3_V2.0.0-test1", "RC3_V2.0.0", false)]
    [InlineData("RC2_V2.0.0", "RC3_V2.0.0-test1", false)]
    [InlineData("RC3_V2.0.0-test1", "RC2_V2.0.0", true)]
    [InlineData("V2.0.0", "RC3_V2.0.0-test1", true)]
    [InlineData("something-else", "RC3_V2.0.0", true)]
    public void OnlyLaterReleasesAreNewer(string tag, string current, bool newer) =>
        Assert.Equal(newer, ReleaseVersion.IsNewer(tag, current));

    [Theory]
    [InlineData("RC3_V2.0.0-test1", true)]
    [InlineData("RC3_V2.0.0", true)]
    [InlineData("Pre_1__V2.0.0", true)]
    [InlineData("V2.0.0-test1", true)]
    [InlineData("V2.0.0", false)]
    public void TestBuildsAndReleaseCandidatesArePrereleases(string tag, bool prerelease) =>
        Assert.Equal(prerelease, ReleaseVersion.IsPrerelease(tag));
}
