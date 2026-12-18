using System.Net;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>The shared archive budget survives a restart, and explicit downloads count towards it.</summary>
public class ArchiveLimitPersistenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "smm-limits-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private string StateFile => Path.Combine(_dir, "wayback-limits.json");

    private PreviewPolicy NewPolicy() => new(() => _now, PreviewLimits.Approved, StateFile);

    [Fact]
    public void PauseAfter503SurvivesRestart()
    {
        NewPolicy().Charge(startsChain: true, 0, HttpStatusCode.ServiceUnavailable);

        _now = _now.AddSeconds(30);
        var restarted = NewPolicy();
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 12, 2, 0, TimeSpan.Zero), restarted.CooldownUntil);
        Assert.Null(restarted.TryReserve(1, out var reason));
        Assert.Equal(PreviewSuppression.RateLimited, reason);
    }

    [Fact]
    public void UsedBudgetSurvivesRestart()
    {
        var policy = NewPolicy();
        for (var i = 0; i < 10; i++)
        {
            policy.Charge(startsChain: true, 1000);
        }

        var restarted = NewPolicy();
        Assert.Null(restarted.TryReserve(1, out var reason));
        Assert.Equal(PreviewSuppression.Budget, reason);

        _now = _now.AddMinutes(1);
        Assert.NotNull(NewPolicy().TryReserve(1, out _));
    }

    [Fact]
    public void DownloadsDoNotWaitButCountTowardsTheBudget()
    {
        var policy = NewPolicy();
        policy.Charge(startsChain: true, 0);
        policy.Charge(startsChain: false, 400_000);
        Assert.Equal(2, policy.TotalSends);
        // 1 chain of 10 used: background traffic keeps its headroom of 4, so 5 are left for it
        var admitted = 0;
        while (policy.TryReserve(100 + admitted, out _, headroom: 4) is { } traffic)
        {
            traffic.Dispatch();
            policy.Complete(100 + admitted, traffic, suppressCourse: false);
            admitted++;
        }

        Assert.Equal(5, admitted);
    }

    [Fact]
    public void BrokenStateFileIsIgnored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(StateFile, "{ not json");
        Assert.NotNull(NewPolicy().TryReserve(1, out _));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}

public class ArchiveShareTests
{
    [Fact]
    public void ContributionMayUseUpTo25ChainsThumbnailsStayAt10()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var policy = new PreviewPolicy(() => now) { ContributionReserve = 30 };
        var contribution = 0;
        while (policy.TryReserve(1000 + contribution, out _, 0, ArchiveUse.Contribution) is { } t)
        {
            t.Dispatch();
            t.Dispatch();
            policy.Complete(1000 + contribution, t, false);
            contribution++;
        }

        Assert.Equal(25, contribution);
        Assert.Null(policy.TryReserve(1, out _)); // thumbnails come last
    }
}

public class HardArchiveLimitTests
{
    [Fact]
    public void NothingGetsPast25LookupsPerMinute()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var policy = new PreviewPolicy(() => now) { ContributionReserve = 30 };
        var started = 0;
        // downloads, contribution, thumbnails and explicit requests all at once
        for (var round = 0; round < 40; round++)
        {
            if (policy.TryStartLookup(out _)) started++;
            foreach (var use in new[] { ArchiveUse.Contribution, ArchiveUse.Preview, ArchiveUse.Explicit })
            {
                if (policy.TryReserve(5000 + round * 3 + (int)use, out _, 0, use) is { } t)
                {
                    t.Dispatch();
                    policy.Complete(5000 + round * 3 + (int)use, t, false);
                    started++;
                }
            }

            now = now.AddSeconds(1);
        }

        Assert.True(started <= 25, $"{started} lookups in 40 s");
        Assert.False(policy.TryStartLookup(out var wait));
        Assert.True(wait > TimeSpan.Zero);
    }
}

public class ArchiveQueueTests
{
    [Fact]
    public void OwnDownloadsThenAutomaticThenThumbnails()
    {
        var policy = new PreviewPolicy(() => new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
        using (policy.Queue(ArchivePriority.OwnDownload))
        {
            Assert.Null(policy.TryReserve(1, out var r1, 0, ArchiveUse.Contribution));
            Assert.Equal(PreviewSuppression.Busy, r1);
            Assert.Null(policy.TryReserve(2, out _));
            Assert.True(policy.TryStartLookup(out _)); // the download itself gets its slot
        }

        using (policy.Queue(ArchivePriority.Automatic))
        {
            Assert.Null(policy.TryReserve(3, out _)); // thumbnails wait
            Assert.True(policy.TryStartLookup(out _)); // own downloads still go first
            var t = policy.TryReserve(4, out _, 0, ArchiveUse.Contribution);
            Assert.NotNull(t);
            policy.Complete(4, t!, false);
        }

        Assert.NotNull(policy.TryReserve(5, out _)); // nobody waiting: thumbnails may go
    }
}
