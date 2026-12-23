using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SMMDownloader.Avalonia.Services;
using SMMDownloader.Avalonia.Services.Thumbnails;
using SMMDownloader.LocalServer.Courses;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// Broken archive entries (like level 1095620) must not look like the archive slowing us down: an archived error
/// page leads to the last capture, a lone 503 to one more try, and only a second level with a 503 to a pause.
/// </summary>
public class BrokenCaptureTests : IDisposable
{
    private const string First = "20210527085152";
    private const string Last = "20210527090516";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "smm-broken-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _requests = [];
    private readonly List<TimeSpan> _delays = [];
    private readonly PreviewPolicy _policy;
    private DateTimeOffset _now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private string _last = Last;
    private HttpStatusCode _lookup = HttpStatusCode.OK;
    // answers per requested capture, in order; the last one repeats
    private readonly Dictionary<string, Queue<Func<HttpResponseMessage>>> _captures = [];

    public BrokenCaptureTests()
    {
        _policy = new PreviewPolicy(() => _now);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private static string Url(long id) => $"https://d2sno3mhmk1ekx.cloudfront.net/10.WUP_AMAJ_datastore/ds/1/data/{id:D11}-00001";

    private static Func<HttpResponseMessage> Error(HttpStatusCode status, bool archived, TimeSpan? retryAfter = null) => () =>
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent("<Error/>") };
        if (archived) response.Headers.TryAddWithoutValidation("Memento-Datetime", "Thu, 27 May 2021 08:51:52 GMT");
        if (retryAfter is { } delay) response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
        return response;
    };

    private static Func<HttpResponseMessage> File_(string stamp) => () =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("binary/octet-stream");
        response.Headers.TryAddWithoutValidation("Memento-Datetime",
            DateTimeOffset.ParseExact(stamp, "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.AssumeUniversal).ToString("r"));
        return response;
    };

    private void Capture(string stamp, params Func<HttpResponseMessage>[] answers) => _captures[stamp] = new(answers);

    private Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken token)
    {
        var url = request.RequestUri!.OriginalString;
        _requests.Add(url);
        HttpResponseMessage response;
        if (url.Contains("/__wb/sparkline"))
        {
            response = new HttpResponseMessage(_lookup)
            {
                Content = new StringContent($$"""{"first_ts":"{{First}}","last_ts":"{{_last}}"}""", Encoding.UTF8, "application/json")
            };
        }
        else
        {
            var answers = _captures[url.Split("/web/")[1][..14]];
            response = (answers.Count > 1 ? answers.Dequeue() : answers.Peek())();
        }

        response.RequestMessage = request;
        return Task.FromResult(response);
    }

    private Task Delay(TimeSpan span, CancellationToken token)
    {
        _delays.Add(span);
        _now += span;
        return Task.CompletedTask;
    }

    private async Task<FetchResult> Fetch(long id)
    {
        var traffic = _policy.TryReserve(id, out _, 0, ArchiveUse.Contribution)!;
        var result = await new WaybackPreviewFetcher(Send, Delay).FetchAsync(ArchiveTarget.TryCreate(id, Url(id))!, traffic, CancellationToken.None);
        _policy.Complete(id, traffic, false);
        return result;
    }

    private bool Paused => _policy.CooldownUntil > _now;

    [Fact]
    public async Task ArchivedErrorPageLeadsToTheLastCapture()
    {
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: true));
        Capture(Last, File_(Last));

        var result = await Fetch(1095620);

        Assert.Equal(FetchOutcome.Captured, result.Outcome);
        Assert.Equal(Last, result.Capture!.Timestamp);
        Assert.Equal(3, _requests.Count);
        Assert.Equal(3, _policy.TotalSends); // every request is charged
        Assert.Empty(_delays);
        Assert.False(Paused);
    }

    [Fact]
    public async Task ArchivedErrorPagesOfManyLevelsNeverPause()
    {
        _last = First;
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: true));

        for (var id = 1; id <= 3; id++) Assert.Equal(FetchOutcome.BrokenCapture, (await Fetch(id)).Outcome);

        Assert.Equal(6, _requests.Count);
        Assert.False(Paused);
    }

    [Fact]
    public async Task ArchivedNotFoundStaysMissing()
    {
        _last = First;
        Capture(First, Error(HttpStatusCode.NotFound, archived: true));
        Assert.Equal(FetchOutcome.Missing, (await Fetch(1)).Outcome);
    }

    [Fact]
    public async Task Lone503IsTriedOnceMoreAfterAMinuteThenSkipped()
    {
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: false));

        Assert.Equal(FetchOutcome.BrokenCapture, (await Fetch(1)).Outcome);

        Assert.Equal([TimeSpan.FromSeconds(60)], _delays);
        Assert.Equal(3, _requests.Count);
        Assert.False(Paused);
    }

    [Fact]
    public async Task SecondTryCanSucceedAndClearsTheSuspicion()
    {
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: false), File_(First));
        Assert.Equal(FetchOutcome.Captured, (await Fetch(1)).Outcome);

        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: false));
        Assert.Equal(FetchOutcome.BrokenCapture, (await Fetch(2)).Outcome);
        Assert.False(Paused);
    }

    [Fact]
    public async Task SecondLevelInARowIsRealThrottling()
    {
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: false));
        await Fetch(1);

        Assert.Equal(FetchOutcome.RateLimited, (await Fetch(2)).Outcome);
        Assert.Single(_delays); // no second try for level 2
        Assert.True(Paused);
    }

    [Theory]
    [InlineData(429, false)]
    [InlineData(503, true)]
    public async Task ClearSlowDownsPauseAtOnce(int status, bool retryAfter)
    {
        Capture(First, Error((HttpStatusCode)status, archived: false, retryAfter ? TimeSpan.FromMinutes(3) : null));
        Assert.Equal(FetchOutcome.RateLimited, (await Fetch(1)).Outcome);
        Assert.Empty(_delays);
        Assert.True(Paused);
    }

    [Fact]
    public async Task Lookup503PausesAtOnce()
    {
        _lookup = HttpStatusCode.ServiceUnavailable;
        Assert.Equal(FetchOutcome.RateLimited, (await Fetch(1)).Outcome);
        Assert.Single(_requests);
        Assert.True(Paused);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private async Task<byte[]> Download(long id, bool later = true)
    {
        var service = new LevelDownloadService(null!, null!, new Handler(Send), Delay) { ArchivePolicy = _policy };
        var path = Path.Combine(_dir, id + ".bin");
        string At(string stamp) => $"https://web.archive.org/web/{stamp}if_/{Url(id)}";
        await service.DownloadFileAsync(id, new(At(First), later ? At(Last) : null), path, CancellationToken.None);
        return await File.ReadAllBytesAsync(path);
    }

    [Fact]
    public async Task OwnDownloadUsesTheLastCaptureInsteadOfAnArchivedErrorPage()
    {
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: true));
        Capture(Last, File_(Last));
        Assert.Equal([1, 2, 3], await Download(1095620));
        Assert.Empty(_delays);
        Assert.False(Paused);
    }

    [Fact]
    public async Task OwnDownloadWithALone503EndsAfterOneMoreTryWithoutAPause()
    {
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: false));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Download(1, later: false));
        Assert.Contains("try this one again later", error.Message);
        Assert.Equal([TimeSpan.FromSeconds(60)], _delays);
        Assert.Equal(2, _requests.Count);
        Assert.False(Paused);
    }

    // what .NET throws for the user's report "The SSL connection could not be established, see inner exception."
    private static HttpRequestException SslError(Exception cause) =>
        new(HttpRequestError.SecureConnectionError, "The SSL connection could not be established, see inner exception.", cause);

    [Fact]
    public async Task OwnDownloadTriesABrokenConnectionAgain()
    {
        Capture(First, () => throw SslError(new IOException("Received an unexpected EOF or 0 bytes from the transport stream.")), File_(First));
        Assert.Equal([1, 2, 3], await Download(1));
        Assert.Equal([TimeSpan.FromSeconds(5)], _delays);
        Assert.False(Paused);
    }

    [Fact]
    public async Task OwnDownloadTriesAgainWhenTheConnectionBreaksOffInTheFile()
    {
        Capture(First, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) }, File_(First));
        Assert.Equal([1, 2, 3], await Download(1));
        Assert.Equal([TimeSpan.FromSeconds(5)], _delays);
    }

    [Fact]
    public async Task OwnDownloadGivesUpAfterThreeConnectionsAndKeepsTheCause()
    {
        Capture(First, () => throw SslError(new IOException("unexpected EOF")));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Download(1));
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)], _delays);
        Assert.Equal(3, _requests.Count);
        Assert.Equal(ConnectionProblemKind.Secure, DownloadProblem.Classify(error));
        Assert.Equal("web.archive.org", DownloadProblem.GetHost(error));
        Assert.Contains("-> IOException: unexpected EOF", DownloadProblem.Describe(error));
    }

    [Fact]
    public async Task OwnDownloadDoesNotRepeatARefusedCertificate()
    {
        Capture(First, () => throw SslError(new System.Security.Authentication.AuthenticationException(
            "The remote certificate is invalid because of errors in the certificate chain: UntrustedRoot")));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Download(1));
        Assert.Empty(_delays);
        Assert.Single(_requests);
        Assert.Equal(ConnectionProblemKind.Certificate, DownloadProblem.Classify(error));
    }

    [Fact]
    public void AnswersAndOtherErrorsAreNoConnectionProblems()
    {
        Assert.Null(DownloadProblem.Classify(new HttpRequestException("busy", null, HttpStatusCode.ServiceUnavailable)));
        Assert.Null(DownloadProblem.Classify(new InvalidOperationException("Level folder already exists.")));
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("cut off");
        public override int Read(Span<byte> buffer) => throw new IOException("cut off");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => throw new IOException("cut off");
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken token) => throw new IOException("cut off");
    }

    [Fact]
    public async Task DownloadsAndTheOtherRequestsShareTheSuspicion()
    {
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: false));
        await Fetch(1);
        await Assert.ThrowsAsync<HttpRequestException>(() => Download(2, later: false));
        // paused at once, then the usual waits for a slow-down
        Assert.Contains(TimeSpan.FromSeconds(30), _delays);
    }

    [Fact]
    public async Task LocalServerUsesTheLastCaptureAndDoesNotPauseForOneBrokenLevel()
    {
        using var http = new HttpClient(new Handler(Send));
        var fetcher = new WaybackCourseFetcher(http, new PreviewArchiveBudget(_policy));
        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: true));
        Capture(Last, File_(Last));
        Assert.Equal([1, 2, 3], await fetcher.FetchAsync(1095620, Url(1095620), true, CancellationToken.None));

        Capture(First, Error(HttpStatusCode.ServiceUnavailable, archived: false));
        Assert.Null(await fetcher.FetchAsync(1, Url(1), true, CancellationToken.None));
        Assert.False(Paused);
        Assert.Null(await fetcher.FetchAsync(2, Url(2), true, CancellationToken.None));
        Assert.True(Paused);
    }
}
