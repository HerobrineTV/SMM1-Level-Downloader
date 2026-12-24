using System.Net.Http.Json;
using System.Text.Json;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Services;

public sealed class LevelApiClient
{
    private const string AnalyticsApi = "https://api.bobac-analytics.com/smm1";
    private readonly HttpClient _httpClient = new();

    public async Task<IReadOnlyList<LevelInfo>> SearchAsync(
        AppSettings settings,
        string phrase,
        int page,
        CancellationToken cancellationToken,
        SearchFilters? filters = null)
    {
        return (await SearchPageAsync(settings, phrase, page, cancellationToken, filters)).Levels;
    }

    /// <summary>One page of search results and whether there is another one.</summary>
    public async Task<SearchPage> SearchPageAsync(
        AppSettings settings,
        string phrase,
        int page,
        CancellationToken cancellationToken,
        SearchFilters? filters = null)
    {
        var search = phrase.Trim();
        if (settings.SearchParams.LevelID &&
            !long.TryParse(search, out _) &&
            !settings.SearchParams.LevelName &&
            !settings.SearchParams.CreatorName &&
            !settings.SearchParams.CreatorID)
        {
            search = LevelCode.TryParse(search)?.ToString() ?? search;
        }

        var api = settings.ApiLink.TrimEnd('/');
        var url = $"{api}/searchLevels/{Uri.EscapeDataString(search)}/{page}" +
                  $"?coursename={(settings.SearchParams.LevelName ? 1 : 0)}" +
                  $"&courseid={(settings.SearchParams.LevelID ? 1 : 0)}" +
                  $"&creatorname={(settings.SearchParams.CreatorName ? 1 : 0)}" +
                  $"&creatorid={(settings.SearchParams.CreatorID ? 1 : 0)}" +
                  // Every search is exact now; the new API ignores this, the old one still needs it.
                  "&searchexact=1";
        var filterQuery = filters?.ToQueryString();
        if (!string.IsNullOrEmpty(filterQuery))
        {
            url += "&" + filterQuery;
        }

        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        var levels = await response.Content.ReadFromJsonAsync<List<LevelInfo>>(cancellationToken) ?? [];
        // Servers without the header: a page with results may have a successor.
        var hasMore = response.Headers.TryGetValues("X-Has-More", out var values) &&
                      bool.TryParse(values.FirstOrDefault(), out var value)
            ? value
            : levels.Count > 0;
        return new SearchPage(levels, hasMore);
    }

    public Task<IReadOnlyList<LevelInfo>> SearchCreatorAsync(
        AppSettings settings,
        string creatorName,
        int page,
        CancellationToken cancellationToken)
    {
        var creatorSettings = new AppSettings
        {
            ApiLink = settings.ApiLink,
            SearchParams = new SearchParams
            {
                CreatorName = true
            }
        };

        return SearchAsync(creatorSettings, creatorName, page, cancellationToken);
    }

    /// <summary>
    /// Levels where <paramref name="nnid"/> holds the world record (20 per page).
    /// Returns null when the server does not offer the endpoint yet (HTTP 404).
    /// </summary>
    public async Task<IReadOnlyList<LevelInfo>?> SearchWorldRecordsAsync(
        AppSettings settings,
        string nnid,
        int page,
        CancellationToken cancellationToken)
    {
        var api = settings.ApiLink.TrimEnd('/');
        var url = $"{api}/worldRecords/{Uri.EscapeDataString(nnid.Trim())}/{page}";
        using var response = await _httpClient.GetAsync(url, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound &&
            response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<LevelInfo>>(cancellationToken) ?? [];
    }

    /// <summary>Looks a level up in the full level index by its id (works for levels nobody downloaded yet).</summary>
    public async Task<LevelInfo?> FindLevelByIdAsync(AppSettings settings, long levelId, CancellationToken cancellationToken)
    {
        var lookupSettings = new AppSettings
        {
            ApiLink = settings.ApiLink,
            SearchParams = new SearchParams { LevelID = true }
        };
        var results = await SearchAsync(lookupSettings, levelId.ToString(System.Globalization.CultureInfo.InvariantCulture), 1, cancellationToken);
        return results.FirstOrDefault(level => level.LevelId == levelId);
    }

    public async Task<LevelInfo?> GetLevelAsync(
        AppSettings settings,
        long levelId,
        CancellationToken cancellationToken)
    {
        var api = settings.ApiLink.TrimEnd('/');
        var url = $"{api}/level/{levelId}";
        await using var stream = await _httpClient.GetStreamAsync(url, cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        return root.ValueKind switch
        {
            JsonValueKind.Object => root.Deserialize<LevelInfo>(JsonStore.JsonOptions),
            JsonValueKind.Array when root.GetArrayLength() > 0 => root[0].Deserialize<LevelInfo>(JsonStore.JsonOptions),
            _ => null
        };
    }

    /// <summary>Up to <paramref name="count"/> random levels (1 to 20) that match the filters.</summary>
    public async Task<IReadOnlyList<LevelInfo>> RandomAsync(
        AppSettings settings,
        CancellationToken cancellationToken,
        SearchFilters? filters = null,
        int count = 1)
    {
        var api = settings.ApiLink.TrimEnd('/');
        var filterQuery = "";
        if (filters?.HasRangeFilter == true)
        {
            // Random levels have no order, only the filters are sent.
            var rangeOnly = filters.Clone();
            rangeOnly.OrderBy = "entry";
            rangeOnly.OrderDirection = "desc";
            filterQuery = rangeOnly.ToQueryString();
        }

        var randomUrl = $"{api}/randomLevels?count={Math.Clamp(count, 1, 20)}" +
                        (filterQuery.Length > 0 ? "&" + filterQuery : "");
        using (var response = await _httpClient.GetAsync(randomUrl, cancellationToken))
        {
            if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<List<LevelInfo>>(cancellationToken) ?? [];
            }
        }

        // Older servers only know the endpoint for a single random level.
        var url = $"{api}/searchRandomLevels/{Random.Shared.Next(18118278)}" +
                  (filterQuery.Length > 0 ? "?" + filterQuery : "");
        await using var stream = await _httpClient.GetStreamAsync(url, cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        // The API answers {"error":"No Random Level Found!"} when nothing matches.
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.Deserialize<List<LevelInfo>>(JsonStore.JsonOptions) ?? []
            : [];
    }

    /// <summary>How far the level database is filled (GET /crawlprogress). Null if the server has no answer.</summary>
    public async Task<CrawlProgress?> GetCrawlProgressAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var url = $"{settings.ApiLink.TrimEnd('/')}/crawlprogress";
        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<CrawlProgress>(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    public Task RegisterFirstStartAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        return RegisterAnalyticsEventAsync($"{AnalyticsApi}/firststart", cancellationToken);
    }

    public Task RegisterLevelDownloadAsync(AppSettings settings, long levelId, CancellationToken cancellationToken)
    {
        return RegisterAnalyticsEventAsync($"{AnalyticsApi}/countdownload/{levelId}", cancellationToken);
    }

    private async Task RegisterAnalyticsEventAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

public sealed record SearchPage(IReadOnlyList<LevelInfo> Levels, bool HasMore);

public sealed record CrawlProgress(
    [property: System.Text.Json.Serialization.JsonPropertyName("TotalLevels")] long TotalLevels,
    [property: System.Text.Json.Serialization.JsonPropertyName("Processed")] long Processed,
    [property: System.Text.Json.Serialization.JsonPropertyName("PercentDone")] double PercentDone);
