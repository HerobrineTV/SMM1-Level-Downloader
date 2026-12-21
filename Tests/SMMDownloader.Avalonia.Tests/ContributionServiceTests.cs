using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services.Contribution;
using SMMDownloader.Avalonia.Services.Thumbnails;
using Xunit;

namespace SMMDownloader.Avalonia.Tests;

public sealed class ContributionServiceTests : IDisposable
{
    private const string Url = "https://d2sno3mhmk1ekx.cloudfront.net/10.WUP_AMAJ_datastore/ds/1/data/00001008512-00001";
    private readonly string _mirrorDir = Path.Combine(Path.GetTempPath(), "contrib-test-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private Action? _onDelay;

    public ContributionServiceTests()
    {
        ContributionIdentity.MirrorPath = Path.Combine(_mirrorDir, "contribution.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_mirrorDir))
        {
            Directory.Delete(_mirrorDir, true);
        }
    }

    private sealed class FakeApi : IContributionApi
    {
        public readonly List<string> Calls = new();
        public readonly Queue<ContributionResult<LeaseResponse>> Leases = new();
        public ContributionResult<string> UploadResult = new(ContributionCallStatus.Ok, "stored");
        public ContributionResult<(string, string)> RegisterResult = new(ContributionCallStatus.Ok, ("11111111-2222-3333-4444-555555555555", "tok"));
        public byte[]? Uploaded;

        public Task<ContributionResult<(string InstanceId, string Token)>> RegisterAsync(string machineHash, string? instanceId, string? token, CancellationToken ct)
        {
            Calls.Add("register");
            return Task.FromResult(RegisterResult);
        }

        public Task<ContributionResult<LeaseResponse>> LeaseAsync(string instanceId, string token, int count, CancellationToken ct)
        {
            Calls.Add("lease");
            return Task.FromResult(Leases.Count > 0 ? Leases.Dequeue() : new ContributionResult<LeaseResponse>(ContributionCallStatus.Ok, new LeaseResponse([], 60, null)));
        }

        public Task<ContributionResult<string>> UploadAsync(string instanceId, string token, string leaseId, byte[] packed, CancellationToken ct)
        {
            Calls.Add("upload");
            Uploaded = packed.ToArray();
            return Task.FromResult(UploadResult);
        }

        public Task<ContributionResult<string>> SubmitAsync(string instanceId, string token, long levelId, byte[] packed, CancellationToken ct)
        {
            Calls.Add("submit:" + levelId);
            Uploaded = packed.ToArray();
            return Task.FromResult(UploadResult);
        }

        public Task<ContributionResult<string>> ReportAsync(string instanceId, string token, string leaseId, string status, CancellationToken ct)
        {
            Calls.Add("report:" + status);
            return Task.FromResult(new ContributionResult<string>(ContributionCallStatus.Ok, "released"));
        }

        public Task<ContributionResult<ContributionStats>> StatsAsync(string instanceId, string token, CancellationToken ct)
        {
            Calls.Add("me");
            return Task.FromResult(new ContributionResult<ContributionStats>(ContributionCallStatus.Ok, new ContributionStats(7, 1, 0, 0, null)));
        }
    }

    private static ContributionResult<LeaseResponse> OneLease(string purpose = "fetch") =>
        new(ContributionCallStatus.Ok, new LeaseResponse(
            [new ContributionLease(1008512, "0123456789abcdef0123456789abcdef", purpose, Url, null)], null, null));

    private (ContributionService Service, FakeApi Api, ContributeSettings Settings, List<TimeSpan> Delays) Create(
        Func<ArchiveTarget, PreviewTraffic, CancellationToken, Task<FetchResult>> fetch,
        bool downloads = false,
        PreviewPolicy? policy = null,
        bool registered = true)
    {
        var settings = new ContributeSettings { Enabled = true };
        if (registered)
        {
            settings.InstanceId = "11111111-2222-3333-4444-555555555555";
            settings.Token = "tok";
        }

        var api = new FakeApi();
        var delays = new List<TimeSpan>();
        var service = new ContributionService(settings, () => { }, api, policy ?? new PreviewPolicy(() => _now), fetch, () => downloads,
            (span, _) =>
            {
                delays.Add(span);
                _now += span;
                _onDelay?.Invoke();
                return Task.CompletedTask;
            },
            () => _now,
            () => new string('a', 64));
        return (service, api, settings, delays);
    }

    private static Func<ArchiveTarget, PreviewTraffic, CancellationToken, Task<FetchResult>> Fetch(FetchOutcome outcome, byte[]? raw = null) =>
        (target, traffic, _) =>
        {
            traffic.Dispatch();
            traffic.Dispatch();
            if (outcome == FetchOutcome.RateLimited)
            {
                traffic.Throttled(System.Net.HttpStatusCode.TooManyRequests, null);
            }

            return Task.FromResult(outcome == FetchOutcome.Captured
                ? new FetchResult(outcome, new ArchiveCapture(target, "20160101000000", DateTimeOffset.UnixEpoch, raw ?? [1, 2, 3]))
                : new FetchResult(outcome));
        };

    [Fact]
    public async Task CapturedLevelIsUploadedAndDroppedFromMemory()
    {
        var raw = new byte[] { 9, 8, 7 };
        var (service, api, _, _) = Create(Fetch(FetchOutcome.Captured, raw));
        api.Leases.Enqueue(OneLease());

        var wait = await service.StepAsync(CancellationToken.None);

        Assert.Equal(ContributionService.MinInterval, wait);
        Assert.Equal(["me", "lease", "upload", "me"], api.Calls);
        Assert.Equal(new byte[] { 9, 8, 7 }, api.Uploaded);
        Assert.All(raw, b => Assert.Equal(0, b));
        Assert.Equal(1, service.Status.SessionStored);
        Assert.Equal(7, service.Status.Totals!.Accepted);
    }

    [Fact]
    public async Task MissingCaptureIsReportedAsNotArchived()
    {
        var (service, api, _, _) = Create(Fetch(FetchOutcome.Missing));
        api.Leases.Enqueue(OneLease());
        await service.StepAsync(CancellationToken.None);
        Assert.Equal(["me", "lease", "report:not_archived"], api.Calls);
    }

    [Fact]
    public async Task BrokenCaptureIsReportedAsFailedWithoutAPause()
    {
        var (service, api, settings, _) = Create(Fetch(FetchOutcome.BrokenCapture));
        api.Leases.Enqueue(OneLease());
        var wait = await service.StepAsync(CancellationToken.None);
        Assert.Equal(["me", "lease", "report:failed"], api.Calls);
        Assert.Equal(service.LevelInterval, wait);
        Assert.Null(settings.PausedUntil);
        Assert.Null(settings.RateCap);
    }

    [Fact]
    public async Task ThrottlingReportsAndBacksOffForLong()
    {
        var (service, api, _, _) = Create(Fetch(FetchOutcome.RateLimited));
        api.Leases.Enqueue(OneLease());
        var wait = await service.StepAsync(CancellationToken.None);
        Assert.Equal(["me", "lease", "report:throttled"], api.Calls);
        Assert.True(wait >= TimeSpan.FromMinutes(15));
        Assert.Equal(ContributionState.Paused, service.Status.State);

        api.Leases.Enqueue(OneLease());
        _now += wait!.Value;
        var second = await service.StepAsync(CancellationToken.None);
        Assert.True(second >= TimeSpan.FromMinutes(30), "backoff doubles");
    }

    [Fact]
    public async Task ALevelFinishingDuringAnotherWorkersPauseKeepsThePause()
    {
        ContributeSettings? shared = null;
        var (service, api, settings, _) = Create((target, traffic, ct) =>
        {
            // another worker hits a slow-down while this level is still being fetched
            shared!.PausedUntil = _now + TimeSpan.FromMinutes(15);
            shared.BackoffMinutes = 15;
            return Fetch(FetchOutcome.Captured)(target, traffic, ct);
        });
        shared = settings;
        api.Leases.Enqueue(OneLease());

        await service.StepAsync(CancellationToken.None);

        Assert.Contains("upload", api.Calls);
        Assert.Equal(_now + TimeSpan.FromMinutes(15), settings.PausedUntil);
        Assert.Equal(15, settings.BackoffMinutes);

        api.Leases.Enqueue(OneLease());
        var calls = api.Calls.Count;
        var wait = await service.StepAsync(CancellationToken.None);
        Assert.Equal(calls, api.Calls.Count); // no new lease while paused
        Assert.True(wait >= TimeSpan.FromMinutes(14));
    }

    [Fact]
    public async Task ASlowDownCapsThePaceForTwoHoursAtTheRateThatStillWorked()
    {
        var (service, api, settings, _) = Create(Fetch(FetchOutcome.RateLimited));
        settings.LevelsPerMinute = 30;
        Assert.Equal(30, service.EffectiveRate);
        api.Leases.Enqueue(OneLease());

        await service.StepAsync(CancellationToken.None);

        // nothing counted before the slow-down: half the pace
        Assert.Equal(15, settings.RateCap);
        Assert.Equal(15, service.EffectiveRate);
        Assert.Equal(TimeSpan.FromSeconds(4), service.LevelInterval);

        _now += ContributionService.RateCapDuration + TimeSpan.FromSeconds(1);
        Assert.Equal(30, service.EffectiveRate);
    }

    [Fact]
    public async Task NothingHappensWhileADownloadRuns()
    {
        var (service, api, _, _) = Create(Fetch(FetchOutcome.Captured), downloads: true);
        api.Leases.Enqueue(OneLease());
        await service.StepAsync(CancellationToken.None);
        Assert.Equal(["me"], api.Calls); // only the totals for the header, no lease
        Assert.Equal(ContributionState.Yielding, service.Status.State);
    }

    [Fact]
    public async Task ThumbnailsLeaveTheContributionsShareFree()
    {
        var policy = new PreviewPolicy(() => _now) { ContributionReserve = 3 };
        // thumbnails take what they can: 7 of the 10 chains of this minute, the other 3 stay for the contribution
        var previews = 0;
        while (policy.TryReserve(100 + previews, out _) is { } t)
        {
            t.Dispatch();
            policy.Complete(100 + previews, t, false);
            previews++;
        }

        Assert.Equal(7, previews);

        var fetched = false;
        var (service, api, _, delays) = Create((target, traffic, ct) =>
        {
            fetched = true;
            return Fetch(FetchOutcome.Captured)(target, traffic, ct);
        }, policy: policy);
        api.Leases.Enqueue(OneLease());

        await service.StepAsync(CancellationToken.None);

        Assert.True(fetched);
        Assert.Empty(delays); // no waiting behind the thumbnails
    }

    [Fact]
    public async Task DownloadedLevelsAreFetchedAgainAndSentBeforeNewLeases()
    {
        var (service, api, settings, _) = Create(Fetch(FetchOutcome.Captured));
        Assert.Equal(1, service.AddBackfill([(1008512, Url), (1008512, Url), (5, "https://example.com/x")]));
        api.Leases.Enqueue(OneLease());

        var wait = await service.StepAsync(CancellationToken.None);

        Assert.Contains("submit:1008512", api.Calls);
        Assert.DoesNotContain(api.Calls, c => c.StartsWith("lease", StringComparison.Ordinal));
        Assert.Empty(settings.Backfill);
        Assert.Equal(service.LevelInterval, wait);
    }

    [Fact]
    public void PaceFollowsTheSetting()
    {
        var (service, _, settings, _) = Create(Fetch(FetchOutcome.Captured));
        Assert.Equal(TimeSpan.FromSeconds(20), service.LevelInterval);
        settings.LevelsPerMinute = 30;
        Assert.Equal(TimeSpan.FromSeconds(2), service.LevelInterval);
        settings.LevelsPerMinute = 99;
        Assert.Equal(TimeSpan.FromSeconds(2), service.LevelInterval);
    }

    [Fact]
    public async Task RegistersOnceAndKeepsACopyOutsideTheDataFolder()
    {
        var (service, api, settings, _) = Create(Fetch(FetchOutcome.Captured), registered: false);
        await service.StepAsync(CancellationToken.None);
        Assert.Equal("register", api.Calls[0]);
        Assert.Equal("11111111-2222-3333-4444-555555555555", settings.InstanceId);
        Assert.True(File.Exists(ContributionIdentity.MirrorPath));

        var restored = new ContributeSettings();
        ContributionIdentity.Restore(restored);
        Assert.Equal(settings.InstanceId, restored.InstanceId);
        Assert.Equal(settings.Token, restored.Token);
    }

    [Fact]
    public async Task BannedInstanceStops()
    {
        var (service, api, _, _) = Create(Fetch(FetchOutcome.Captured), registered: false);
        api.RegisterResult = new ContributionResult<(string, string)>(ContributionCallStatus.Banned, Message: "test");
        Assert.Null(await service.StepAsync(CancellationToken.None));
        Assert.Equal(ContributionState.Banned, service.Status.State);
    }

    [Fact]
    public async Task NeverMoreThanThreeLevelsPerMinute()
    {
        var (service, api, _, delays) = Create(Fetch(FetchOutcome.Captured));
        for (var i = 0; i < 10; i++)
        {
            api.Leases.Enqueue(OneLease());
        }

        using var cts = new CancellationTokenSource();
        var start = _now;
        _onDelay = () =>
        {
            if (api.Calls.Count(c => c == "upload") >= 10)
            {
                cts.Cancel();
            }
        };
        await Task.Run(() => service.RunAsync(cts.Token)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(10, api.Calls.Count(c => c == "upload"));
        var minutes = (_now - start).TotalMinutes;
        Assert.True(10 / minutes <= 3.01, $"{10 / minutes:0.00} per minute");
    }

    [Fact]
    public async Task DownloadedLevelsGoFirstAndNeedNoArchiveRequest()
    {
        var fetched = false;
        var (service, api, _, _) = Create((t, tr, ct) =>
        {
            fetched = true;
            return Fetch(FetchOutcome.Captured)(t, tr, ct);
        }, downloads: true);
        var packed = new byte[] { 5, 6 };
        service.SubmitDownloaded(42, packed);
        service.SubmitDownloaded(42, new byte[] { 7 }); // same level only once

        var wait = await service.StepAsync(CancellationToken.None);

        Assert.Equal(ContributionService.SubmitInterval, wait);
        Assert.Equal(["me", "submit:42", "me"], api.Calls);
        Assert.False(fetched);
        Assert.All(packed, b => Assert.Equal(0, b));
        Assert.Equal(1, service.Status.SessionStored);

        await service.StepAsync(CancellationToken.None);
        Assert.Equal(["me", "submit:42", "me"], api.Calls); // nothing queued, download running: no lease
    }

    [Fact]
    public async Task ContributedCountIsLoadedAtStartAndKeptInTheSettings()
    {
        var (service, api, settings, _) = Create(Fetch(FetchOutcome.Captured), downloads: true);
        ContributionStatus? shown = null;
        service.StatusChanged += status => shown = status;

        await service.StepAsync(CancellationToken.None);

        Assert.Equal(7, shown!.Totals!.Accepted);
        Assert.Equal(7, settings.ContributedLevels);
        Assert.Equal(1, settings.VerifiedLevels);

        await service.StepAsync(CancellationToken.None);
        Assert.Single(api.Calls, c => c == "me"); // asked once per start, then after each stored level
    }

    [Fact]
    public void MachineHashIsStableAndHex()
    {
        var a = ContributionIdentity.MachineHash();
        var b = ContributionIdentity.MachineHash();
        Assert.Equal(a, b);
        Assert.Matches("^[0-9a-f]{64}$", a);
    }
}
