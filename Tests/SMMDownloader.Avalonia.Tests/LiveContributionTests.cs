using SMMDownloader.Avalonia.Services.Contribution;
using SMMDownloader.Avalonia.Services.Thumbnails;
using Xunit;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// Against a test instance of the contribution API (never the live server):
/// SMM_CONTRIB_API=http://host:39880/smm1. With SMM_CONTRIB_WAYBACK=1 one leased level is really
/// fetched from the Wayback Machine (2 requests) and uploaded, so the server parses a real capture.
/// </summary>
public sealed class LiveContributionTests
{
    private static string? Api => Environment.GetEnvironmentVariable("SMM_CONTRIB_API");

    [Fact]
    public async Task RegisterLeaseReportAgainstTestServer()
    {
        if (string.IsNullOrEmpty(Api))
        {
            return;
        }

        var client = new ContributionClient(() => Api!, "test");
        var hash = Convert.ToHexString(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray()).ToLowerInvariant();
        var reg = await client.RegisterAsync(hash, null, null, CancellationToken.None);
        Assert.Equal(ContributionCallStatus.Ok, reg.Status);
        var (id, token) = reg.Value;

        var again = await client.RegisterAsync(hash, null, null, CancellationToken.None);
        Assert.Equal(id, again.Value.InstanceId);

        var lease = await client.LeaseAsync(id, again.Value.Token, 1, CancellationToken.None);
        Assert.Equal(ContributionCallStatus.Ok, lease.Status);
        var l = Assert.Single(lease.Value!.Leases!);
        Assert.NotNull(ArchiveTarget.TryCreate(l.LevelId, l.Url));

        var bad = await client.UploadAsync(id, again.Value.Token, l.LeaseId, [1, 2, 3], CancellationToken.None);
        Assert.Equal(ContributionCallStatus.Rejected, bad.Status);

        var old = await client.LeaseAsync(id, token, 1, CancellationToken.None);
        Assert.Equal(ContributionCallStatus.Unauthorized, old.Status);

        var stats = await client.StatsAsync(id, again.Value.Token, CancellationToken.None);
        Assert.Equal(1, stats.Value!.Rejected);
    }

    [Fact]
    public async Task DownloadedFileIsSubmitted()
    {
        if (string.IsNullOrEmpty(Api))
        {
            return;
        }

        using var http = new HttpClient();
        var fixture = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(Api!.Replace("/smm1", "") + "/test/fixture")).RootElement;
        var levelId = fixture.GetProperty("levelid").GetInt64();
        var packed = Convert.FromBase64String(fixture.GetProperty("packed").GetString()!);

        var client = new ContributionClient(() => Api!, "test");
        var hash = Convert.ToHexString(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray()).ToLowerInvariant();
        var (id, token) = (await client.RegisterAsync(hash, null, null, CancellationToken.None)).Value;
        var first = await client.SubmitAsync(id, token, levelId, packed, CancellationToken.None);
        Assert.Equal(ContributionCallStatus.Ok, first.Status);
        Assert.Contains(first.Value, new[] { "stored", "duplicate" });
        var second = await client.SubmitAsync(id, token, levelId, packed, CancellationToken.None);
        Assert.Equal("duplicate", second.Value);
    }

    [Fact]
    public async Task RealCaptureIsAcceptedByTheServer()
    {
        if (string.IsNullOrEmpty(Api) || Environment.GetEnvironmentVariable("SMM_CONTRIB_WAYBACK") != "1")
        {
            return;
        }

        var client = new ContributionClient(() => Api!, "test");
        var hash = Convert.ToHexString(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray()).ToLowerInvariant();
        var (id, token) = (await client.RegisterAsync(hash, null, null, CancellationToken.None)).Value;
        var settings = new SMMDownloader.Avalonia.Models.ContributeSettings { Enabled = true, InstanceId = id, Token = token };
        var fetcher = WaybackPreviewFetcher.CreateDefault("SMM1-Level-Downloader/test (+https://github.com/HerobrineTV/SMM1-Level-Downloader; contribution test, 1 level)");
        var service = new ContributionService(settings, () => { }, client, new PreviewPolicy(), fetcher.FetchAsync, () => false,
            (_, _) => Task.CompletedTask, null, () => hash);

        await service.StepAsync(CancellationToken.None);

        var stats = await client.StatsAsync(id, token, CancellationToken.None);
        Assert.True(stats.Value!.Accepted + stats.Value.NotArchived == 1,
            $"state {service.Status.State} {service.Status.Detail}, accepted {stats.Value.Accepted}, rejected {stats.Value.Rejected}");
    }
}
