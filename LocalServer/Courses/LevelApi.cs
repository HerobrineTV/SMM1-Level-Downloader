using System.Globalization;
using System.Net;
using System.Text;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>Filters the server uses for random levels (percent values, as the API expects them).</summary>
public sealed record LevelFilter(double? MinClearRate = null, double? MaxClearRate = null, int? MinClears = null, int? MinStars = null, bool HasCourseFile = false, DateTime? UploadTo = null)
{
    /// <summary>Levels of one 100 Mario difficulty, by fail rate as the game defines it, cleared at least once.</summary>
    public static LevelFilter ForDifficulty(int difficulty) => difficulty switch
    {
        0 => new LevelFilter(MinClearRate: 65, MinClears: 1),
        1 => new LevelFilter(MinClearRate: 25, MaxClearRate: 65, MinClears: 1),
        2 => new LevelFilter(MinClearRate: 4, MaxClearRate: 25, MinClears: 1),
        _ => new LevelFilter(MinClearRate: 0, MaxClearRate: 4, MinClears: 1)
    };

    public string ToQuery()
    {
        var parts = new List<string>();
        if (MinClearRate is { } a) parts.Add("minclearrate=" + a.ToString(CultureInfo.InvariantCulture));
        if (MaxClearRate is { } b) parts.Add("maxclearrate=" + b.ToString(CultureInfo.InvariantCulture));
        if (MinClears is { } c) parts.Add("minclears=" + c.ToString(CultureInfo.InvariantCulture));
        if (MinStars is { } d) parts.Add("minstars=" + d.ToString(CultureInfo.InvariantCulture));
        if (HasCourseFile) parts.Add("hascoursefile=1");
        if (UploadTo is { } to) parts.Add("uploadto=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return string.Join('&', parts);
    }
}

/// <summary>
/// Client for the SMM1 level API (api.bobac-analytics.com). Requests go through a budget well below
/// the API's own limits, so the server never competes with the app or other users.
/// </summary>
public sealed class LevelApi
{
    public const string DefaultBaseUrl = "https://api.bobac-analytics.com/smm1";

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly RateBudget _budget;
    private long _totalLevels;
    private bool _noRandomLevelsEndpoint;
    private DateTime _totalLevelsAt;

    public LevelApi(HttpClient http, string? baseUrl = null, RateBudget? budget = null)
    {
        _http = http;
        _baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
        // The API allows 100 searches per minute per address; the server stays at 30 and keeps 10 for the console's own requests.
        _budget = budget ?? new RateBudget(30, 10);
    }

    public Task<ApiLevel?> GetLevelAsync(long id, CancellationToken token) =>
        FirstAsync($"{_baseUrl}/level/{id}", priority: true, token);

    /// <summary>A level with both stored course data members (main and sub area, ASH0, Base64).</summary>
    public Task<ApiLevel?> GetLevelWithFilesAsync(long id, CancellationToken token) =>
        FirstAsync($"{_baseUrl}/level/{id}?files=1", priority: true, token);

    /// <summary>One random level matching the filter (the API returns a single level per call).</summary>
    public async Task<ApiLevel?> RandomLevelAsync(LevelFilter filter, CancellationToken token)
    {
        var total = await TotalLevelsAsync(token);
        var start = Random.Shared.NextInt64(1, Math.Max(2, total));
        var query = filter.ToQuery();
        if (query.Length == 0) query = "minclears=0";
        return await FirstAsync($"{_baseUrl}/searchRandomLevels/{start}?{query}", priority: false, token);
    }

    /// <summary>
    /// Up to <paramref name="count"/> random levels matching the filter in one request (/randomLevels).
    /// Falls back to one level per call while the API does not offer that endpoint yet.
    /// </summary>
    public async Task<List<ApiLevel>> RandomLevelsAsync(LevelFilter filter, int count, CancellationToken token)
    {
        if (!_noRandomLevelsEndpoint)
        {
            var query = filter.ToQuery();
            var url = $"{_baseUrl}/randomLevels?count={Math.Clamp(count, 1, 20)}" + (query.Length > 0 ? "&" + query : "");
            var (status, text) = await GetAsync(url, priority: false, token);
            if (status == HttpStatusCode.NotFound && (text == null || !text.TrimStart().StartsWith('[')))
            {
                _noRandomLevelsEndpoint = true;
            }
            else
            {
                return text == null ? [] : ApiLevel.ListFromJson(text);
            }
        }

        // Older API: the course file filter is not known there.
        var level = await RandomLevelAsync(filter with { HasCourseFile = false }, token);
        return level == null ? [] : [level];
    }

    /// <summary>Levels by name, creator or id (the app's search), for the "show in game" list.</summary>
    public async Task<List<ApiLevel>> SearchAsync(string phrase, string mode, int page, CancellationToken token)
    {
        var flags = mode switch
        {
            "creator" => "creatorname=1",
            "creatorid" => "creatorid=1",
            "id" => "courseid=1",
            _ => "coursename=1"
        };
        var text = await GetStringAsync($"{_baseUrl}/searchLevels/{Uri.EscapeDataString(phrase)}/{Math.Max(1, page)}?{flags}", true, token);
        return text == null ? [] : ApiLevel.ListFromJson(text);
    }

    private async Task<long> TotalLevelsAsync(CancellationToken token)
    {
        if (_totalLevels > 0 && DateTime.UtcNow - _totalLevelsAt < TimeSpan.FromHours(6)) return _totalLevels;
        var text = await GetStringAsync($"{_baseUrl}/totallevels", false, token);
        var digits = new StringBuilder();
        foreach (var c in text ?? "")
        {
            if (char.IsDigit(c)) digits.Append(c);
            else if (digits.Length > 0) break;
        }
        _totalLevels = long.TryParse(digits.ToString(), out var total) && total > 0 ? total : 10_000_000;
        _totalLevelsAt = DateTime.UtcNow;
        return _totalLevels;
    }

    private async Task<ApiLevel?> FirstAsync(string url, bool priority, CancellationToken token)
    {
        var text = await GetStringAsync(url, priority, token);
        return text == null ? null : ApiLevel.ListFromJson(text).FirstOrDefault();
    }

    private async Task<string?> GetStringAsync(string url, bool priority, CancellationToken token)
    {
        var (status, text) = await GetAsync(url, priority, token);
        return status == HttpStatusCode.OK ? text : null;
    }

    private async Task<(HttpStatusCode Status, string? Text)> GetAsync(string url, bool priority, CancellationToken token)
    {
        await _budget.WaitAsync(priority, token);
        using var response = await _http.GetAsync(url, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            _budget.CoolDown(TimeSpan.FromMinutes(1));
            return (response.StatusCode, null);
        }
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound) return (response.StatusCode, null);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(token));
    }
}
