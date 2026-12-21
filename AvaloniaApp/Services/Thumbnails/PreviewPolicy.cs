using System.Net;
using System.Text.Json;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>
/// Admission and charging for optional preview traffic only. Explicit downloads never reserve or
/// consume this budget. Approved by the provider owner on 2026-12-15: automatic previews, at most
/// 10 acquisition chains per minute (one locator + one replay each).
/// Explicit downloads do not wait for this budget, but their requests are charged to it
/// (<see cref="Charge"/>), so background traffic backs off while the user downloads, and a
/// 429/503 from any request pauses everything. With a state file the window, the pause and the
/// recently failed courses survive a restart, so restarting the app never resets the limits.
/// </summary>
public sealed class PreviewPolicy
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Queue<(DateTimeOffset End, int Sends, long Bytes, int Chains, bool Contribution)> _usage = new();
    private int _windowContributionChains;
    private readonly string? _statePath;
    private readonly Dictionary<long, DateTimeOffset> _negative = new();
    private readonly object _gate = new();
    private DateTimeOffset _cooldownUntil;
    // chains reserved and running, not charged yet; a few may run at once so slow archive answers do not stall everything
    private int _inFlight;
    public const int MaxInFlight = 4;
    private int _windowSends;
    private long _windowBytes;
    private int _windowChains;

    public PreviewPolicy(Func<DateTimeOffset>? clock = null, PreviewLimits? limits = null, string? statePath = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Limits = limits ?? PreviewLimits.Approved;
        _statePath = statePath;
        Load();
    }

    public PreviewLimits Limits { get; }

    /// <summary>
    /// Chains per window kept for the opt-in contribution (its levels per minute, at most the window's chains).
    /// Thumbnails come last: they only use what the contribution leaves free. 0 while it is off.
    /// </summary>
    public int ContributionReserve
    {
        get { lock (_gate) { return _contributionReserve; } }
        set { lock (_gate) { _contributionReserve = Math.Clamp(value, 0, Limits.MaxChainsPerWindow); } }
    }

    private int _contributionReserve;

    // Requests waiting for an archive slot, per priority (0 own downloads, 1 automatic, 2 thumbnails).
    private readonly int[] _waiting = new int[3];

    /// <summary>
    /// Marks a request as waiting for a slot until disposed. While one waits, nothing of a lower priority starts:
    /// own downloads first, then automatic work (contribution, uploads of downloads, local server), thumbnails last.
    /// </summary>
    public IDisposable Queue(ArchivePriority priority)
    {
        lock (_gate) { _waiting[(int)priority]++; }
        return new Waiter(this, priority);
    }

    private sealed class Waiter(PreviewPolicy policy, ArchivePriority priority) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                lock (policy._gate) { policy._waiting[(int)priority]--; }
            }
        }
    }

    private bool HigherWaiting(ArchivePriority priority)
    {
        for (var p = 0; p < (int)priority; p++)
        {
            if (_waiting[p] > 0) return true;
        }

        return false;
    }

    public static ArchivePriority PriorityOf(ArchiveUse use) => use switch
    {
        ArchiveUse.Explicit => ArchivePriority.OwnDownload,
        ArchiveUse.Contribution => ArchivePriority.Automatic,
        _ => ArchivePriority.Thumbnail
    };
    public long TotalSends { get; private set; }
    public long TotalBytes { get; private set; }
    public DateTimeOffset Now => _clock();

    public DateTimeOffset CooldownUntil
    {
        get { lock (_gate) { return _cooldownUntil; } }
    }

    /// <summary>
    /// Reserves one chain. <paramref name="headroom"/> chains of the window stay unused, so background
    /// row thumbnails never use up the budget a deliberate selection needs.
    /// </summary>
    public PreviewTraffic? TryReserve(long levelId, out PreviewSuppression reason, int headroom = 0, ArchiveUse use = ArchiveUse.Preview)
    {
        lock (_gate)
        {
            var now = _clock();
            if (_inFlight >= MaxInFlight || HigherWaiting(PriorityOf(use)))
            {
                reason = PreviewSuppression.Busy;
                return null;
            }

            if (now < _cooldownUntil)
            {
                reason = PreviewSuppression.RateLimited;
                return null;
            }

            if (_negative.TryGetValue(levelId, out var until) && now < until)
            {
                reason = PreviewSuppression.RecentlyFailed;
                return null;
            }

            // Usage is charged from completion, so long reads stay in the window conservatively.
            while (_usage.Count > 0 && now - _usage.Peek().End >= Limits.Window)
            {
                var old = _usage.Dequeue();
                _windowSends -= old.Sends;
                _windowBytes -= old.Bytes;
                _windowChains -= old.Chains;
                if (old.Contribution) _windowContributionChains -= old.Chains;
            }

            if (use == ArchiveUse.Preview)
            {
                // the contribution's share of this window stays free for it
                headroom = Math.Max(0, headroom) + Math.Max(0, _contributionReserve - _windowContributionChains);
            }

            // Thumbnails keep the approved 10 chains per minute. The contribution and explicit requests may use up to
            // 25 per minute, counted together with every other chain and every download lookup: the archive allows
            // about 30 URL lookups per minute and connection, so 5 always stay free.
            var wide = use != ArchiveUse.Preview;
            var chains = wide ? Limits.MaxChainsPerWindow : Limits.ChainsPerWindow;
            var sends = wide ? 2 * Limits.MaxChainsPerWindow : Limits.SendsPerWindow;
            var bytes = wide ? Limits.MaxChainsPerWindow * WaybackPreviewFetcher.ReservedBytes : Limits.BytesPerWindow;
            if (_windowChains + _inFlight >= chains - Math.Max(0, headroom) ||
                sends - _windowSends < 2 ||
                bytes - _windowBytes < WaybackPreviewFetcher.ReservedBytes)
            {
                reason = PreviewSuppression.Budget;
                return null;
            }

            _inFlight++;
            reason = PreviewSuppression.None;
            return new PreviewTraffic { Use = use, Policy = this, LevelId = levelId };
        }
    }

    /// <summary>Earliest time a new chain could be admitted again (cooldown end or the oldest charge leaving the window).</summary>
    public DateTimeOffset NextAdmission()
    {
        lock (_gate)
        {
            var next = _clock();
            if (_usage.Count > 0)
            {
                var slot = _usage.Peek().End + Limits.Window;
                if (slot > next)
                {
                    next = slot;
                }
            }

            return _cooldownUntil > next ? _cooldownUntil : next;
        }
    }

    /// <summary>Records actual work; failed, cancelled and partial chains are charged like successful ones.</summary>
    public void Complete(long levelId, PreviewTraffic traffic, bool suppressCourse)
    {
        lock (_gate)
        {
            var now = _clock();
            _inFlight = Math.Max(0, _inFlight - 1);
            TotalSends += traffic.Sends;
            TotalBytes += traffic.Bytes;
            if (traffic.Sends != 0)
            {
                _windowSends += traffic.Sends;
                _windowBytes += traffic.Bytes;
                _windowChains++;
                var contribution = traffic.Use == ArchiveUse.Contribution;
                if (contribution) _windowContributionChains++;
                _usage.Enqueue((now, traffic.Sends, traffic.Bytes, 1, contribution));
            }

            if (traffic.ThrottleStatus != null)
            {
                Throttle(now, traffic.RetryAfter);
            }

            if (!suppressCourse)
            {
                Save();
                return;
            }

            foreach (var expired in _negative.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToList())
            {
                _negative.Remove(expired);
            }

            if (_negative.Count >= 32 && !_negative.ContainsKey(levelId))
            {
                _negative.Remove(_negative.MinBy(entry => entry.Value).Key);
            }

            _negative[levelId] = now.Add(Limits.NegativeLifetime);
            Save();
        }
    }

    /// <summary>
    /// A URL lookup of an explicit download: it goes first (no headroom, no reserve), but never past the hard
    /// limit of <see cref="PreviewLimits.MaxChainsPerWindow"/> lookups per window or during a pause. Counted at
    /// once; false with the time to wait otherwise.
    /// </summary>
    public bool TryStartLookup(out TimeSpan wait) => TryStartLookup(out wait, ArchivePriority.OwnDownload);

    /// <summary>
    /// The online check (<paramref name="priority"/> null) is never queued: it runs right away and is only
    /// counted. With all 25 slots taken it still fits under the archive's limit of about 30.
    /// </summary>
    public void CountUnqueuedLookup()
    {
        lock (_gate)
        {
            _windowChains++;
            _windowSends++;
            TotalSends++;
            _usage.Enqueue((_clock(), 1, 0, 1, false));
            Save();
        }
    }

    public bool TryStartLookup(out TimeSpan wait, ArchivePriority priority)
    {
        lock (_gate)
        {
            var now = _clock();
            if (HigherWaiting(priority))
            {
                wait = TimeSpan.FromMilliseconds(500);
                return false;
            }

            if (now < _cooldownUntil)
            {
                wait = _cooldownUntil - now;
                return false;
            }

            while (_usage.Count > 0 && now - _usage.Peek().End >= Limits.Window)
            {
                var old = _usage.Dequeue();
                _windowSends -= old.Sends;
                _windowBytes -= old.Bytes;
                _windowChains -= old.Chains;
                if (old.Contribution) _windowContributionChains -= old.Chains;
            }

            // a chain reserved by a preview or the contribution is running and not charged yet
            if (_windowChains + _inFlight >= Limits.MaxChainsPerWindow)
            {
                wait = _usage.Count > 0 ? _usage.Peek().End + Limits.Window - now : TimeSpan.FromSeconds(2);
                if (wait < TimeSpan.FromMilliseconds(200)) wait = TimeSpan.FromMilliseconds(200);
                return false;
            }

            _windowChains++;
            _windowSends++;
            TotalSends++;
            _usage.Enqueue((now, 1, 0, 1, false));
            Save();
            wait = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>
    /// Charges one archive request of an explicit download (which never waits for the budget).
    /// <paramref name="startsChain"/> for the first request of a download; a 429 or 503 pauses all archive traffic.
    /// </summary>
    public void Charge(bool startsChain, long bytes, HttpStatusCode? status = null, System.Net.Http.Headers.RetryConditionHeaderValue? retryAfter = null)
    {
        lock (_gate)
        {
            var now = _clock();
            var chains = startsChain ? 1 : 0;
            TotalSends++;
            TotalBytes += bytes;
            _windowSends++;
            _windowBytes += bytes;
            _windowChains += chains;
            _usage.Enqueue((now, 1, bytes, chains, false));
            if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                Throttle(now, retryAfter);
            }

            Save();
        }
    }

    // levels whose capture answered 503 although the lookup worked, since the last capture that arrived
    private readonly HashSet<long> _suspects = [];

    /// <summary>
    /// A capture answered 503 although its lookup worked. One such level alone is a broken archive entry (false);
    /// a second level before any capture arrived means the archive really slows us down (true: the caller pauses).
    /// </summary>
    public bool CaptureUnavailable(long levelId)
    {
        lock (_gate)
        {
            _suspects.Add(levelId);
            if (_suspects.Count < 2)
            {
                return false;
            }

            // the pause follows; after it every level gets a fresh chance, so two broken entries cannot pause forever
            _suspects.Clear();
            return true;
        }
    }

    /// <summary>The archive delivered a capture: it does not slow us down.</summary>
    public void CaptureArrived()
    {
        lock (_gate) { _suspects.Clear(); }
    }

    private void Throttle(DateTimeOffset now, System.Net.Http.Headers.RetryConditionHeaderValue? hint)
    {
        var until = hint?.Date ?? now.Add(hint?.Delta ?? Limits.DefaultThrottleCooldown);
        if (until > now.Add(Limits.MaxThrottleCooldown))
        {
            until = now.Add(Limits.MaxThrottleCooldown);
        }

        if (until > _cooldownUntil)
        {
            _cooldownUntil = until;
        }
    }

    private sealed record UsageEntry(DateTimeOffset End, int Sends, long Bytes, int Chains, bool Contribution = false);

    private sealed record NegativeEntry(long LevelId, DateTimeOffset Until);

    private sealed record State(DateTimeOffset CooldownUntil, List<UsageEntry> Usage, List<NegativeEntry> Failed);

    /// <summary>Writes the state file (called under the lock; a failed write only loses the restart memory).</summary>
    private void Save()
    {
        if (_statePath == null)
        {
            return;
        }

        try
        {
            var state = new State(
                _cooldownUntil,
                _usage.Select(u => new UsageEntry(u.End, u.Sends, u.Bytes, u.Chains, u.Contribution)).ToList(),
                _negative.Select(n => new NegativeEntry(n.Key, n.Value)).ToList());
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var temp = _statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state));
            File.Move(temp, _statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Load()
    {
        if (_statePath == null || !File.Exists(_statePath))
        {
            return;
        }

        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath));
            if (state == null)
            {
                return;
            }

            var now = _clock();
            // never trust a pause longer than the policy allows (e.g. a clock that jumped)
            _cooldownUntil = state.CooldownUntil > now.Add(Limits.MaxThrottleCooldown) ? now.Add(Limits.MaxThrottleCooldown) : state.CooldownUntil;
            foreach (var u in (state.Usage ?? []).Where(u => now - u.End < Limits.Window && u.End <= now.AddMinutes(1)).OrderBy(u => u.End))
            {
                _usage.Enqueue((u.End, u.Sends, u.Bytes, u.Chains, u.Contribution));
                _windowSends += u.Sends;
                _windowBytes += u.Bytes;
                _windowChains += u.Chains;
                if (u.Contribution) _windowContributionChains += u.Chains;
            }

            foreach (var n in (state.Failed ?? []).Where(n => n.Until > now).Take(32))
            {
                _negative[n.LevelId] = n.Until;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }
}

public sealed record PreviewLimits(
    int ChainsPerWindow,
    int SendsPerWindow,
    long BytesPerWindow,
    TimeSpan Window,
    TimeSpan Retention,
    TimeSpan NegativeLifetime,
    TimeSpan DefaultThrottleCooldown,
    TimeSpan MaxThrottleCooldown,
    int MaxChainsPerWindow = 25)
{
    /// <summary>10 chains per minute; cached packages expire after 10 minutes.</summary>
    public static readonly PreviewLimits Approved = new(
        ChainsPerWindow: 10,
        SendsPerWindow: 20,
        BytesPerWindow: 10L * WaybackPreviewFetcher.ReservedBytes,
        Window: TimeSpan.FromMinutes(1),
        Retention: TimeSpan.FromMinutes(10),
        NegativeLifetime: TimeSpan.FromMinutes(10),
        DefaultThrottleCooldown: TimeSpan.FromMinutes(2),
        MaxThrottleCooldown: TimeSpan.FromHours(1));
}

/// <summary>Order of the archive queue: own downloads, then automatic work, thumbnails last.</summary>
public enum ArchivePriority
{
    OwnDownload = 0,
    Automatic = 1,
    Thumbnail = 2
}

/// <summary>Who wants an archive chain: thumbnails yield to the contribution; explicit requests (a course the player asked for) to nothing but the window.</summary>
public enum ArchiveUse
{
    Preview,
    Contribution,
    Explicit
}

public enum PreviewSuppression
{
    None,
    Busy,
    RateLimited,
    RecentlyFailed,
    Budget
}
