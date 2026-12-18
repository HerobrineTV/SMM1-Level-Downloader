using System.Net;
using System.Text.Json;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>
/// Fetches original course files from the Wayback Machine, the same two requests the app makes
/// (locator, then the capture). Every fetch counts against a per minute budget.
/// </summary>
public sealed class WaybackCourseFetcher(HttpClient http, RateBudget? budget = null)
{
    private const string Prefix = "https://d2sno3mhmk1ekx.cloudfront.net/10.WUP_AMAJ_datastore/ds/1/data/";
    private const int MaxCourseBytes = 4 * 1024 * 1024;

    /// <summary>Approved budget for automatic archive traffic: 10 fetches per minute, 3 kept for the console's ID search.</summary>
    public RateBudget Budget { get; } = budget ?? new RateBudget(10, 3);

    public async Task<byte[]?> FetchAsync(long levelId, string? url, bool priority, CancellationToken token)
    {
        var expected = Prefix + levelId.ToString("D11") + "-00001";
        if (url == null || !(url == expected || url.StartsWith(expected + "?", StringComparison.Ordinal))) return null;

        await Budget.WaitAsync(priority, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        using var locator = await SendAsync($"https://web.archive.org/__wb/sparkline?output=json&url={Uri.EscapeDataString(url)}&collection=web", timeout.Token);
        if (locator == null) return null;
        string? stamp;
        await using (var stream = await locator.Content.ReadAsStreamAsync(timeout.Token))
        {
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            stamp = doc.RootElement.TryGetProperty("first_ts", out var ts) && ts.ValueKind == JsonValueKind.String ? ts.GetString() : null;
        }
        if (stamp == null || stamp.Length != 14 || !stamp.All(char.IsDigit)) return null;

        using var capture = await SendAsync($"https://web.archive.org/web/{stamp}if_/{url}", timeout.Token);
        if (capture == null) return null;
        if (capture.Content.Headers.ContentLength > MaxCourseBytes) return null;
        var bytes = await capture.Content.ReadAsByteArrayAsync(timeout.Token);
        return bytes.Length is > 0 and <= MaxCourseBytes ? bytes : null;
    }

    private async Task<HttpResponseMessage?> SendAsync(string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if ((int)response.StatusCode == 429 || response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            Budget.CoolDown(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(2));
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
