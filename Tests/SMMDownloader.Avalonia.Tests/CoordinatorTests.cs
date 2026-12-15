using System.Collections.Concurrent;
using System.Diagnostics;
using SMMDownloader.Avalonia.Services.Thumbnails;
using Xunit.Abstractions;

namespace SMMDownloader.Avalonia.Tests;

public class CoordinatorTests(ITestOutputHelper output)
{
    private const string Provider = "https://api.bobac-analytics.com/smm1";
    private static readonly byte[] Raw = SyntheticCourse.Package();

    [Fact]
    public async Task FirstEligiblePreviewRunsOneChainAndSettles()
    {
        using var h = new Harness();
        var row = h.Row();

        Assert.Equal(PreviewState.Waiting, h.Coordinator.Select(row)!.State);
        var ready = await h.WaitFor(PreviewState.Ready);

        Assert.Equal(1, h.Fetches);
        Assert.Equal(1, h.Coordinator.ChainsStarted);
        Assert.Equal(Raw, ready.Package!.CopyRaw());
        Assert.True(h.Coordinator.HasSettledCandidate);
        Assert.Equal(2, h.Policy.TotalSends);
    }

    [Fact]
    public async Task MatchingCacheHitNeedsZeroRequests()
    {
        using var h = new Harness();
        var row = h.Row();
        h.Coordinator.Select(row);
        await h.WaitFor(PreviewState.Ready);

        var again = h.Coordinator.Select(row);

        Assert.Equal(PreviewState.Ready, again!.State);
        await Task.Delay(50);
        Assert.Equal(1, h.Fetches);
    }

    [Fact]
    public async Task PreviewThenDownloadReusesPackageWithoutRequests()
    {
        using var h = new Harness();
        var row = h.Row();
        h.Coordinator.Select(row);
        var ready = await h.WaitFor(PreviewState.Ready);

        var claimed = await h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, row.Target);

        Assert.Same(ready.Package, claimed);
        Assert.Equal(1, h.Fetches);
        Assert.False(h.Coordinator.HasSettledCandidate); // exclusively owned by the download now
        Assert.Null(await h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, row.Target));
    }

    [Fact]
    public async Task DownloadDuringMatchingAcquisitionAdoptsIt()
    {
        using var h = new Harness { HoldFetch = true };
        var row = h.Row();
        h.Coordinator.Select(row);
        await h.WaitForFetchStarted();

        var claim = h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, row.Target);
        h.Coordinator.DownloadStarted();
        h.Coordinator.Select(h.Row()); // a later row change must not redirect or cancel the adopted work
        h.Release();
        var package = await claim;

        Assert.NotNull(package);
        Assert.Equal(1, h.Fetches);
        h.Coordinator.DownloadFinished();
    }

    [Fact]
    public async Task FailedAdoptedAcquisitionReturnsNullWithoutRetry()
    {
        using var h = new Harness { HoldFetch = true, Outcome = FetchOutcome.Network };
        var row = h.Row();
        h.Coordinator.Select(row);
        await h.WaitForFetchStarted();

        var claim = h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, row.Target);
        h.Release();

        Assert.Null(await claim);
        await Task.Delay(100);
        Assert.Equal(1, h.Fetches);
    }

    [Fact]
    public async Task RapidSelectionOnlyStartsTheLastRow()
    {
        using var h = new Harness();
        var rows = Enumerable.Range(0, 10).Select(_ => h.Row()).ToList();
        foreach (var row in rows)
        {
            h.Coordinator.Select(row);
        }

        var ready = await h.WaitFor(PreviewState.Ready);

        Assert.True(ready.Identity.Matches(rows[^1]));
        Assert.Equal(1, h.Fetches);
    }

    [Fact]
    public async Task LateCompletionOfOldRowIsNeverPresented()
    {
        using var h = new Harness { HoldFetch = true };
        var first = h.Row();
        h.Coordinator.Select(first);
        await h.WaitForFetchStarted();

        var second = h.Row();
        h.Coordinator.Select(second); // cancels the first, which drains before the second starts
        h.HoldFetch = false;
        h.Release();
        var ready = await h.WaitFor(PreviewState.Ready);

        Assert.True(ready.Identity.Matches(second));
        Assert.DoesNotContain(h.Updates, update => update.Identity.Matches(first) && update.State == PreviewState.Ready);
        Assert.Equal(2, h.Fetches);
    }

    [Fact]
    public async Task DifferentProviderTargetOrRowIsACacheMismatch()
    {
        using var h = new Harness();
        var row = h.Row();
        h.Coordinator.Select(row);
        await h.WaitFor(PreviewState.Ready);

        var otherTarget = ArchiveTarget.TryCreate(FetcherTests.LevelId, FetcherTests.Url.Replace("abc", "xyz"))!;
        Assert.Null(await h.Coordinator.ClaimForDownloadAsync("https://other.example/smm1", row.Owner, row.Target));
        Assert.Null(await h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, otherTarget));
        Assert.Null(await h.Coordinator.ClaimForDownloadAsync(Provider, new object(), row.Target)); // same ID, other row
        Assert.True(h.Coordinator.HasSettledCandidate);
    }

    [Fact]
    public async Task ExpiredCandidateIsNotReused()
    {
        using var h = new Harness();
        var row = h.Row();
        h.Coordinator.Select(row);
        await h.WaitFor(PreviewState.Ready);

        h.Now += TimeSpan.FromMinutes(11);

        Assert.Null(await h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, row.Target));
        Assert.NotEqual(PreviewState.Ready, h.Coordinator.Select(row)!.State);
    }

    [Fact]
    public async Task DeclinedDownloadKeepsEligibleCache()
    {
        // The app has no destination picker; the closest equivalent is a download that never claims.
        using var h = new Harness();
        var row = h.Row();
        h.Coordinator.Select(row);
        await h.WaitFor(PreviewState.Ready);

        h.Coordinator.DownloadStarted();
        h.Coordinator.DownloadFinished();

        Assert.True(h.Coordinator.HasSettledCandidate);
        Assert.NotNull(await h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, row.Target));
    }

    [Fact]
    public async Task RateLimitedResponseSuppressesOptionalAcquisition()
    {
        using var h = new Harness { Outcome = FetchOutcome.RateLimited, ThrottleWithRetryAfter = TimeSpan.FromMinutes(5) };
        h.Coordinator.Select(h.Row());
        await h.WaitFor(PreviewState.RateLimited);

        h.Outcome = FetchOutcome.Captured;
        h.Coordinator.Select(h.Row());
        await h.WaitFor(PreviewState.RateLimited, skip: 1);

        Assert.Equal(1, h.Fetches);
        h.Now += TimeSpan.FromMinutes(11); // cooldown and per-course suppression expired
        h.Coordinator.Select(h.Row());
        await h.WaitFor(PreviewState.Ready);
        Assert.Equal(2, h.Fetches);
    }

    [Fact]
    public async Task AtMostTenChainsPerMinute()
    {
        using var h = new Harness();
        for (var i = 0; i < 12; i++)
        {
            var row = h.Row();
            h.Coordinator.Select(row);
            await h.WaitForAny(row);
        }

        Assert.Equal(10, h.Fetches);
        Assert.Equal(2, h.Updates.Count(update => update.State == PreviewState.RateLimited));
        h.Now += TimeSpan.FromMinutes(1);
        var later = h.Row();
        h.Coordinator.Select(later);
        await h.WaitForAny(later);
        Assert.Equal(11, h.Fetches);
    }

    [Fact]
    public async Task BackgroundRowsRunOneAtATimeInOrder()
    {
        using var h = new Harness();
        var rows = Enumerable.Range(0, 3).Select(_ => h.Row()).ToList();

        h.Coordinator.SetBackground(rows);
        await h.WaitUntil(() => h.Acquired.Count == 3);

        Assert.Equal(3, h.Fetches);
        Assert.Equal(1, h.MaxConcurrentFetches);
        Assert.True(rows.Zip(h.Acquired).All(pair => pair.First.Matches(pair.Second)));
        Assert.False(h.Coordinator.HasSettledCandidate); // background packages are handed out, not kept
    }

    [Fact]
    public async Task BackgroundLeavesBudgetForTheSelection()
    {
        using var h = new Harness();
        h.Coordinator.SetBackground(Enumerable.Range(0, 12).Select(_ => h.Row()).ToList());
        await h.WaitUntil(() => h.Acquired.Count == 8);
        await Task.Delay(100);

        Assert.Equal(8, h.Fetches);
        Assert.Equal(4, h.Coordinator.BackgroundCount);

        var selected = h.Row();
        h.Coordinator.Select(selected);
        var ready = await h.WaitFor(PreviewState.Ready);
        Assert.True(ready.Identity.Matches(selected));
        Assert.Equal(9, h.Fetches);
    }

    [Fact]
    public async Task SelectionGoesBeforeQueuedRows()
    {
        using var h = new Harness { HoldFetch = true };
        var first = h.Row();
        var queued = h.Row();
        h.Coordinator.SetBackground([first, queued]);
        await h.WaitForFetchStarted();

        var selected = h.Row();
        h.Coordinator.Select(selected);
        await Task.Delay(60); // debounce elapsed while the background chain still runs
        Assert.Equal(1, h.Fetches);

        for (var i = 0; i < 3; i++)
        {
            var expected = i + 1;
            await h.WaitUntil(() => h.Fetches == expected);
            h.Release();
            await h.WaitUntil(() => h.Acquired.Count == expected);
        }

        Assert.Equal([first, selected, queued], h.Acquired.ToArray());
        Assert.True(h.Coordinator.HasSettledCandidate); // only the selection is kept in memory
    }

    [Fact]
    public async Task DownloadPausesBackgroundAndKeepsTheRow()
    {
        using var h = new Harness { HoldFetch = true };
        var first = h.Row();
        h.Coordinator.SetBackground([first, h.Row()]);
        await h.WaitForFetchStarted();

        h.Coordinator.DownloadStarted();
        await h.WaitUntil(() => h.LastFetchCancelled);
        await Task.Delay(50);
        Assert.Equal(1, h.Fetches);
        Assert.Equal(2, h.Coordinator.BackgroundCount);

        h.HoldFetch = false;
        h.Coordinator.DownloadFinished();
        await h.WaitUntil(() => h.Acquired.Count == 2);
        Assert.True(first.Matches(h.Acquired.First()));
    }

    [Fact]
    public async Task BackgroundWaitsForTheSettingAndStopsOnNewSearch()
    {
        using var h = new Harness { Enabled = false, HoldFetch = true };
        h.Coordinator.SetBackground([h.Row(), h.Row()]);
        await Task.Delay(50);
        Assert.Equal(0, h.Fetches);

        h.Enabled = true;
        h.Coordinator.EnabledChanged();
        await h.WaitForFetchStarted();

        h.Coordinator.SetBackground([]);
        await h.WaitUntil(() => h.LastFetchCancelled);
        await Task.Delay(50);
        Assert.Equal(1, h.Fetches);
        Assert.Equal(0, h.Coordinator.BackgroundCount);
        Assert.Empty(h.Acquired);
    }

    [Fact]
    public async Task DisabledSettingStartsNothing()
    {
        using var h = new Harness { Enabled = false };

        Assert.Equal(PreviewState.Disabled, h.Coordinator.Select(h.Row())!.State);
        await Task.Delay(100);
        Assert.Equal(0, h.Fetches);
    }

    [Fact]
    public async Task RunningDownloadHasPriority()
    {
        using var h = new Harness();
        h.Coordinator.DownloadStarted();
        h.Coordinator.Select(h.Row());
        await Task.Delay(100);
        Assert.Equal(0, h.Fetches);

        h.Coordinator.DownloadFinished();
        await h.WaitFor(PreviewState.Ready);
        Assert.Equal(1, h.Fetches);
    }

    [Fact]
    public async Task DownloadCancelsUnrelatedOptionalWork()
    {
        using var h = new Harness { HoldFetch = true };
        h.Coordinator.Select(h.Row());
        await h.WaitForFetchStarted();

        h.Coordinator.DownloadStarted();
        await h.WaitUntil(() => !h.Coordinator.HasActiveAcquisition);

        Assert.True(h.LastFetchCancelled);
        Assert.False(h.Coordinator.HasSettledCandidate);
    }

    [Fact]
    public async Task HideAndRetireReleaseOwnedWork()
    {
        using var h = new Harness();
        var row = h.Row();
        h.Coordinator.Select(row);
        await h.WaitFor(PreviewState.Ready);

        h.Coordinator.SetVisible(false); // compact: settled package stays
        Assert.True(h.Coordinator.HasSettledCandidate);
        h.Coordinator.SetVisible(true);
        Assert.Equal(PreviewState.Ready, h.Coordinator.Select(row)!.State);

        h.Coordinator.Retire(); // explicit hide / new search
        Assert.False(h.Coordinator.HasSettledCandidate);
        h.Coordinator.Dispose();
        Assert.Null(h.Coordinator.Select(row));
        Assert.Equal(1, h.Fetches);
    }

    [Fact]
    public async Task HidingCancelsUnsettledWork()
    {
        using var h = new Harness { HoldFetch = true };
        h.Coordinator.Select(h.Row());
        await h.WaitForFetchStarted();

        h.Coordinator.SetVisible(false);
        await h.WaitUntil(() => !h.Coordinator.HasActiveAcquisition);

        Assert.True(h.LastFetchCancelled);
        Assert.False(h.Coordinator.HasSettledCandidate);
    }

    [Theory]
    [InlineData(26, 1)]
    [InlineData(100, 2)]
    public async Task RepeatedPreviewCyclesStayBounded(int cycles, int seed)
    {
        using var h = new Harness { Limits = PreviewLimits.Approved with { ChainsPerWindow = 1000, SendsPerWindow = 2000, BytesPerWindow = long.MaxValue / 2 } };
        var random = new Random(seed);
        var claimed = 0;
        var maxActive = 0;
        GC.Collect();
        var before = GC.GetTotalMemory(true);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < cycles; i++)
        {
            var row = h.Row();
            var final = row;
            h.Coordinator.Select(row);
            h.Coordinator.Select(row); // duplicate notification
            switch (random.Next(6))
            {
                case 0:
                    final = h.Row();
                    h.Coordinator.Select(final); // rapid change
                    break;
                case 1:
                    h.Coordinator.SetVisible(false);
                    h.Coordinator.SetVisible(true);
                    break;
                case 2:
                    h.Now += TimeSpan.FromMinutes(11); // expiry
                    break;
            }

            await h.WaitForAny(final);
            await h.WaitUntil(() => !h.Coordinator.HasActiveAcquisition, TimeSpan.FromSeconds(5));
            maxActive = Math.Max(maxActive, h.MaxConcurrentFetches);
            if (random.Next(3) == 0)
            {
                h.Coordinator.SetVisible(true);
                var claim = h.Coordinator.ClaimForDownloadAsync(Provider, row.Owner, row.Target);
                h.Coordinator.DownloadStarted();
                var package = await claim;
                h.Coordinator.DownloadFinished();
                if (package != null)
                {
                    Assert.True(package.VerifyRawIntegrity());
                    Assert.Equal(Raw, package.CopyRaw());
                    claimed++;
                }
            }

            if (random.Next(4) == 0)
            {
                h.Coordinator.Retire();
            }
        }

        await h.WaitUntil(() => !h.Coordinator.HasActiveAcquisition, TimeSpan.FromSeconds(5));
        h.Coordinator.Dispose();
        h.ClearUpdates(); // the harness log references every published package
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var after = GC.GetTotalMemory(true);
        output.WriteLine($"cycles={cycles} fetches={h.Fetches} claimed={claimed} sends={h.Policy.TotalSends} bytes={h.Policy.TotalBytes} " +
                         $"maxConcurrent={maxActive} managedBefore={before} managedAfter={after} ms={stopwatch.ElapsedMilliseconds}");

        Assert.Equal(1, maxActive);
        Assert.True(h.Fetches <= 2 * cycles);
        Assert.Equal(2L * h.Fetches, h.Policy.TotalSends);
        Assert.False(h.Coordinator.HasSettledCandidate);
        // One retained package is about 0.6 MB; after disposal nothing proportional to the cycle count may stay reachable.
        Assert.True(after - before < 8 * 1024 * 1024, $"managed growth {after - before} bytes");
    }

    private sealed class Harness : IDisposable
    {
        private readonly ConcurrentQueue<PreviewUpdate> _updates = new();
        public ConcurrentQueue<PreviewIdentity> Acquired { get; } = new();
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _fetchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CoursePreviewCoordinator? _coordinator;
        private PreviewPolicy? _policy;
        private int _fetches;
        private int _concurrent;
        private int _generation;

        public bool HoldFetch { get; set; }
        public bool Enabled { get; set; } = true;
        public FetchOutcome Outcome { get; set; } = FetchOutcome.Captured;
        public TimeSpan? ThrottleWithRetryAfter { get; set; }
        public PreviewLimits Limits { get; init; } = PreviewLimits.Approved;
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        public int Fetches => Volatile.Read(ref _fetches);
        public int MaxConcurrentFetches { get; private set; }
        public bool LastFetchCancelled { get; private set; }
        public IReadOnlyList<PreviewUpdate> Updates => _updates.ToList();

        public PreviewPolicy Policy => _policy ??= new PreviewPolicy(() => Now, Limits);

        public CoursePreviewCoordinator Coordinator => _coordinator ??= CreateCoordinator();

        private CoursePreviewCoordinator CreateCoordinator()
        {
            var coordinator = new CoursePreviewCoordinator(Policy, FetchAsync, () => Enabled, null,
                (delay, token) => Task.Delay(delay == CoursePreviewCoordinator.Debounce ? TimeSpan.FromMilliseconds(15) : Timeout.InfiniteTimeSpan, token));
            coordinator.Updated += update => _updates.Enqueue(update);
            coordinator.PackageAcquired += (identity, _) => Acquired.Enqueue(identity);
            return coordinator;
        }

        public PreviewIdentity Row() => new(Provider, new object(), Interlocked.Increment(ref _generation), FetcherTests.Target());

        public void ClearUpdates() => _updates.Clear();

        public void Release()
        {
            var release = _release;
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            release.TrySetResult();
        }

        public Task WaitForFetchStarted() => _fetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public async Task<PreviewUpdate> WaitFor(PreviewState state, int skip = 0)
        {
            PreviewUpdate? found = null;
            await WaitUntil(() => (found = _updates.Where(update => update.State == state).Skip(skip).FirstOrDefault()) != null);
            return found!;
        }

        public Task WaitForAny(PreviewIdentity row) =>
            WaitUntil(() => _updates.Any(update => update.Identity.Matches(row) && update.State != PreviewState.Waiting && update.State != PreviewState.Loading));

        public async Task WaitUntil(Func<bool> condition, TimeSpan? timeout = null)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException("Condition not reached.");
                }

                await Task.Delay(5);
            }
        }

        private async Task<FetchResult> FetchAsync(ArchiveTarget target, PreviewTraffic traffic, CancellationToken token)
        {
            Interlocked.Increment(ref _fetches);
            var concurrent = Interlocked.Increment(ref _concurrent);
            MaxConcurrentFetches = Math.Max(MaxConcurrentFetches, concurrent);
            try
            {
                traffic.Dispatch();
                _fetchStarted.TrySetResult();
                if (HoldFetch)
                {
                    var release = _release.Task;
                    var cancelled = Task.Delay(Timeout.Infinite, token);
                    if (await Task.WhenAny(release, cancelled) == cancelled)
                    {
                        LastFetchCancelled = true;
                        return new FetchResult(FetchOutcome.Cancelled);
                    }
                }

                if (Outcome == FetchOutcome.RateLimited)
                {
                    var hint = ThrottleWithRetryAfter is { } delay ? new System.Net.Http.Headers.RetryConditionHeaderValue(delay) : null;
                    traffic.Throttled(System.Net.HttpStatusCode.TooManyRequests, hint);
                    return new FetchResult(FetchOutcome.RateLimited);
                }

                if (Outcome != FetchOutcome.Captured)
                {
                    return new FetchResult(Outcome);
                }

                traffic.Dispatch();
                traffic.Read(Raw.Length);
                return new FetchResult(FetchOutcome.Captured, new ArchiveCapture(target, "20210622204953", DateTimeOffset.UnixEpoch, Raw));
            }
            finally
            {
                Interlocked.Decrement(ref _concurrent);
            }
        }

        public void Dispose() => _coordinator?.Dispose();
    }
}
