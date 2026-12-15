using System.Security.Cryptography;
using System.Text.Json;
using SMMDownloader.Avalonia.Services.Thumbnails;
using Xunit.Abstractions;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// Opt-in live check (SMM_LIVE_PREVIEW=1): fetches up to two already-downloaded courses through the
/// preview chain (2 requests each, well under the approved 10 chains per minute) and compares the
/// validated members with the files the normal download pipeline wrote earlier.
/// </summary>
public class LiveSmokeTests(ITestOutputHelper output)
{
    [Fact]
    public async Task PreviewChainMatchesEarlierNormalDownloads()
    {
        if (Environment.GetEnvironmentVariable("SMM_LIVE_PREVIEW") != "1")
        {
            return;
        }

        SyntheticCourse.EnsureAvalonia();
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(LocalFixtures.DataDirectory, "downloaded.json")));
        var candidates = document.RootElement.EnumerateObject()
            .Select(entry => (Id: entry.Value.GetProperty("levelid").ToString(), Url: entry.Value.GetProperty("url").GetString()))
            .Where(entry => long.TryParse(entry.Id, out _))
            .Select(entry => (Id: long.Parse(entry.Id), entry.Url, Folder: Path.Combine(LocalFixtures.DataDirectory, "DownloadCache", entry.Id)))
            .Where(entry => File.Exists(Path.Combine(entry.Folder, "thumbnail1.tnl")) && File.Exists(Path.Combine(entry.Folder, "thumbnail0.tnl")))
            .Take(2)
            .ToList();

        var fetcher = WaybackPreviewFetcher.CreateDefault();
        foreach (var (id, url, folder) in candidates)
        {
            var target = ArchiveTarget.TryCreate(id, url);
            Assert.NotNull(target);
            var traffic = new PreviewTraffic();
            var result = await fetcher.FetchAsync(target!, traffic, CancellationToken.None);
            output.WriteLine($"{id}: {result.Outcome} sends={traffic.Sends} bytes={traffic.Bytes} ts={result.Capture?.Timestamp}");
            Assert.Equal(FetchOutcome.Captured, result.Outcome);

            var package = Smm1CoursePackage.Validate(result.Capture!.Raw);
            foreach (var member in package.Members)
            {
                var local = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, CourseRoles.FileName(member.Role)))));
                output.WriteLine($"  {CourseRoles.FileName(member.Role)} {member.Sha256[..12]} local {local[..12]}");
                Assert.Equal(local, member.Sha256);
            }

            using var thumbnail = TnlThumbnail.Decode(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span, out var status);
            output.WriteLine($"  thumbnail {status} {thumbnail?.PixelSize}");
            await Task.Delay(TimeSpan.FromSeconds(6));
        }
    }
}
