using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SMMDownloader.Avalonia.Services.Contribution;

public sealed record ContributionLease(
    [property: JsonPropertyName("levelid")] long LevelId,
    [property: JsonPropertyName("leaseId")] string LeaseId,
    [property: JsonPropertyName("purpose")] string Purpose,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset? ExpiresAt);

public sealed record LeaseResponse(
    [property: JsonPropertyName("leases")] List<ContributionLease>? Leases,
    [property: JsonPropertyName("retryAfterSec")] int? RetryAfterSec,
    [property: JsonPropertyName("pausedUntil")] DateTimeOffset? PausedUntil);

public sealed record ContributionStats(
    [property: JsonPropertyName("accepted")] int Accepted,
    [property: JsonPropertyName("verified")] int Verified,
    [property: JsonPropertyName("notArchived")] int NotArchived,
    [property: JsonPropertyName("rejected")] int Rejected,
    [property: JsonPropertyName("pausedUntil")] DateTimeOffset? PausedUntil);

public enum ContributionCallStatus
{
    Ok,
    /// <summary>Token unknown: register again.</summary>
    Unauthorized,
    /// <summary>This installation is blocked; <see cref="ContributionResult{T}.Message"/> has the reason.</summary>
    Banned,
    /// <summary>Too fast; wait <see cref="ContributionResult{T}.RetryAfter"/>.</summary>
    TooFast,
    /// <summary>The upload was checked and not accepted.</summary>
    Rejected,
    /// <summary>The lease ran out or was given to someone else.</summary>
    LeaseGone,
    /// <summary>The server does not offer contributions (yet).</summary>
    NotOffered,
    Failed
}

public sealed record ContributionResult<T>(ContributionCallStatus Status, T? Value = default, string? Message = null, TimeSpan? RetryAfter = null);

/// <summary>Talks to /contrib on the level API. Every request names the app and its version.</summary>
public interface IContributionApi
{
    Task<ContributionResult<(string InstanceId, string Token)>> RegisterAsync(string machineHash, string? instanceId, string? token, CancellationToken ct);
    Task<ContributionResult<LeaseResponse>> LeaseAsync(string instanceId, string token, int count, CancellationToken ct);
    Task<ContributionResult<string>> UploadAsync(string instanceId, string token, string leaseId, byte[] packed, CancellationToken ct);
    Task<ContributionResult<string>> SubmitAsync(string instanceId, string token, long levelId, byte[] packed, CancellationToken ct);
    Task<ContributionResult<string>> ReportAsync(string instanceId, string token, string leaseId, string status, CancellationToken ct);
    Task<ContributionResult<ContributionStats>> StatsAsync(string instanceId, string token, CancellationToken ct);
}

public sealed class ContributionClient : IContributionApi
{
    private readonly HttpClient _http;
    private readonly Func<string> _apiBase;
    private readonly string _appVersion;

    public ContributionClient(Func<string> apiBase, string appVersion, HttpMessageHandler? handler = null)
    {
        _apiBase = apiBase;
        _appVersion = appVersion;
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SMM1-Level-Downloader", appVersion.Replace(' ', '_')));
    }

    private string Url(string path) => _apiBase().TrimEnd('/') + "/contrib/" + path;

    public Task<ContributionResult<(string InstanceId, string Token)>> RegisterAsync(string machineHash, string? instanceId, string? token, CancellationToken ct) =>
        SendAsync<(string, string)>(HttpMethod.Post, "register", null, JsonContent.Create(new
        {
            machineHash,
            instanceId = string.IsNullOrEmpty(instanceId) ? null : instanceId,
            token = string.IsNullOrEmpty(token) ? null : token,
            appVersion = _appVersion,
            platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "other"
        }), json => (json.GetProperty("instanceId").GetString()!, json.GetProperty("token").GetString()!), ct);

    public Task<ContributionResult<LeaseResponse>> LeaseAsync(string instanceId, string token, int count, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "lease", (instanceId, token), JsonContent.Create(new { count }),
            json => json.Deserialize<LeaseResponse>()!, ct);

    public Task<ContributionResult<string>> UploadAsync(string instanceId, string token, string leaseId, byte[] packed, CancellationToken ct)
    {
        var content = new ByteArrayContent(packed);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return SendAsync(HttpMethod.Post, $"upload/{Uri.EscapeDataString(leaseId)}", (instanceId, token), content,
            json => json.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "", ct);
    }

    public Task<ContributionResult<string>> SubmitAsync(string instanceId, string token, long levelId, byte[] packed, CancellationToken ct)
    {
        var content = new ByteArrayContent(packed);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return SendAsync(HttpMethod.Post, $"submit/{levelId}", (instanceId, token), content,
            json => json.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "", ct);
    }

    public Task<ContributionResult<string>> ReportAsync(string instanceId, string token, string leaseId, string status, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"report/{Uri.EscapeDataString(leaseId)}", (instanceId, token), JsonContent.Create(new { status }),
            json => json.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "", ct);

    public Task<ContributionResult<ContributionStats>> StatsAsync(string instanceId, string token, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "me", (instanceId, token), null, json => json.Deserialize<ContributionStats>()!, ct);

    private async Task<ContributionResult<T>> SendAsync<T>(HttpMethod method, string path, (string Id, string Token)? auth,
        HttpContent? content, Func<JsonElement, T> read, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Url(path)) { Content = content };
        if (auth is { } a)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", $"{a.Id}.{a.Token}");
        }

        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonElement? json = null;
            if (response.Content.Headers.ContentType?.MediaType == "application/json" && body.Length > 0)
            {
                try
                {
                    json = JsonDocument.Parse(body).RootElement.Clone();
                }
                catch (JsonException)
                {
                }
            }

            string? Field(string name) => json is { ValueKind: JsonValueKind.Object } j && j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            TimeSpan? retry = json is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("retryAfterSec", out var ra) && ra.TryGetInt32(out var sec)
                ? TimeSpan.FromSeconds(sec)
                : response.Headers.RetryAfter?.Delta;

            switch (response.StatusCode)
            {
                case HttpStatusCode.OK when json is { } ok:
                    return new ContributionResult<T>(ContributionCallStatus.Ok, read(ok), null, retry);
                case HttpStatusCode.Unauthorized:
                    return new ContributionResult<T>(ContributionCallStatus.Unauthorized, Message: Field("error"));
                case HttpStatusCode.Forbidden:
                    return new ContributionResult<T>(ContributionCallStatus.Banned, Message: Field("reason") ?? Field("error"));
                case HttpStatusCode.TooManyRequests:
                    return new ContributionResult<T>(ContributionCallStatus.TooFast, Message: Field("error"), RetryAfter: retry ?? TimeSpan.FromMinutes(1));
                case HttpStatusCode.UnprocessableEntity:
                    return new ContributionResult<T>(ContributionCallStatus.Rejected, Message: Field("reason"));
                case HttpStatusCode.NotFound when json != null && path.Contains('/'):
                case HttpStatusCode.Gone:
                    return new ContributionResult<T>(ContributionCallStatus.LeaseGone, Message: Field("error"));
                case HttpStatusCode.NotFound:
                case HttpStatusCode.ServiceUnavailable:
                    return new ContributionResult<T>(ContributionCallStatus.NotOffered, Message: Field("error"));
                default:
                    return new ContributionResult<T>(ContributionCallStatus.Failed, Message: $"HTTP {(int)response.StatusCode}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ContributionResult<T>(ContributionCallStatus.Failed, Message: "timeout");
        }
        catch (HttpRequestException ex)
        {
            return new ContributionResult<T>(ContributionCallStatus.Failed, Message: ex.Message);
        }
    }
}
