namespace SMMDownloader.LocalServer.Courses;

/// <summary>
/// Sliding window request budget ("at most N per minute"), plus a cool down after the remote side
/// answered 429 or 503. Callers with priority may use the reserve the background work leaves free.
/// </summary>
public sealed class RateBudget(int perMinute, int reservedForPriority = 0)
{
    private readonly Queue<DateTime> _used = new();
    private readonly object _gate = new();
    private DateTime _coolDownUntil = DateTime.MinValue;

    public int PerMinute { get; } = perMinute;

    /// <summary>Waits until a request may be sent, then counts it.</summary>
    public async Task WaitAsync(bool priority, CancellationToken token)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                while (_used.Count > 0 && now - _used.Peek() >= TimeSpan.FromMinutes(1)) _used.Dequeue();
                var limit = priority ? PerMinute : Math.Max(1, PerMinute - reservedForPriority);
                if (now >= _coolDownUntil && _used.Count < limit)
                {
                    _used.Enqueue(now);
                    return;
                }
                wait = now < _coolDownUntil
                    ? _coolDownUntil - now
                    : _used.Peek().AddMinutes(1) - now;
            }
            await Task.Delay(wait < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : wait, token);
        }
    }

    /// <summary>Pauses all requests, for example after a 429 answer.</summary>
    public void CoolDown(TimeSpan duration)
    {
        lock (_gate)
        {
            var until = DateTime.UtcNow + duration;
            if (until > _coolDownUntil) _coolDownUntil = until;
        }
    }
}
