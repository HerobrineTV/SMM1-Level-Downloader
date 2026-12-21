using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>The exact original datastore target of a selected search result.</summary>
public sealed partial class ArchiveTarget
{
    private const string Prefix = "https://d2sno3mhmk1ekx.cloudfront.net/10.WUP_AMAJ_datastore/ds/1/data/";

    private ArchiveTarget(long levelId, string url)
    {
        LevelId = levelId;
        Url = url;
    }

    public long LevelId { get; }

    /// <summary>The target exactly as the provider returned it, signed query included.</summary>
    public string Url { get; }

    /// <summary>
    /// Binds the provider URL to the retrieval ID: fixed authority and path, zero-padded ID, and a
    /// signed-query character set. The URL is never normalized or rebuilt.
    /// </summary>
    public static ArchiveTarget? TryCreate(long levelId, string? url)
    {
        if (levelId <= 0 || string.IsNullOrEmpty(url) || url.Length > 4096)
        {
            return null;
        }

        var expected = Prefix + levelId.ToString("D11", CultureInfo.InvariantCulture) + "-00001";
        var valid = url == expected ||
                    (url.StartsWith(expected + "?", StringComparison.Ordinal) &&
                     SignedQuery().IsMatch(url.AsSpan(expected.Length + 1)));
        return valid && Uri.IsWellFormedUriString(url, UriKind.Absolute) ? new ArchiveTarget(levelId, url) : null;
    }

    public override bool Equals(object? obj) => obj is ArchiveTarget other && other.LevelId == LevelId && other.Url == Url;
    public override int GetHashCode() => HashCode.Combine(LevelId, Url);

    [GeneratedRegex(@"\A(?:[a-zA-Z0-9_.=&~-]|%[0-9A-Fa-f]{2})+\z")]
    private static partial Regex SignedQuery();
}

/// <summary>Requests and streamed bytes of one preview chain, including failed and partial reads.</summary>
public sealed class PreviewTraffic
{
    private int _sends;
    private long _bytes;
    public int Sends => Volatile.Read(ref _sends);
    public long Bytes => Interlocked.Read(ref _bytes);
    public RetryConditionHeaderValue? RetryAfter { get; private set; }
    public HttpStatusCode? ThrottleStatus { get; private set; }
    /// <summary>Who reserved the chain (set by the policy).</summary>
    public ArchiveUse Use { get; internal init; }
    internal PreviewPolicy? Policy { get; init; }
    internal long LevelId { get; init; }
    internal void Dispatch() => Interlocked.Increment(ref _sends);
    internal void Read(int count) => Interlocked.Add(ref _bytes, count);

    internal void Throttled(HttpStatusCode status, RetryConditionHeaderValue? hint)
    {
        ThrottleStatus = status;
        RetryAfter = hint;
    }
}

public enum FetchOutcome
{
    Captured,
    Missing,
    RateLimited,
    /// <summary>The lookup works but the capture cannot be read: an archived error page, or a 503 twice.</summary>
    BrokenCapture,
    HttpError,
    InvalidResponse,
    Network,
    Timeout,
    Cancelled
}

public sealed record ArchiveCapture(ArchiveTarget Target, string Timestamp, DateTimeOffset MementoTime, byte[] Raw);

public sealed record FetchResult(FetchOutcome Outcome, ArchiveCapture? Capture = null)
{
    public static readonly FetchResult Missing = new(FetchOutcome.Missing);
}

/// <summary>
/// One preview acquisition chain: at most one Wayback locator request and one timestamp-pinned
/// <c>if_</c> replay. No redirects, bounded bodies, header and total deadlines. Two exceptions to one replay:
/// when the first capture is an archived error page, the last capture is read instead, and a 503 of the archive
/// itself right after a working lookup is tried once more after <see cref="BrokenCaptureWait"/>.
/// The normal download pipeline keeps its own transport and never goes through this class.
/// </summary>
public sealed class WaybackPreviewFetcher
{
    public const int LocatorLimit = 256 * 1024;
    public const int ReplayLimit = 4 * 1024 * 1024;
    public const int ReservedBytes = LocatorLimit + ReplayLimit + 2;
    /// <summary>Wait before the second try of a capture that answered 503 although the lookup worked.</summary>
    public static readonly TimeSpan BrokenCaptureWait = TimeSpan.FromSeconds(60);
    private const string Wayback = "https://web.archive.org";
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(20); // the archive often needs 6 to 15 s
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(22);
    private static readonly TimeSpan ChainTimeout = TimeSpan.FromSeconds(100);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public WaybackPreviewFetcher(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _send = send;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>
    /// Transport with redirects, cookies and automatic decompression disabled. <paramref name="userAgent"/>
    /// names the app honestly (used by the opt-in contribution); null sends no User-Agent like before.
    /// </summary>
    public static WaybackPreviewFetcher CreateDefault(string? userAgent = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            ConnectTimeout = HeaderTimeout
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        if (!string.IsNullOrEmpty(userAgent))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        }

        return new WaybackPreviewFetcher((request, token) =>
            client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token));
    }

    public async Task<FetchResult> FetchAsync(ArchiveTarget target, PreviewTraffic traffic, CancellationToken cancellationToken)
    {
        using var chain = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        chain.CancelAfter(ChainTimeout);
        try
        {
            var locatorUrl = $"{Wayback}/__wb/sparkline?output=json&url={Uri.EscapeDataString(target.Url)}&collection=web";
            var locator = await ReadAsync(locatorUrl, LocatorLimit, isLocator: true, null, traffic, chain.Token);
            if (locator.Outcome != FetchOutcome.Captured)
            {
                return new FetchResult(locator.Outcome);
            }

            if (!TryParseLocator(locator.Data!, out var stamp, out var time))
            {
                return locator.Data is { Length: > 0 } && IsNullFirstTs(locator.Data)
                    ? FetchResult.Missing
                    : new FetchResult(FetchOutcome.InvalidResponse);
            }

            var last = ParseLastCapture(locator.Data!);
            var retried = false;
            while (true)
            {
                var replay = await ReadAsync($"{Wayback}/web/{stamp}if_/{target.Url}", ReplayLimit, isLocator: false, time,
                    traffic, chain.Token);
                if (replay.Outcome == FetchOutcome.Captured)
                {
                    traffic.Policy?.CaptureArrived();
                    return new FetchResult(FetchOutcome.Captured, new ArchiveCapture(target, stamp, time, replay.Data!));
                }

                if (replay.ArchivedError && last is { } later && later.Stamp != stamp)
                {
                    // the archive saved an error page first and the course file later
                    (stamp, time) = later;
                    last = null;
                    continue;
                }

                if (!replay.Unavailable)
                {
                    return new FetchResult(replay.Outcome);
                }

                if (traffic.Policy?.CaptureUnavailable(target.LevelId) == true)
                {
                    traffic.Throttled(HttpStatusCode.ServiceUnavailable, null);
                    return new FetchResult(FetchOutcome.RateLimited);
                }

                if (retried)
                {
                    return new FetchResult(FetchOutcome.BrokenCapture);
                }

                retried = true;
                chain.CancelAfter(BrokenCaptureWait + ChainTimeout);
                await _delay(BrokenCaptureWait, chain.Token).ConfigureAwait(false);
                if (traffic.Policy is { } policy && policy.CooldownUntil > policy.Now)
                {
                    // another request was slowed down meanwhile: the pause holds for this one, too
                    return new FetchResult(FetchOutcome.RateLimited);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new FetchResult(FetchOutcome.Cancelled);
        }
        catch (OperationCanceledException)
        {
            return new FetchResult(FetchOutcome.Timeout);
        }
    }

    /// <summary>Only the two Wayback routes for this target are ever requested.</summary>
    internal static Uri? ApprovedRequest(string route)
    {
        if (!Uri.TryCreate(route, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Host != "web.archive.org")
        {
            return null;
        }

        var allowed = uri.AbsolutePath == "/__wb/sparkline" ||
                      Regex.IsMatch(uri.AbsolutePath,
                          @"\A/web/[0-9]{14}if_/https://d2sno3mhmk1ekx\.cloudfront\.net/10\.WUP_AMAJ_datastore/ds/1/data/[0-9]{11}-00001\z");
        var path = route.IndexOf('/', "https://".Length);
        return allowed && path >= 0 && string.Equals(uri.PathAndQuery, route[path..], StringComparison.Ordinal) ? uri : null;
    }

    /// <param name="ArchivedError">The capture itself is an error page the archive saved.</param>
    /// <param name="Unavailable">The archive answered 503 for a capture its lookup had just named.</param>
    private readonly record struct ReadResult(FetchOutcome Outcome, byte[]? Data = null, bool ArchivedError = false, bool Unavailable = false);

    /// <summary>
    /// True when an error answer is the archived page, not the archive's own answer: the Wayback Machine replays
    /// the status of the original server and marks every replay with Memento-Datetime.
    /// </summary>
    internal static bool IsArchivedError(HttpResponseMessage response) =>
        (int)response.StatusCode >= 400 && response.Headers.Contains("Memento-Datetime");

    private async Task<ReadResult> ReadAsync(string route, int limit, bool isLocator, DateTimeOffset? replayTime,
        PreviewTraffic traffic, CancellationToken chainToken)
    {
        var uri = ApprovedRequest(route);
        if (uri == null)
        {
            return new ReadResult(FetchOutcome.InvalidResponse);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(chainToken);
        deadline.CancelAfter(ResponseTimeout);
        using var headerDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        headerDeadline.CancelAfter(HeaderTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");

        HttpResponseMessage response;
        try
        {
            chainToken.ThrowIfCancellationRequested();
            traffic.Dispatch();
            response = await _send(request, headerDeadline.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            chainToken.ThrowIfCancellationRequested();
            return new ReadResult(FetchOutcome.Network);
        }

        using (response)
        {
            headerDeadline.CancelAfter(Timeout.Infinite);
            if (response.RequestMessage?.RequestUri is { } sent && sent.OriginalString != route)
            {
                return new ReadResult(FetchOutcome.InvalidResponse);
            }

            if (!isLocator && IsArchivedError(response))
            {
                return new ReadResult(
                    response.StatusCode == HttpStatusCode.NotFound ? FetchOutcome.Missing : FetchOutcome.BrokenCapture,
                    ArchivedError: true);
            }

            if (!isLocator && response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter == null)
            {
                return new ReadResult(FetchOutcome.RateLimited, Unavailable: true);
            }

            if ((int)response.StatusCode == 429 || response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                traffic.Throttled(response.StatusCode, response.Headers.RetryAfter);
                return new ReadResult(FetchOutcome.RateLimited);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new ReadResult(FetchOutcome.Missing);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                // Redirects are refused: a different capture is not the pinned capture.
                return new ReadResult((int)response.StatusCode is >= 300 and < 400 ? FetchOutcome.InvalidResponse : FetchOutcome.HttpError);
            }

            var content = response.Content;
            if (content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)) ||
                content.Headers.ContentRange != null)
            {
                return new ReadResult(FetchOutcome.InvalidResponse);
            }

            var media = content.Headers.ContentType?.MediaType;
            if (isLocator && !string.Equals(media, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                return new ReadResult(FetchOutcome.InvalidResponse);
            }

            if (replayTime.HasValue)
            {
                if (!string.Equals(media, "application/octet-stream", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(media, "binary/octet-stream", StringComparison.OrdinalIgnoreCase))
                {
                    return new ReadResult(FetchOutcome.InvalidResponse);
                }

                if (!response.Headers.TryGetValues("Memento-Datetime", out var dates) ||
                    dates.Take(2).ToArray() is not [var date] ||
                    !DateTimeOffset.TryParseExact(date, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var actual) ||
                    actual != replayTime.Value)
                {
                    return new ReadResult(FetchOutcome.InvalidResponse);
                }
            }

            var declared = content.Headers.ContentLength;
            if (declared is <= 0 || declared > limit)
            {
                return new ReadResult(FetchOutcome.InvalidResponse);
            }

            try
            {
                await using var stream = await content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                await using var _ = deadline.Token.Register(() => response.Dispose());
                var buffer = new MemoryStream();
                var chunk = new byte[16 * 1024];
                while (true)
                {
                    // Read one byte past the limit so an overrun is detected and charged.
                    var read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit + 1 - buffer.Length)),
                        deadline.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    traffic.Read(read);
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > limit)
                    {
                        return new ReadResult(FetchOutcome.InvalidResponse);
                    }
                }

                if (buffer.Length == 0 || (declared.HasValue && declared.Value != buffer.Length))
                {
                    return new ReadResult(FetchOutcome.InvalidResponse);
                }

                return new ReadResult(FetchOutcome.Captured, buffer.ToArray());
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or ObjectDisposedException)
            {
                chainToken.ThrowIfCancellationRequested();
                return deadline.IsCancellationRequested ? new ReadResult(FetchOutcome.Timeout) : new ReadResult(FetchOutcome.Network);
            }
        }
    }

    /// <summary>Strict UTF-8 JSON object, depth-bounded, no duplicate names, a 14-digit UTC first_ts.</summary>
    internal static bool TryParseLocator(byte[] body, out string stamp, out DateTimeOffset time)
    {
        stamp = "";
        time = default;
        try
        {
            var text = StrictUtf8.GetString(body).TrimStart('﻿');
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            JsonElement? first = null;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!names.Add(property.Name))
                {
                    return false;
                }

                if (property.Name == "first_ts")
                {
                    first = property.Value;
                }
            }

            if (first is not { ValueKind: JsonValueKind.String } value)
            {
                return false;
            }

            var candidate = value.GetString() ?? "";
            if (!TryParseStamp(candidate, out time))
            {
                return false;
            }

            stamp = candidate;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryParseStamp(string candidate, out DateTimeOffset time)
    {
        time = default;
        return candidate.Length == 14 && candidate.All(c => c is >= '0' and <= '9') &&
               DateTimeOffset.TryParseExact(candidate, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal, out time);
    }

    /// <summary>The last capture of a locator answer that <see cref="TryParseLocator"/> accepted, if it names a valid one.</summary>
    private static (string Stamp, DateTimeOffset Time)? ParseLastCapture(byte[] body)
    {
        using var document = JsonDocument.Parse(StrictUtf8.GetString(body).TrimStart('\uFEFF'));
        return document.RootElement.TryGetProperty("last_ts", out var last) && last.ValueKind == JsonValueKind.String &&
               last.GetString() is { } stamp && TryParseStamp(stamp, out var time)
            ? (stamp, time)
            : null;
    }

    private static bool IsNullFirstTs(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   (!document.RootElement.TryGetProperty("first_ts", out var first) || first.ValueKind == JsonValueKind.Null);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
