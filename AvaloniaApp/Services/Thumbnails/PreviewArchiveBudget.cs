using System.Net;
using System.Net.Http.Headers;
using SMMDownloader.LocalServer.Courses;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>
/// Lets the local server's archive requests go through the app's <see cref="PreviewPolicy"/>, so previews and
/// the server together stay within the approved 10 chains per minute. Background fetches leave
/// <see cref="BackgroundHeadroom"/> chains free for the user's previews and the console's course ID search.
/// </summary>
public sealed class PreviewArchiveBudget(PreviewPolicy policy) : IArchiveBudget
{
    public const int BackgroundHeadroom = 4;

    public async Task<IArchiveChain> AcquireAsync(long levelId, bool priority, CancellationToken token)
    {
        var use = priority ? ArchiveUse.Explicit : ArchiveUse.Contribution;
        using var queued = policy.Queue(PreviewPolicy.PriorityOf(use));
        while (true)
        {
            var traffic = policy.TryReserve(levelId, out var reason, priority ? 0 : BackgroundHeadroom, use);
            if (traffic != null)
            {
                return new Chain(policy, levelId, traffic);
            }

            if (reason == PreviewSuppression.RecentlyFailed)
            {
                throw new HttpRequestException($"course {levelId} recently failed in the archive");
            }

            var wait = reason == PreviewSuppression.Busy
                ? TimeSpan.FromMilliseconds(500)
                : policy.NextAdmission() - policy.Now;
            await Task.Delay(wait < TimeSpan.FromMilliseconds(200) ? TimeSpan.FromMilliseconds(200) : wait, token);
        }
    }

    private sealed class Chain(PreviewPolicy policy, long levelId, PreviewTraffic traffic) : IArchiveChain
    {
        private int _disposed;

        public void Sent() => traffic.Dispatch();

        public void Received(long bytes) => traffic.Read((int)Math.Min(bytes, int.MaxValue));

        public void Throttled(TimeSpan? retryAfter) =>
            traffic.Throttled(HttpStatusCode.TooManyRequests, retryAfter is { } delta ? new RetryConditionHeaderValue(delta) : null);

        public void CaptureUnavailable()
        {
            if (policy.CaptureUnavailable(levelId))
            {
                Throttled(null);
            }
        }

        public void CaptureArrived() => policy.CaptureArrived();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                policy.Complete(levelId, traffic, suppressCourse: false);
            }
        }
    }
}
