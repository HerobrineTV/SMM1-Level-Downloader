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
    private readonly Queue<(DateTimeOffset End, int Sends, long Bytes, int Chains)> _usage = new();
    private readonly string? _statePath;
    private readonly Dictionary<long, DateTimeOffset> _negative = new();
    private readonly object _gate = new();
    private DateTimeOffset _cooldownUntil;
    private bool _reserved;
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
                _windowChains -= old.Chains;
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
                _usage.Enqueue((now, traffic.Sends, traffic.Bytes, 1));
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
            _usage.Enqueue((now, 1, bytes, chains));
            if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                Throttle(now, retryAfter);
            }

            Save();
        }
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

    private sealed record UsageEntry(DateTimeOffset End, int Sends, long Bytes, int Chains);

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
                _usage.Select(u => new UsageEntry(u.End, u.Sends, u.Bytes, u.Chains)).ToList(),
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
                _usage.Enqueue((u.End, u.Sends, u.Bytes, u.Chains));
                _windowSends += u.Sends;
                _windowBytes += u.Bytes;
                _windowChains += u.Chains;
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
