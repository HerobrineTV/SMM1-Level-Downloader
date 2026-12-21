using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Services.Contribution;

public enum ContributionState
{
    Off,
    Starting,
    Working,
    /// <summary>A download runs or the shared archive budget is used by previews.</summary>
    Yielding,
    /// <summary>The Wayback Machine asked to slow down (429/503), or the server paused handing out levels.</summary>
    Paused,
    /// <summary>The server has nothing to hand out right now.</summary>
    Idle,
    NotOffered,
    Banned,
    Error
}

public sealed record ContributionStatus(ContributionState State, int SessionStored, int SessionChecked, ContributionStats? Totals, DateTimeOffset? Until, string? Detail);

/// <summary>
/// Background loop of the opt-in contribution: lease one level the database lacks, fetch it from the
/// Wayback Machine through the same budget as the thumbnail previews (and the same transport rules),
/// upload the packed file and forget it. At most 3 levels per minute, never while a download runs,
/// and only in the part of the shared budget the previews leave free. The course file only ever lives
/// in memory; nothing is written to disk.
/// </summary>
public sealed class ContributionService : IDisposable
{
    /// <summary>The default pace: 3 archive levels per minute (each one costs an archive chain).</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(20);

    /// <summary>The user's pace for archive levels (1 to 30 per minute; the shared archive budget caps it further).</summary>
    public TimeSpan LevelInterval => TimeSpan.FromSeconds(60.0 / EffectiveRate);

    /// <summary>
    /// Courses the user downloaded anyway need no archive request: up to 30 per minute
    /// (the server's upload limit per installation).
    /// </summary>
    public static readonly TimeSpan SubmitInterval = TimeSpan.FromSeconds(2);

    /// <summary>Thumbnails come last: the contribution leaves no headroom for them and keeps its share reserved.</summary>
    public const int PreviewHeadroom = 0;

    private static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);

    private readonly ContributeSettings _settings;
    private readonly Action _saveSettings;
    private readonly IContributionApi _api;
    private readonly PreviewPolicy _policy;
    private readonly Func<ArchiveTarget, PreviewTraffic, CancellationToken, Task<FetchResult>> _fetch;
    private readonly Func<bool> _downloadsRunning;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string> _machineHash;
    private readonly object _gate = new();
    private readonly Queue<(long LevelId, byte[] Packed)> _downloads = new();
    private const int MaxQueuedDownloads = 50;
    private CancellationTokenSource? _runCts;
    private Task? _loop;
    private TimeSpan _backoff = FirstBackoff;
    private int _sessionStored;
    private int _sessionChecked;
    private ContributionStats? _totals;
    private bool _totalsRequested;
    // per worker: set when its step only sent a download (no archive request)
    private readonly AsyncLocal<System.Runtime.CompilerServices.StrongBox<bool>?> _stepWasSubmit = new();
    private readonly HashSet<long> _backfillBusy = [];

    /// <summary>Levels worked on at once: the archive often needs 5 to 15 s per level, so one at a time stays far below the pace.</summary>
    public int Workers => Math.Clamp((int)Math.Ceiling(EffectiveRate / 6.0), 1, PreviewPolicy.MaxInFlight);

    private bool LastStepWasSubmit
    {
        set { if (_stepWasSubmit.Value is { } box) box.Value = value; }
    }
    private IDisposable? _backfillQueued;

    public ContributionService(
        ContributeSettings settings,
        Action saveSettings,
        IContributionApi api,
        PreviewPolicy policy,
        Func<ArchiveTarget, PreviewTraffic, CancellationToken, Task<FetchResult>> fetch,
        Func<bool> downloadsRunning,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTimeOffset>? clock = null,
        Func<string>? machineHash = null)
    {
        _settings = settings;
        _saveSettings = saveSettings;
        _api = api;
        _policy = policy;
        _fetch = fetch;
        _downloadsRunning = downloadsRunning;
        _delay = delay ?? Task.Delay;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _machineHash = machineHash ?? ContributionIdentity.MachineHash;
        if (settings.BackoffMinutes > 0)
        {
            var saved = TimeSpan.FromMinutes(settings.BackoffMinutes);
            _backoff = saved < FirstBackoff ? FirstBackoff : saved > MaxBackoff ? MaxBackoff : saved;
        }

        Status = new ContributionStatus(ContributionState.Off, 0, 0, null, null, null);
    }

    public ContributionStatus Status { get; private set; }

    /// <summary>Raised on a worker thread whenever <see cref="Status"/> changes.</summary>
    public event Action<ContributionStatus>? StatusChanged;

    /// <summary>Starts or stops the loop to match <see cref="ContributeSettings.Enabled"/>.</summary>
    public void Apply()
    {
        // the contribution's share of the archive budget, ahead of thumbnails
        _policy.ContributionReserve = _settings.Enabled ? EffectiveRate : 0;
        lock (_gate)
        {
            if (_settings.Enabled && _loop == null)
            {
                _runCts = new CancellationTokenSource();
                var token = _runCts.Token;
                _loop = Task.Run(() => RunAsync(token));
            }
            else if (!_settings.Enabled && _loop != null)
            {
                _runCts?.Cancel();
                _runCts = null;
                _loop = null;
                Set(ContributionState.Off);
            }
        }
    }

    /// <summary>
    /// A level the user downloaded anyway and the database lacks: sent along before any new level is fetched, up to 30 per minute,
    /// before any new level is fetched (it needs no archive request). Kept in memory only; when the app
    /// closes first or the queue is full, it is simply not sent.
    /// </summary>
    /// <summary>Downloaded levels still waiting to be fetched again and sent.</summary>
    public int BackfillRemaining
    {
        get { lock (_settings.Backfill) { return _settings.Backfill.Count; } }
    }

    /// <summary>
    /// Queues downloaded levels (whose original file is no longer on disk) to be fetched from the archive again
    /// at the user's pace and sent. Returns how many were new.
    /// </summary>
    public int AddBackfill(IEnumerable<(long LevelId, string Url)> levels)
    {
        var added = 0;
        lock (_settings.Backfill)
        {
            var known = _settings.Backfill.Select(b => b.LevelId).ToHashSet();
            foreach (var (id, url) in levels)
            {
                if (ArchiveTarget.TryCreate(id, url) != null && known.Add(id))
                {
                    _settings.Backfill.Add(new BackfillLevel { LevelId = id, Url = url });
                    added++;
                }
            }
        }

        if (added > 0)
        {
            _saveSettings();
            AppLog.Info($"{added} downloaded levels queued for the database ({BackfillRemaining} waiting).", AppLog.ApiServerSource);
        }

        return added;
    }

    public void SubmitDownloaded(long levelId, byte[] packed)
    {
        if (!_settings.Enabled || levelId <= 0 || packed.Length == 0)
        {
            return;
        }

        lock (_downloads)
        {
            if (_downloads.Count < MaxQueuedDownloads && _downloads.All(d => d.LevelId != levelId))
            {
                _downloads.Enqueue((levelId, packed));
                AppLog.Info($"Level {levelId}: downloaded course queued for the database ({_downloads.Count} waiting).", AppLog.ApiServerSource);
            }
            else if (_downloads.Count >= MaxQueuedDownloads)
            {
                AppLog.Info($"Level {levelId}: not sent, {MaxQueuedDownloads} downloads are already waiting.", AppLog.ApiServerSource);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _runCts?.Cancel();
            _runCts = null;
            _loop = null;
        }
    }

    /// <summary>Runs until cancelled. Public for tests; the app uses <see cref="Apply"/>.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        Set(ContributionState.Starting);
        try
        {
            // a pause and the 3 per minute from before a restart still hold
            var resumeAt = _settings.PausedUntil is { } paused && paused > _clock() ? paused : DateTimeOffset.MinValue;
            if (_settings.LastStepAt is { } lastStep && lastStep + LevelInterval > resumeAt)
            {
                resumeAt = lastStep + LevelInterval;
            }

            if (resumeAt > _clock())
            {
                if (_settings.PausedUntil is { } until && until > _clock())
                {
                    AppLog.Info($"Contribution stays paused until {until.ToLocalTime():HH:mm} (the Wayback Machine asked to slow down).", "Contribute");
                    Set(ContributionState.Paused, until);
                }

                // at most 6 h (MaxBackoff), even if the clock jumped
                var first = resumeAt - _clock();
                await _delay(first > MaxBackoff ? MaxBackoff : first, ct).ConfigureAwait(false);
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var workers = Enumerable.Range(0, PreviewPolicy.MaxInFlight).Select(i => WorkerAsync(i, stop)).ToList();
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AppLog.Error($"Contribution stopped: {ex.Message}", ex, "Contribute");
            Set(ContributionState.Error, detail: ex.Message);
        }
        finally
        {
            // never keep a place in the archive queue once stopped
            _backfillQueued?.Dispose();
            _backfillQueued = null;
        }
    }

    /// <summary>
    /// One of up to <see cref="PreviewPolicy.MaxInFlight"/> workers; only the first <see cref="Workers"/> work.
    /// Each paces its archive levels at <see cref="Workers"/> × <see cref="LevelInterval"/>, so together they keep
    /// the user's levels per minute (and the shared archive limit holds on top).
    /// </summary>
    private async Task WorkerAsync(int index, CancellationTokenSource stop)
    {
        var ct = stop.Token;
        if (index > 0)
        {
            await _delay(TimeSpan.FromSeconds(index * 2), ct).ConfigureAwait(false); // spread the start
        }

        var last = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            if (index >= Workers)
            {
                await _delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                continue;
            }

            var flag = new System.Runtime.CompilerServices.StrongBox<bool>();
            _stepWasSubmit.Value = flag;
            var wait = await StepAsync(ct).ConfigureAwait(false);
            if (wait == null)
            {
                stop.Cancel(); // banned: all workers stop
                return;
            }

            if (flag.Value)
            {
                // a sent download costs no archive request; the pace only counts archive levels
                await _delay(wait.Value > SubmitInterval ? wait.Value : SubmitInterval, ct).ConfigureAwait(false);
                continue;
            }

            NoteArchiveStep();
            var now = _clock();
            var next = last + LevelInterval * Workers;
            last = now;
            _settings.LastStepAt = now;
            _saveSettings();
            var pause = wait.Value > next - now ? wait.Value : next - now;
            if (pause > TimeSpan.Zero)
            {
                await _delay(pause, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>How long a slow-down caps the pace at the rate that still worked.</summary>
    public static readonly TimeSpan RateCapDuration = TimeSpan.FromHours(2);

    // when archive levels started, for the rate at the moment the archive slows us down
    private readonly Queue<DateTimeOffset> _archiveSteps = new();

    /// <summary>The user's levels per minute, or less for 2 h after the archive slowed us down.</summary>
    public int EffectiveRate
    {
        get
        {
            var chosen = Math.Clamp(_settings.LevelsPerMinute, 1, 30);
            return _settings.RateCap is { } cap && _settings.RateCapUntil is { } until && until > _clock()
                ? Math.Clamp(cap, 1, chosen)
                : chosen;
        }
    }

    private void NoteArchiveStep()
    {
        lock (_archiveSteps)
        {
            var now = _clock();
            _archiveSteps.Enqueue(now);
            while (_archiveSteps.Count > 0 && now - _archiveSteps.Peek() > TimeSpan.FromMinutes(1))
            {
                _archiveSteps.Dequeue();
            }
        }
    }

    /// <summary>The archive said 429/503: pause (doubling) and cap the pace for 2 h just below the rate that hit the limit.</summary>
    private TimeSpan Throttled()
    {
        int recent;
        lock (_archiveSteps)
        {
            var now = _clock();
            recent = _archiveSteps.Count(t => now - t <= TimeSpan.FromMinutes(1));
        }

        // this level is not counted yet, so the levels of the last minute are one below the rate that hit the limit
        // right after a start nothing is counted yet: then half the current pace
        var cap = recent > 0 ? Math.Clamp(recent, 1, 30) : Math.Max(1, EffectiveRate / 2);
        if (_settings.RateCap is { } old && _settings.RateCapUntil is { } oldUntil && oldUntil > _clock())
        {
            cap = Math.Min(cap, old);
        }

        _settings.RateCap = cap;
        _settings.RateCapUntil = _clock() + RateCapDuration;
        _policy.ContributionReserve = _settings.Enabled ? EffectiveRate : 0;

        var pause = _backoff;
        _backoff = _backoff * 2 > MaxBackoff ? MaxBackoff : _backoff * 2;
        _settings.PausedUntil = _clock() + pause;
        _settings.BackoffMinutes = (int)_backoff.TotalMinutes;
        _saveSettings();
        AppLog.Warning($"The Wayback Machine asked to slow down; contribution pauses for {pause.TotalMinutes:0} minutes, then runs at most {EffectiveRate} levels per minute until {_settings.RateCapUntil.Value.ToLocalTime():HH:mm}.", "Contribute");
        Set(ContributionState.Paused, _clock() + pause);
        return pause;
    }

    /// <summary>One level (or one reason to wait). Returns how long to wait, or null to stop for good.</summary>
    internal async Task<TimeSpan?> StepAsync(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_settings.InstanceId) || string.IsNullOrEmpty(_settings.Token))
        {
            var wait = await RegisterAsync(ct).ConfigureAwait(false);
            if (wait != TimeSpan.Zero)
            {
                return wait;
            }
        }

        if (!_totalsRequested)
        {
            // show the numbers right away, not only after the next upload
            _totalsRequested = true;
            await RefreshTotalsAsync(ct).ConfigureAwait(false);
            Set(Status.State, Status.Until, Status.Detail);
        }

        (long LevelId, byte[] Packed) download = default;
        lock (_downloads)
        {
            if (_downloads.Count > 0)
            {
                download = _downloads.Dequeue();
            }
        }

        if (download.Packed != null)
        {
            return await SubmitAsync(download.LevelId, download.Packed, ct).ConfigureAwait(false);
        }

        if (_downloadsRunning())
        {
            Set(ContributionState.Yielding);
            return TimeSpan.FromSeconds(15);
        }

        // a pause after the archive asked to slow down holds for every worker
        if (_settings.PausedUntil is { } pausedUntil && pausedUntil > _clock())
        {
            Set(ContributionState.Paused, pausedUntil);
            return pausedUntil - _clock();
        }

        BackfillLevel? backfill;
        lock (_settings.Backfill)
        {
            backfill = _settings.Backfill.FirstOrDefault(b => !_backfillBusy.Contains(b.LevelId));
            if (backfill != null) _backfillBusy.Add(backfill.LevelId);
        }

        if (backfill != null)
        {
            try
            {
                return await BackfillAsync(backfill, ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_settings.Backfill) _backfillBusy.Remove(backfill.LevelId);
            }
        }

        var lease = await _api.LeaseAsync(_settings.InstanceId, _settings.Token, 1, ct).ConfigureAwait(false);
        if (lease.Status != ContributionCallStatus.Ok)
        {
            AppLog.Info($"Lease: {lease.Status}{(string.IsNullOrEmpty(lease.Message) ? "" : ": " + lease.Message)}{(lease.RetryAfter is { } ra ? $", wait {ra.TotalSeconds:0} s" : "")}", AppLog.ApiServerSource);
            return await HandleCallProblemAsync(lease.Status, lease.Message, lease.RetryAfter, ct).ConfigureAwait(false);
        }

        var leased = lease.Value!.Leases?.FirstOrDefault();
        if (leased == null)
        {
            if (lease.Value.PausedUntil is { } until && until > _clock())
            {
                Set(ContributionState.Paused, until);
                return until - _clock();
            }

            Set(ContributionState.Idle);
            var idle = TimeSpan.FromSeconds(Math.Clamp(lease.Value.RetryAfterSec ?? 60, 20, 3600));
            AppLog.Info($"Lease: no level handed out (open leases or nothing left), wait {idle.TotalSeconds:0} s", AppLog.ApiServerSource);
            return idle;
        }

        return await ProcessAsync(leased, ct).ConfigureAwait(false);
    }

    private async Task<TimeSpan?> ProcessAsync(ContributionLease lease, CancellationToken ct)
    {
        var target = ArchiveTarget.TryCreate(lease.LevelId, lease.Url);
        if (target == null)
        {
            await ReportAsync(lease, "failed", ct).ConfigureAwait(false);
            return LevelInterval;
        }

        // Wait for a slot in the shared budget, but give the level back well before its lease ends.
        var giveUp = (lease.ExpiresAt ?? _clock().AddMinutes(10)) - TimeSpan.FromMinutes(2);
        PreviewTraffic? traffic;
        // in the queue behind own downloads, ahead of thumbnails
        using var queued = _policy.Queue(ArchivePriority.Automatic);
        while ((traffic = _policy.TryReserve(lease.LevelId, out var reason, PreviewHeadroom, ArchiveUse.Contribution)) == null)
        {
            if (reason == PreviewSuppression.RecentlyFailed)
            {
                // a thumbnail just failed on this level: give it back at once instead of waiting for it
                await ReportAsync(lease, "failed", ct).ConfigureAwait(false);
                return LevelInterval;
            }

            if (_downloadsRunning() || _clock() >= giveUp)
            {
                await ReportAsync(lease, "failed", ct).ConfigureAwait(false);
                Set(ContributionState.Yielding);
                return TimeSpan.FromSeconds(30);
            }

            Set(reason == PreviewSuppression.RateLimited ? ContributionState.Paused : ContributionState.Yielding,
                reason == PreviewSuppression.RateLimited ? _policy.CooldownUntil : null);
            var until = reason == PreviewSuppression.Busy ? _clock().AddSeconds(2) : _policy.NextAdmission();
            var pause = until - _clock();
            await _delay(pause < TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(2) : pause > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : pause, ct).ConfigureAwait(false);
        }

        Set(ContributionState.Working);
        FetchResult result;
        try
        {
            result = await _fetch(target, traffic, ct).ConfigureAwait(false);
        }
        finally
        {
            // a missing capture is not asked for again for a while, like a missing preview
            _policy.Complete(lease.LevelId, traffic, suppressCourse: false);
        }

        switch (result.Outcome)
        {
            case FetchOutcome.Captured:
            {
                var raw = result.Capture!.Raw;
                var upload = await _api.UploadAsync(_settings.InstanceId, _settings.Token, lease.LeaseId, raw, ct).ConfigureAwait(false);
                LogAnswer(lease.LevelId, $"archived course uploaded ({raw.Length / 1024} KB{(lease.Purpose == "verify" ? ", check" : "")})", upload.Status, upload.Value, upload.Message);
                // The file was only held in memory for the upload; drop it right away.
                Array.Clear(raw);
                // a level that was already running when another worker hit a slow-down must not lift that pause
                var pauseRunning = _settings.PausedUntil is { } p && p > _clock();
                if (!pauseRunning)
                {
                    _backoff = FirstBackoff;
                }

                if (!pauseRunning && (_settings.BackoffMinutes != 0 || _settings.PausedUntil != null))
                {
                    _settings.BackoffMinutes = 0;
                    _settings.PausedUntil = null;
                    _saveSettings();
                }
                switch (upload.Status)
                {
                    case ContributionCallStatus.Ok:
                        if (lease.Purpose == "verify")
                        {
                            _sessionChecked++;
                        }
                        else if (upload.Value == "stored")
                        {
                            _sessionStored++;
                        }

                        await RefreshTotalsAsync(ct).ConfigureAwait(false);
                        Set(ContributionState.Working);
                        return LevelInterval;
                    case ContributionCallStatus.Rejected:
                        AppLog.Warning($"Level {lease.LevelId}: the server did not accept the archived file ({upload.Message}).", "Contribute");
                        return LevelInterval;
                    case ContributionCallStatus.LeaseGone:
                        return LevelInterval;
                    default:
                        return await HandleCallProblemAsync(upload.Status, upload.Message, upload.RetryAfter, ct).ConfigureAwait(false);
                }
            }
            case FetchOutcome.Missing:
                await ReportAsync(lease, "not_archived", ct).ConfigureAwait(false);
                return LevelInterval;
            case FetchOutcome.RateLimited:
            {
                await ReportAsync(lease, "throttled", ct).ConfigureAwait(false);
                return Throttled();
            }
            case FetchOutcome.Cancelled:
                await ReportAsync(lease, "failed", CancellationToken.None).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return LevelInterval;
            case FetchOutcome.BrokenCapture:
                AppLog.Info($"Level {lease.LevelId}: the archived copy is broken (the lookup works, the file does not); skipped.", "Contribute");
                await ReportAsync(lease, "failed", ct).ConfigureAwait(false);
                return LevelInterval;
            default:
                AppLog.Info($"Level {lease.LevelId}: archive fetch failed ({result.Outcome}), given back.", "Contribute");
                await ReportAsync(lease, "failed", ct).ConfigureAwait(false);
                Set(ContributionState.Error, detail: $"archive: {result.Outcome}");
                return LevelInterval;
        }
    }

    private void FinishBackfill(BackfillLevel item, bool retry)
    {
        lock (_settings.Backfill)
        {
            _settings.Backfill.Remove(item);
            if (retry && ++item.Tries < 3)
            {
                _settings.Backfill.Add(item); // later, behind the others
            }
        }

        _saveSettings();
    }

    /// <summary>One downloaded level: fetched from the archive again (counts like an archive level) and sent.</summary>
    private async Task<TimeSpan?> BackfillAsync(BackfillLevel item, CancellationToken ct)
    {
        var target = ArchiveTarget.TryCreate(item.LevelId, item.Url);
        if (target == null)
        {
            FinishBackfill(item, retry: false);
            return TimeSpan.FromSeconds(1);
        }

        var traffic = _policy.TryReserve(item.LevelId, out var reason, PreviewHeadroom, ArchiveUse.Contribution);
        if (traffic == null)
        {
            // keep the place in the queue (ahead of thumbnails) until the next try
            _backfillQueued ??= _policy.Queue(ArchivePriority.Automatic);
            Set(reason == PreviewSuppression.RateLimited ? ContributionState.Paused : ContributionState.Yielding,
                reason == PreviewSuppression.RateLimited ? _policy.CooldownUntil : null);
            var until = reason == PreviewSuppression.Busy ? _clock().AddSeconds(2) : _policy.NextAdmission();
            var pause = until - _clock();
            return pause < TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(2) : pause > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : pause;
        }

        _backfillQueued?.Dispose();
        _backfillQueued = null;
        Set(ContributionState.Working);
        FetchResult result;
        try
        {
            result = await _fetch(target, traffic, ct).ConfigureAwait(false);
        }
        finally
        {
            _policy.Complete(item.LevelId, traffic, suppressCourse: false);
        }

        switch (result.Outcome)
        {
            case FetchOutcome.Captured:
            {
                FinishBackfill(item, retry: false);
                var wait = await SubmitAsync(item.LevelId, result.Capture!.Raw, ct).ConfigureAwait(false);
                LastStepWasSubmit = false; // it cost an archive chain: the user's pace applies
                return wait is { } w && w > LevelInterval ? w : LevelInterval;
            }
            case FetchOutcome.Missing:
                AppLog.Info($"Level {item.LevelId}: no archived copy, skipped.", AppLog.ApiServerSource);
                FinishBackfill(item, retry: false);
                return LevelInterval;
            case FetchOutcome.RateLimited:
            {
                return Throttled();
            }
            case FetchOutcome.Cancelled:
                ct.ThrowIfCancellationRequested();
                return LevelInterval;
            default:
                AppLog.Info($"Level {item.LevelId}: archive fetch failed ({result.Outcome}), tried again later.", AppLog.ApiServerSource);
                FinishBackfill(item, retry: true);
                return LevelInterval;
        }
    }

    private async Task<TimeSpan?> SubmitAsync(long levelId, byte[] packed, CancellationToken ct)
    {
        LastStepWasSubmit = true;
        var size = packed.Length;
        var result = await _api.SubmitAsync(_settings.InstanceId, _settings.Token, levelId, packed, ct).ConfigureAwait(false);
        LogAnswer(levelId, $"downloaded course sent ({size / 1024} KB)", result.Status, result.Value, result.Message);
        switch (result.Status)
        {
            case ContributionCallStatus.Ok:
                Array.Clear(packed);
                if (result.Value == "stored")
                {
                    _sessionStored++;
                    await RefreshTotalsAsync(ct).ConfigureAwait(false);
                }

                Set(ContributionState.Working);
                return SubmitInterval;
            case ContributionCallStatus.TooFast:
                lock (_downloads)
                {
                    // try again in the next free slot, in front of the others
                    var rest = _downloads.ToList();
                    _downloads.Clear();
                    _downloads.Enqueue((levelId, packed));
                    foreach (var item in rest)
                    {
                        _downloads.Enqueue(item);
                    }
                }

                // as long as the server asks, but never more often than every 10 s
                var retry = result.RetryAfter ?? TimeSpan.FromMinutes(1);
                return retry < TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : retry;
            case ContributionCallStatus.Rejected:
                Array.Clear(packed);
                AppLog.Warning($"Level {levelId}: the server did not accept the downloaded file ({result.Message}).", "Contribute");
                return SubmitInterval;
            default:
                Array.Clear(packed);
                return HandleCallProblem(result.Status, result.Message, result.RetryAfter);
        }
    }

    /// <summary>The server's answer to an upload, a sent download or a report, in the log's "API Server" category.</summary>
    private static void LogAnswer(long levelId, string what, ContributionCallStatus status, string? value, string? message)
    {
        var answer = status == ContributionCallStatus.Ok
            ? $"OK, {(string.IsNullOrEmpty(value) ? "no status" : value)}"
            : $"{status}{(string.IsNullOrEmpty(message) ? "" : ": " + message)}";
        var line = $"Level {levelId}: {what} → {answer}";
        if (status is ContributionCallStatus.Ok or ContributionCallStatus.LeaseGone)
        {
            AppLog.Info(line, AppLog.ApiServerSource);
        }
        else
        {
            AppLog.Warning(line, AppLog.ApiServerSource);
        }
    }

    private async Task ReportAsync(ContributionLease lease, string status, CancellationToken ct)
    {
        var r = await _api.ReportAsync(_settings.InstanceId, _settings.Token, lease.LeaseId, status, ct).ConfigureAwait(false);
        LogAnswer(lease.LevelId, $"report '{status}'", r.Status, r.Value, r.Message);
        if (r.Status is not (ContributionCallStatus.Ok or ContributionCallStatus.LeaseGone))
        {
            AppLog.Info($"Level {lease.LevelId}: report '{status}' not delivered ({r.Status}); the server frees it after the lease time.", "Contribute");
        }
    }

    private async Task<TimeSpan?> RegisterAsync(CancellationToken ct)
    {
        ContributionIdentity.Restore(_settings);
        var result = await _api.RegisterAsync(_machineHash(), _settings.InstanceId, _settings.Token, ct).ConfigureAwait(false);
        if (result.Status != ContributionCallStatus.Ok)
        {
            return await HandleCallProblemAsync(result.Status, result.Message, result.RetryAfter, ct).ConfigureAwait(false);
        }

        (_settings.InstanceId, _settings.Token) = result.Value;
        _saveSettings();
        ContributionIdentity.Save(_settings);
        return TimeSpan.Zero;
    }

    private Task<TimeSpan?> HandleCallProblemAsync(ContributionCallStatus status, string? message, TimeSpan? retryAfter, CancellationToken ct) =>
        Task.FromResult(HandleCallProblem(status, message, retryAfter));

    private TimeSpan? HandleCallProblem(ContributionCallStatus status, string? message, TimeSpan? retryAfter)
    {
        switch (status)
        {
            case ContributionCallStatus.Unauthorized:
                // token unknown (e.g. server data reset): register again, the machine keeps its instance
                _settings.Token = "";
                return TimeSpan.FromSeconds(5);
            case ContributionCallStatus.Banned:
                AppLog.Warning($"The server blocked contributions from this installation: {message}", "Contribute");
                Set(ContributionState.Banned, detail: message);
                return null;
            case ContributionCallStatus.TooFast:
                Set(ContributionState.Yielding);
                return retryAfter ?? TimeSpan.FromMinutes(1);
            case ContributionCallStatus.NotOffered:
                Set(ContributionState.NotOffered);
                return TimeSpan.FromMinutes(30);
            default:
                Set(ContributionState.Error, detail: message);
                return TimeSpan.FromMinutes(5);
        }
    }

    private async Task RefreshTotalsAsync(CancellationToken ct)
    {
        var stats = await _api.StatsAsync(_settings.InstanceId, _settings.Token, ct).ConfigureAwait(false);
        if (stats.Status == ContributionCallStatus.Ok)
        {
            _totals = stats.Value;
            if (_settings.ContributedLevels != _totals!.Accepted || _settings.VerifiedLevels != _totals.Verified)
            {
                _settings.ContributedLevels = _totals.Accepted;
                _settings.VerifiedLevels = _totals.Verified;
                _saveSettings();
            }
        }
    }

    private void Set(ContributionState state, DateTimeOffset? until = null, string? detail = null)
    {
        var status = new ContributionStatus(state, _sessionStored, _sessionChecked, _totals, until, detail);
        if (status == Status)
        {
            return;
        }

        Status = status;
        StatusChanged?.Invoke(status);
    }
}
