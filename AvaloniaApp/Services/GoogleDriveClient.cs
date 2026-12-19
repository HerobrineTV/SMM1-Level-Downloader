using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SMMDownloader.Avalonia.Services;

/// <summary>A backup file in the app's Google Drive folder.</summary>
public sealed record DriveBackup(string Id, string Name, long Size);

/// <summary>
/// Uploads, lists, downloads and trashes backups in the user's Google Drive. Uses only the drive.file permission, so it
/// sees nothing but the files this app created. Sign-in runs in the user's browser (loopback redirect with PKCE).
/// </summary>
public sealed class GoogleDriveClient : IDisposable
{
    public const string Scope = "https://www.googleapis.com/auth/drive.file";
    public const string FolderName = "SMM1 Level Downloader Backups";
    private const string FolderMimeType = "application/vnd.google-apps.folder";
    private const string DeviceProperty = "device";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string FilesUrl = "https://www.googleapis.com/drive/v3/files";
    private const int ChunkSize = 8 * 1024 * 1024; // must be a multiple of 256 KB
    private const int MaxAttempts = 4;

    private readonly GoogleOAuthClient _client;
    private readonly GoogleSignInStore _store;
    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private GoogleSignIn? _signIn;
    private string? _accessToken;
    private DateTime _accessTokenUntilUtc;

    public GoogleDriveClient(
        GoogleOAuthClient client,
        GoogleSignInStore store,
        HttpMessageHandler? handler = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _client = client;
        _store = store;
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromMinutes(10); // one 8 MB chunk on a slow line
        _delay = delay ?? Task.Delay;
        _signIn = store.Load();
    }

    public bool IsSignedIn => _signIn != null;

    public string? Email => _signIn?.Email;

    public void Dispose() => _http.Dispose();

    /// <summary>Opens Google's sign-in page and waits for the answer. Throws when the user refuses.</summary>
    public async Task SignInAsync(Action<string> openUrl, string donePage, CancellationToken ct)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var state = Base64Url(RandomNumberGenerator.GetBytes(24));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            openUrl(BuildSignInUrl(_client.ClientId, redirect, verifier, state));
            var code = await WaitForCodeAsync(listener, state, donePage, ct).ConfigureAwait(false);

            using var answer = await PostTokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["code_verifier"] = verifier,
                ["redirect_uri"] = redirect
            }, ct).ConfigureAwait(false);
            var root = answer.RootElement;
            if (!root.TryGetProperty("scope", out var scope) || !(scope.GetString() ?? "").Split(' ').Contains(Scope))
            {
                throw new InvalidOperationException("Access to Google Drive was not allowed on the sign-in page.");
            }

            UseAccessToken(root);
            var refresh = root.GetProperty("refresh_token").GetString()!;
            _signIn = new GoogleSignIn(refresh, null);
            _signIn = new GoogleSignIn(refresh, await TryGetEmailAsync(ct).ConfigureAwait(false));
            _store.Save(_signIn);
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Forgets the sign-in here and withdraws the access at Google. Backups in the Drive stay.</summary>
    public async Task SignOutAsync(CancellationToken ct)
    {
        var token = _signIn?.RefreshToken;
        Forget();
        if (token == null)
        {
            return;
        }

        using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token });
        using var response = await _http.PostAsync("https://oauth2.googleapis.com/revoke", content, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.BadRequest) // 400 = already withdrawn
        {
            response.EnsureSuccessStatusCode();
        }
    }

    /// <summary>Uploads one backup in chunks; a dropped connection continues where it stopped.</summary>
    public async Task UploadAsync(string path, string deviceId, IProgress<double>? progress, CancellationToken ct)
    {
        var folder = await FindFolderAsync(ct).ConfigureAwait(false) ?? await CreateFolderAsync(ct).ConfigureAwait(false);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var size = file.Length;
        var session = await OpenUploadAsync(Path.GetFileName(path), folder, deviceId, size, ct).ConfigureAwait(false);

        long sent = 0;
        var failures = 0;
        var buffer = new byte[ChunkSize];
        while (true)
        {
            file.Position = sent;
            var length = await file.ReadAtLeastAsync(buffer, (int)Math.Min(ChunkSize, size - sent), throwOnEndOfStream: false, ct).ConfigureAwait(false);
            var (done, received) = await TryPutAsync(session, buffer, sent, length, size, ct).ConfigureAwait(false);
            if (!done && (received ?? 0) <= sent)
            {
                if (++failures >= MaxAttempts)
                {
                    throw new HttpRequestException("The upload to Google Drive was interrupted several times.");
                }

                await _delay(TimeSpan.FromSeconds(Math.Pow(2, failures)), ct).ConfigureAwait(false);
                // ask how much arrived
                (done, received) = await TryPutAsync(session, buffer, size, 0, size, ct).ConfigureAwait(false);
            }
            else
            {
                failures = 0;
            }

            if (done)
            {
                progress?.Report(1);
                return;
            }

            sent = received ?? sent;
            progress?.Report((double)sent / size);
        }
    }

    /// <summary>The backups in the app's Drive folder, newest first. With a device id only those of that installation.</summary>
    public async Task<IReadOnlyList<DriveBackup>> ListBackupsAsync(string? deviceId, CancellationToken ct)
    {
        if (await FindFolderAsync(ct).ConfigureAwait(false) is not { } folder)
        {
            return [];
        }

        var query = $"'{folder}' in parents and trashed = false";
        if (deviceId != null)
        {
            query += $" and appProperties has {{ key='{DeviceProperty}' and value='{deviceId}' }}";
        }

        var backups = new List<DriveBackup>();
        string? page = null;
        do
        {
            using var document = await GetJsonAsync(
                $"{FilesUrl}?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString("nextPageToken,files(id,name,size)")}&pageSize=200" +
                (page == null ? "" : $"&pageToken={Uri.EscapeDataString(page)}"), ct).ConfigureAwait(false);
            foreach (var file in document.RootElement.GetProperty("files").EnumerateArray())
            {
                var name = file.GetProperty("name").GetString() ?? "";
                if (BackupService.TryParseStamp(name) != null)
                {
                    _ = long.TryParse(file.TryGetProperty("size", out var size) ? size.GetString() : null, out var bytes);
                    backups.Add(new DriveBackup(file.GetProperty("id").GetString()!, name, bytes));
                }
            }

            page = document.RootElement.TryGetProperty("nextPageToken", out var token) ? token.GetString() : null;
        }
        while (page != null);

        return backups.OrderByDescending(backup => BackupService.TryParseStamp(backup.Name)).ToList();
    }

    public async Task DownloadAsync(DriveBackup backup, string targetPath, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{FilesUrl}/{Uri.EscapeDataString(backup.Id)}?alt=media"), ct).ConfigureAwait(false);
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[128 * 1024];
        long done = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            progress?.Report(backup.Size > 0 ? Math.Min(1, (double)done / backup.Size) : 0);
        }
    }

    /// <summary>
    /// Moves this installation's oldest backups beyond <paramref name="keep"/> to the Drive trash, where Google keeps
    /// them for 30 days. Backups of the user's other computers are left alone.
    /// </summary>
    public async Task<int> PruneAsync(string deviceId, int keep, CancellationToken ct)
    {
        var old = (await ListBackupsAsync(deviceId, ct).ConfigureAwait(false)).Skip(Math.Max(1, keep)).ToList();
        foreach (var backup in old)
        {
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Patch, $"{FilesUrl}/{Uri.EscapeDataString(backup.Id)}")
            {
                Content = JsonContent.Create(new { trashed = true })
            }, ct).ConfigureAwait(false);
        }

        return old.Count;
    }

    public static string BuildSignInUrl(string clientId, string redirect, string verifier, string state) =>
        "https://accounts.google.com/o/oauth2/v2/auth" +
        $"?client_id={Uri.EscapeDataString(clientId)}" +
        $"&redirect_uri={Uri.EscapeDataString(redirect)}" +
        "&response_type=code" +
        $"&scope={Uri.EscapeDataString(Scope)}" +
        $"&code_challenge={Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))}" +
        "&code_challenge_method=S256" +
        $"&state={Uri.EscapeDataString(state)}" +
        "&access_type=offline&prompt=consent";

    /// <summary>Waits for the browser to come back with the code; anything without our state is ignored.</summary>
    public static async Task<string> WaitForCodeAsync(TcpListener listener, string state, string donePage, CancellationToken ct)
    {
        while (true)
        {
            using var connection = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            try
            {
                // a browser may open a spare connection and never send anything on it
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var parts = (await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) ?? "").Split(' ');
                var query = parts.Length >= 2 && parts[0] == "GET" ? ParseQuery(parts[1]) : [];
                while (await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) is { Length: > 0 })
                {
                    // headers are not needed
                }

                var ours = query.GetValueOrDefault("state") == state;
                var body = Encoding.UTF8.GetBytes(ours ? donePage : "");
                var head = $"HTTP/1.1 {(ours ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\n" +
                           $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), limit.Token).ConfigureAwait(false);
                await stream.WriteAsync(body, limit.Token).ConfigureAwait(false);
                if (ours)
                {
                    return query.GetValueOrDefault("code") is { Length: > 0 } code
                        ? code
                        : throw new InvalidOperationException($"Google sign-in was not completed ({query.GetValueOrDefault("error") ?? "no code"}).");
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                // a connection that broke or stayed silent; wait for the next one
            }
        }
    }

    private static Dictionary<string, string> ParseQuery(string target)
    {
        var values = new Dictionary<string, string>();
        var start = target.IndexOf('?');
        if (start >= 0)
        {
            foreach (var pair in target[(start + 1)..].Split('&'))
            {
                var split = pair.Split('=', 2);
                values[Uri.UnescapeDataString(split[0])] = split.Length == 2 ? Uri.UnescapeDataString(split[1].Replace('+', ' ')) : "";
            }
        }

        return values;
    }

    private async Task<string?> FindFolderAsync(CancellationToken ct)
    {
        var query = $"name = '{FolderName}' and mimeType = '{FolderMimeType}' and trashed = false";
        using var document = await GetJsonAsync(
            $"{FilesUrl}?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString("files(id)")}&orderBy=createdTime&pageSize=1", ct).ConfigureAwait(false);
        var files = document.RootElement.GetProperty("files");
        return files.GetArrayLength() == 0 ? null : files[0].GetProperty("id").GetString();
    }

    private async Task<string> CreateFolderAsync(CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, FilesUrl + "?fields=id")
        {
            Content = JsonContent.Create(new { name = FolderName, mimeType = FolderMimeType })
        }, ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return document.RootElement.GetProperty("id").GetString()!;
    }

    private async Task<string?> TryGetEmailAsync(CancellationToken ct)
    {
        try
        {
            using var document = await GetJsonAsync("https://www.googleapis.com/drive/v3/about?fields=user(emailAddress)", ct).ConfigureAwait(false);
            return document.RootElement.GetProperty("user").GetProperty("emailAddress").GetString();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException)
        {
            return null; // only shown to the user
        }
    }

    private async Task<Uri> OpenUploadAsync(string name, string folder, string deviceId, long size, CancellationToken ct)
    {
        using var response = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post,
                "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&fields=id")
            {
                Content = JsonContent.Create(new
                {
                    name,
                    parents = new[] { folder },
                    appProperties = new Dictionary<string, string> { [DeviceProperty] = deviceId }
                })
            };
            request.Headers.Add("X-Upload-Content-Type", "application/zip");
            request.Headers.Add("X-Upload-Content-Length", size.ToString(CultureInfo.InvariantCulture));
            return request;
        }, ct).ConfigureAwait(false);
        return response.Headers.Location ?? throw new HttpRequestException("Google Drive did not open an upload.");
    }

    /// <summary>
    /// Sends one chunk (length 0 only asks for the state). Received is how many bytes Google has in total, or null
    /// when the connection or Google had a temporary problem. Lasting errors throw.
    /// </summary>
    private async Task<(bool Done, long? Received)> TryPutAsync(Uri session, byte[] buffer, long offset, int length, long size, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent(buffer, 0, length) };
            request.Content.Headers.ContentRange = length == 0
                ? new ContentRangeHeaderValue(size) // "bytes */size"
                : new ContentRangeHeaderValue(offset, offset + length - 1, size);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return (true, size);
            }

            if (response.StatusCode == HttpStatusCode.PermanentRedirect) // 308: more to come
            {
                return (false, ReceivedBytes(response));
            }

            if (!IsTemporary(response.StatusCode))
            {
                await ThrowForAsync(response, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when ((ex is HttpRequestException { StatusCode: null } or IOException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            // connection lost or timed out
        }

        return (false, null);
    }

    private static long ReceivedBytes(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Range", out var values) &&
        long.TryParse(values.First().Split('-').Last(), out var end)
            ? end + 1
            : 0;

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Sends with the access token; renews it once on 401 and repeats temporary errors.</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> create, CancellationToken ct)
    {
        var renewed = false;
        for (var attempt = 1; ; attempt++)
        {
            using var request = create();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetAccessTokenAsync(ct).ConfigureAwait(false));
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized && !renewed)
                {
                    renewed = true;
                    _accessToken = null;
                    continue;
                }

                if (!IsTemporary(response.StatusCode) || attempt >= MaxAttempts)
                {
                    await ThrowForAsync(response, ct).ConfigureAwait(false);
                }
            }

            await _delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct).ConfigureAwait(false);
        }
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_accessToken != null && DateTime.UtcNow < _accessTokenUntilUtc)
            {
                return _accessToken;
            }

            var signIn = _signIn ?? throw new GoogleSignInExpiredException();
            using var answer = await PostTokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = signIn.RefreshToken
            }, ct).ConfigureAwait(false);
            UseAccessToken(answer.RootElement);
            return _accessToken!;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private void UseAccessToken(JsonElement answer)
    {
        _accessToken = answer.GetProperty("access_token").GetString();
        _accessTokenUntilUtc = DateTime.UtcNow.AddSeconds(answer.GetProperty("expires_in").GetInt32() - 60);
    }

    private async Task<JsonDocument> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        form["client_id"] = _client.ClientId;
        form["client_secret"] = _client.ClientSecret;
        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync(TokenUrl, content, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return JsonDocument.Parse(text);
        }

        if (form["grant_type"] == "refresh_token" && text.Contains("invalid_grant", StringComparison.Ordinal))
        {
            Forget();
            throw new GoogleSignInExpiredException();
        }

        throw new HttpRequestException($"Google sign-in failed: {(int)response.StatusCode}", null, response.StatusCode);
    }

    private void Forget()
    {
        _signIn = null;
        _accessToken = null;
        _store.Delete();
    }

    private static async Task ThrowForAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            message = document.RootElement.GetProperty("error").GetProperty("message").GetString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // no readable reason
        }

        throw new HttpRequestException($"Google Drive: {(int)response.StatusCode} {message}".TrimEnd(), null, response.StatusCode);
    }

    private static bool IsTemporary(HttpStatusCode status) => status == HttpStatusCode.TooManyRequests || (int)status >= 500;

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
