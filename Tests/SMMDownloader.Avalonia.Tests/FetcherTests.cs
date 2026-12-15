using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Tests;

public class FetcherTests
{
    internal const long LevelId = 31769130;
    internal const string Url = "https://d2sno3mhmk1ekx.cloudfront.net/10.WUP_AMAJ_datastore/ds/1/data/00031769130-00001?Expires=1624393793&Signature=abc~DEF-ghi_&Key-Pair-Id=APKA";
    private const string Stamp = "20210622204953";

    internal static ArchiveTarget Target(long id = LevelId, string url = Url) => ArchiveTarget.TryCreate(id, url)!;

    [Fact]
    public void ArchiveTargetIsBoundToRetrievalIdAndSignedQuery()
    {
        Assert.NotNull(ArchiveTarget.TryCreate(LevelId, Url));
        Assert.Null(ArchiveTarget.TryCreate(LevelId + 1, Url));
        Assert.Null(ArchiveTarget.TryCreate(LevelId, Url.Replace("d2sno3mhmk1ekx", "evil")));
        Assert.Null(ArchiveTarget.TryCreate(LevelId, Url + "#frag"));
        Assert.Null(ArchiveTarget.TryCreate(LevelId, Url + "&x=<script>"));
        Assert.Null(ArchiveTarget.TryCreate(0, Url));
        Assert.Equal(Url, ArchiveTarget.TryCreate(LevelId, Url)!.Url);
    }

    [Fact]
    public void OnlyTheTwoWaybackRoutesAreApproved()
    {
        Assert.NotNull(WaybackPreviewFetcher.ApprovedRequest("https://web.archive.org/__wb/sparkline?output=json&url=x&collection=web"));
        Assert.NotNull(WaybackPreviewFetcher.ApprovedRequest($"https://web.archive.org/web/{Stamp}if_/{Url}"));
        Assert.Null(WaybackPreviewFetcher.ApprovedRequest($"http://web.archive.org/web/{Stamp}if_/{Url}"));
        Assert.Null(WaybackPreviewFetcher.ApprovedRequest($"https://archive.org/web/{Stamp}if_/{Url}"));
        Assert.Null(WaybackPreviewFetcher.ApprovedRequest($"https://web.archive.org/web/{Stamp}/{Url}"));
        Assert.Null(WaybackPreviewFetcher.ApprovedRequest($"https://user@web.archive.org/web/{Stamp}if_/{Url}"));
        Assert.Null(WaybackPreviewFetcher.ApprovedRequest(Url));
    }

    [Fact]
    public async Task SuccessfulChainUsesOneLocatorAndOneReplay()
    {
        var raw = SyntheticCourse.Package();
        var transport = new FakeTransport(raw);
        var traffic = new PreviewTraffic();

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), traffic, CancellationToken.None);

        Assert.Equal(FetchOutcome.Captured, result.Outcome);
        Assert.Equal(raw, result.Capture!.Raw);
        Assert.Equal(Stamp, result.Capture.Timestamp);
        Assert.Equal(2, traffic.Sends);
        Assert.Equal(transport.LocatorBody.Length + raw.Length, traffic.Bytes);
        Assert.Equal(2, transport.Requests.Count);
        Assert.StartsWith("https://web.archive.org/__wb/sparkline?", transport.Requests[0]);
        Assert.Equal($"https://web.archive.org/web/{Stamp}if_/{Url}", transport.Requests[1]);
    }

    [Fact]
    public async Task MissingCaptureEndsAfterLocator()
    {
        var transport = new FakeTransport([]) { LocatorBody = """{"first_ts":null,"last_ts":null}"""u8.ToArray() };
        var traffic = new PreviewTraffic();

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), traffic, CancellationToken.None);

        Assert.Equal(FetchOutcome.Missing, result.Outcome);
        Assert.Equal(1, traffic.Sends);
    }

    [Theory]
    [InlineData("""{"first_ts":"2021"}""")]
    [InlineData("""{"first_ts":"20211322204953"}""")]
    [InlineData("""{"first_ts":"20210622204953","FIRST_TS":"20210622204953"}""")]
    [InlineData("""{"first_ts":20210622204953}""")]
    [InlineData("""{"first_ts":"20210622204953"} trailing""")]
    public async Task InvalidLocatorIsRejected(string body)
    {
        var transport = new FakeTransport(SyntheticCourse.Package()) { LocatorBody = Encoding.UTF8.GetBytes(body) };

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), new PreviewTraffic(), CancellationToken.None);

        Assert.NotEqual(FetchOutcome.Captured, result.Outcome);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task RedirectedReplayIsRefused()
    {
        var transport = new FakeTransport(SyntheticCourse.Package()) { ReplayStatus = HttpStatusCode.Found };

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), new PreviewTraffic(), CancellationToken.None);

        Assert.Equal(FetchOutcome.InvalidResponse, result.Outcome);
        Assert.Equal(2, transport.Requests.Count);
    }

    [Fact]
    public async Task MementoMismatchIsRejected()
    {
        var transport = new FakeTransport(SyntheticCourse.Package()) { MementoOverride = "Wed, 23 Jun 2021 20:49:53 GMT" };

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), new PreviewTraffic(), CancellationToken.None);

        Assert.Equal(FetchOutcome.InvalidResponse, result.Outcome);
    }

    [Fact]
    public async Task OversizedReplayIsCutOffAndCharged()
    {
        var transport = new FakeTransport(new byte[WaybackPreviewFetcher.ReplayLimit + 50_000]) { OmitContentLength = true };
        var traffic = new PreviewTraffic();

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), traffic, CancellationToken.None);

        Assert.Equal(FetchOutcome.InvalidResponse, result.Outcome);
        Assert.Equal(transport.LocatorBody.Length + WaybackPreviewFetcher.ReplayLimit + 1, traffic.Bytes);
    }

    [Fact]
    public async Task RateLimitRecordsRetryAfter()
    {
        var transport = new FakeTransport([]) { LocatorStatus = (HttpStatusCode)429, RetryAfter = TimeSpan.FromSeconds(90) };
        var traffic = new PreviewTraffic();

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), traffic, CancellationToken.None);

        Assert.Equal(FetchOutcome.RateLimited, result.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(90), traffic.RetryAfter!.Delta);
        Assert.Equal(1, traffic.Sends);
    }

    [Fact]
    public async Task CancellationIsReportedAsCancelled()
    {
        using var cts = new CancellationTokenSource();
        var transport = new FakeTransport(SyntheticCourse.Package()) { OnLocator = () => cts.Cancel() };

        var result = await new WaybackPreviewFetcher(transport.SendAsync).FetchAsync(Target(), new PreviewTraffic(), cts.Token);

        Assert.Equal(FetchOutcome.Cancelled, result.Outcome);
    }

    internal sealed class FakeTransport(byte[] replayBody)
    {
        public List<string> Requests { get; } = [];
        public byte[] LocatorBody { get; set; } = Encoding.UTF8.GetBytes($$"""{"years":{},"first_ts":"{{Stamp}}","last_ts":"{{Stamp}}"}""");
        public HttpStatusCode LocatorStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode ReplayStatus { get; set; } = HttpStatusCode.OK;
        public string? MementoOverride { get; set; }
        public TimeSpan? RetryAfter { get; set; }
        public bool OmitContentLength { get; set; }
        public Action? OnLocator { get; set; }

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var url = request.RequestUri!.OriginalString;
            Requests.Add(url);
            var locator = url.Contains("/__wb/sparkline", StringComparison.Ordinal);
            if (locator)
            {
                OnLocator?.Invoke();
            }

            var response = new HttpResponseMessage(locator ? LocatorStatus : ReplayStatus) { RequestMessage = request };
            if (RetryAfter is { } delay)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
            }

            var body = locator ? LocatorBody : replayBody;
            HttpContent content = OmitContentLength ? new StreamContent(new UnknownLengthStream(body)) : new ByteArrayContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue(locator ? "application/json" : "application/octet-stream");
            response.Content = content;
            if (!locator)
            {
                response.Headers.TryAddWithoutValidation("Memento-Datetime", MementoOverride ?? "Tue, 22 Jun 2021 20:49:53 GMT");
            }

            return Task.FromResult(response);
        }
    }

    private sealed class UnknownLengthStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
