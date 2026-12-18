using System.Net;
using System.Text.Json;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>
/// Admission for archive requests. One "chain" is the locator request plus the capture request for one course.
/// The app passes its own budget here, so the server and the app's previews share the approved 10 chains per minute.
/// </summary>
public interface IArchiveBudget
{
    /// <summary>Waits for a free chain. <paramref name="priority"/> requests (the console asked for this course) may use the reserve.</summary>
    Task<IArchiveChain> AcquireAsync(long levelId, bool priority, CancellationToken token);
}

/// <summary>One admitted chain; dispose it when the chain is over, successful or not.</summary>
public interface IArchiveChain : IDisposable
{
    void Sent();
    void Received(long bytes);
    void Throttled(TimeSpan? retryAfter);
}

/// <summary>Stand-alone budget for the server without the app: 10 chains per minute, 3 of them kept for the console.</summary>
public sealed class RateArchiveBudget(RateBudget? budget = null) : IArchiveBudget
{
    public RateBudget Budget { get; } = budget ?? new RateBudget(10, 3);

    public async Task<IArchiveChain> AcquireAsync(long levelId, bool priority, CancellationToken token)
    {
        await Budget.WaitAsync(priority, token);
        return new Chain(Budget);
    }

    private sealed class Chain(RateBudget budget) : IArchiveChain
    {
        public void Sent() { }
        public void Received(long bytes) { }
        public void Throttled(TimeSpan? retryAfter) => budget.CoolDown(retryAfter ?? TimeSpan.FromMinutes(2));
        public void Dispose() { }
    }
}

/// <summary>
/// Fetches original course files from the Wayback Machine, the same two requests the app makes
/// (locator, then the capture). Every fetch counts against the archive budget.
/// </summary>
public sealed class WaybackCourseFetcher(HttpClient http, IArchiveBudget? budget = null)
{
    private const string Prefix = "https://d2sno3mhmk1ekx.cloudfront.net/10.WUP_AMAJ_datastore/ds/1/data/";
    private const int MaxCourseBytes = 4 * 1024 * 1024;

    public IArchiveBudget Budget { get; } = budget ?? new RateArchiveBudget();

    public async Task<byte[]?> FetchAsync(long levelId, string? url, bool priority, CancellationToken token)
    {
        var expected = Prefix + levelId.ToString("D11") + "-00001";
        if (url == null || !(url == expected || url.StartsWith(expected + "?", StringComparison.Ordinal))) return null;

        using var chain = await Budget.AcquireAsync(levelId, priority, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        using var locator = await SendAsync(chain, $"https://web.archive.org/__wb/sparkline?output=json&url={Uri.EscapeDataString(url)}&collection=web", timeout.Token);
        if (locator == null) return null;
        var locatorBytes = await locator.Content.ReadAsByteArrayAsync(timeout.Token);
        chain.Received(locatorBytes.Length);
        string? stamp;
        using (var doc = JsonDocument.Parse(locatorBytes))
        {
            stamp = doc.RootElement.TryGetProperty("first_ts", out var ts) && ts.ValueKind == JsonValueKind.String ? ts.GetString() : null;
        }
        if (stamp == null || stamp.Length != 14 || !stamp.All(char.IsDigit)) return null;

        using var capture = await SendAsync(chain, $"https://web.archive.org/web/{stamp}if_/{url}", timeout.Token);
        if (capture == null) return null;
        if (capture.Content.Headers.ContentLength > MaxCourseBytes) return null;
        var bytes = await capture.Content.ReadAsByteArrayAsync(timeout.Token);
        chain.Received(bytes.Length);
        return bytes.Length is > 0 and <= MaxCourseBytes ? bytes : null;
    }

    private async Task<HttpResponseMessage?> SendAsync(IArchiveChain chain, string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        chain.Sent();
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if ((int)response.StatusCode == 429 || response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            chain.Throttled(response.Headers.RetryAfter?.Delta);
            response.Dispose();
            return null;
        }
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }
        return response;
    }
}
