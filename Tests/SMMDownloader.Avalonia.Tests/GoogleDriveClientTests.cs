using System.Net;
using System.Net.Sockets;
using System.Text;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

public sealed class GoogleDriveClientTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("smm-drive-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class FakeGoogle : HttpMessageHandler
    {
        public readonly MemoryStream Stored = new();
        public readonly List<string> Trashed = [];
        public int Failures;
        public bool RejectSignIn;
        public string Files = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("/token"))
            {
                return RejectSignIn
                    ? Json("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest)
                    : Json("""{"access_token":"a","expires_in":3600}""");
            }

            if (request.Method == HttpMethod.Get)
            {
                return Json(url.Contains("in%20parents") ? $$"""{"files":[{{Files}}]}""" : """{"files":[{"id":"folder"}]}""");
            }

            if (request.Method == HttpMethod.Patch)
            {
                Trashed.Add(request.RequestUri.Segments[^1]);
                return Json("{}");
            }

            if (request.Method == HttpMethod.Post)
            {
                var opened = Json("{}");
                opened.Headers.Location = new Uri("https://upload.example/session");
                return opened;
            }

            // PUT: half of the first failing chunk arrives before the connection breaks
            var range = request.Content!.Headers.ContentRange!;
            var bytes = await request.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 0)
            {
                Assert.Equal(Stored.Length, range.From);
                if (Failures > 0)
                {
                    Failures--;
                    Stored.Write(bytes, 0, bytes.Length / 2);
                    throw new HttpRequestException("connection lost");
                }

                Stored.Write(bytes);
            }

            if (Stored.Length == range.Length)
            {
                return Json("{}");
            }

            var more = new HttpResponseMessage(HttpStatusCode.PermanentRedirect);
            if (Stored.Length > 0)
            {
                more.Headers.TryAddWithoutValidation("Range", $"bytes=0-{Stored.Length - 1}");
            }

            return more;
        }

        private static HttpResponseMessage Json(string text, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }

    private GoogleDriveClient Create(FakeGoogle google)
    {
        var store = new GoogleSignInStore(_root);
        store.Save(new GoogleSignIn("refresh", "a@example.com"));
        return new GoogleDriveClient(new GoogleOAuthClient("id", "secret"), store, google, (_, _) => Task.CompletedTask);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task UploadContinuesAfterALostConnection(int failures)
    {
        var content = new byte[20 * 1024 * 1024 + 17];
        new Random(1).NextBytes(content);
        var path = Path.Combine(_root, "b.zip");
        await File.WriteAllBytesAsync(path, content);
        var google = new FakeGoogle { Failures = failures };
        using var client = Create(google);

        await client.UploadAsync(path, "device", null, CancellationToken.None);

        Assert.True(content.AsSpan().SequenceEqual(google.Stored.ToArray()));
    }

    [Fact]
    public async Task PruneTrashesOnlyTheOldest()
    {
        var google = new FakeGoogle
        {
            Files = """
                {"id":"old","name":"SMM1-Backup_2026-12-01_10-00-00.zip","size":"5"},
                {"id":"new","name":"SMM1-Backup_2026-12-03_10-00-00.zip","size":"5"},
                {"id":"foreign","name":"notes.zip","size":"5"}
                """
        };
        using var client = Create(google);

        Assert.Equal(1, await client.PruneAsync("device", 1, CancellationToken.None));
        Assert.Equal(["old"], google.Trashed);
    }

    [Fact]
    public async Task AWithdrawnSignInIsForgotten()
    {
        using var client = Create(new FakeGoogle { RejectSignIn = true });
        Assert.Equal("a@example.com", client.Email);

        await Assert.ThrowsAsync<GoogleSignInExpiredException>(() => client.ListBackupsAsync(null, CancellationToken.None));

        Assert.False(client.IsSignedIn);
        Assert.Null(new GoogleSignInStore(_root).Load());
    }

    [Fact]
    public async Task OnlyTheAnswerWithOurStateIsAccepted()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            var waiting = GoogleDriveClient.WaitForCodeAsync(listener, "mine", "done", CancellationToken.None);
            using var http = new HttpClient();
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(address + "?state=other&code=bad")).StatusCode);
            Assert.False(waiting.IsCompleted);
            Assert.Equal("done", await http.GetStringAsync(address + "?state=mine&code=4%2Fabc"));
            Assert.Equal("4/abc", await waiting);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void SignInAsksOnlyForTheAppsOwnFiles()
    {
        var url = GoogleDriveClient.BuildSignInUrl("id", "http://127.0.0.1:1/", "verifier", "state");
        Assert.Contains("scope=" + Uri.EscapeDataString("https://www.googleapis.com/auth/drive.file") + "&", url);
        Assert.Contains("code_challenge_method=S256", url);
    }
}
