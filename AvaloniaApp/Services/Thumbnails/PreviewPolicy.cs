namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>
/// Admission and charging for optional preview traffic only. Explicit downloads never reserve or
/// consume this budget. Approved by the provider owner on 2026-12-15: automatic previews, at most
/// 10 acquisition chains per minute (one locator + one replay each).
/// </summary>
public sealed class PreviewPolicy
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Queue<(DateTimeOffset End, int Sends, long Bytes)> _usage = new();
    private readonly Dictionary<long, DateTimeOffset> _negative = new();
    private readonly object _gate = new();
    private DateTimeOffset _cooldownUntil;
    private bool _reserved;
    private int _windowSends;
    private long _windowBytes;
    private int _windowChains;

    public PreviewPolicy(Func<DateTimeOffset>? clock = null, PreviewLimits? limits = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Limits = limits ?? PreviewLimits.Approved;
    }

    public PreviewLimits Limits { get; }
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
    public PreviewTraffic? TryReserve(long levelId, out PreviewSuppression reason, int headroom = 0)
    {
        lock (_gate)
        {
            var now = _clock();
            if (_reserved)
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
                _windowChains--;
            }

            if (_windowChains >= Limits.ChainsPerWindow - Math.Max(0, headroom) ||
                Limits.SendsPerWindow - _windowSends < 2 ||
                Limits.BytesPerWindow - _windowBytes < WaybackPreviewFetcher.ReservedBytes)
            {
                reason = PreviewSuppression.Budget;
                return null;
            }

            _reserved = true;
            reason = PreviewSuppression.None;
            return new PreviewTraffic();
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
            _reserved = false;
            TotalSends += traffic.Sends;
            TotalBytes += traffic.Bytes;
            if (traffic.Sends != 0)
            {
                _windowSends += traffic.Sends;
                _windowBytes += traffic.Bytes;
                _windowChains++;
                _usage.Enqueue((now, traffic.Sends, traffic.Bytes));
            }

            if (traffic.ThrottleStatus != null)
            {
                var hint = traffic.RetryAfter;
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

            if (!suppressCourse)
            {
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
    TimeSpan MaxThrottleCooldown)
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

public enum PreviewSuppression
{
    None,
    Busy,
    RateLimited,
    RecentlyFailed,
    Budget
}
