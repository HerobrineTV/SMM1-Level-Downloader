using System.Globalization;
using System.Net;
using System.Text.Json;
using Xunit.Abstractions;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// Opt-in live check of the public level API (SMM_LIVE_API=1, optional SMM_API_BASE): every range
/// filter, every orderby option in both directions, the detail fields and the rejection of invalid
/// values. About 70 requests, at most one every 0.7 s, so it stays below the 100 per minute limit.
/// </summary>
public class LiveApiFilterTests(ITestOutputHelper output)
{
    private static readonly string BaseUrl =
        (Environment.GetEnvironmentVariable("SMM_API_BASE") ?? "https://api.bobac-analytics.com/smm1").TrimEnd('/');

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastRequest = DateTime.MinValue;

    // A name search with enough results for the filters, and a creator whose courses are already crawled
    // (some with details, some without) for the detail sorts.
    private const string NameSearch = "kaizo/1?coursename=1";
    private const string DetailSearch = "nantekool/1?creatorname=1";

    private static bool Enabled => Environment.GetEnvironmentVariable("SMM_LIVE_API") == "1";

    public static TheoryData<string, string, double, double> RangeFilters => new()
    {
        // query key, response field, bound, scale (API value -> response value)
        { "minstars", "stars", 5, 1 },
        { "maxstars", "stars", 3, 1 },
        { "minclearrate", "clearrate", 50, 0.01 },
        { "maxclearrate", "clearrate", 5, 0.01 },
        { "minattempts", "total_attempts", 100, 1 },
        { "maxattempts", "total_attempts", 20, 1 },
        { "minclears", "clears", 10, 1 },
        { "maxclears", "clears", 2, 1 },
    };

    [Theory]
    [MemberData(nameof(RangeFilters))]
    public async Task Range_filter_is_applied(string key, string field, double bound, double scale)
    {
        if (!Enabled) return;

        var rows = await GetLevelsAsync($"{NameSearch}&{key}={bound.ToString(CultureInfo.InvariantCulture)}");
        Assert.NotEmpty(rows);
        var limit = bound * scale;
        foreach (var row in rows)
        {
            var value = Number(row, field)!.Value;
            if (key.StartsWith("min", StringComparison.Ordinal))
                Assert.True(value >= limit - 1e-9, $"{field}={value} < {limit}");
            else
                Assert.True(value <= limit + 1e-9, $"{field}={value} > {limit}");
        }

        output.WriteLine($"{key}={bound}: {rows.Count} rows ok");
    }

    [Fact]
    public async Task Combined_filters_and_random_level_with_filters()
    {
        if (!Enabled) return;

        var rows = await GetLevelsAsync($"{NameSearch}&minstars=2&maxstars=50&minclearrate=10&maxclearrate=90");
        Assert.All(rows, row =>
        {
            Assert.InRange(Number(row, "stars")!.Value, 2, 50);
            Assert.InRange(Number(row, "clearrate")!.Value, 0.1 - 1e-9, 0.9 + 1e-9);
        });

        var random = await GetLevelsAsync("searchRandomLevels/5000000?minstars=10", searchPath: false);
        Assert.Single(random);
        Assert.True(Number(random[0], "stars") >= 10);
    }

    public static TheoryData<string, string?, string, bool> OrderOptions()
    {
        // orderby, field to check (null = only check the request works), search, nulls go last
        var data = new TheoryData<string, string?, string, bool>();
        void Add(string key, string? field, string search, bool nullsLast)
        {
            data.Add(key, field, search, nullsLast);
        }

        Add("entry", null, NameSearch, false);
        Add("default", null, NameSearch, false);
        Add("uploaddate", "uploadTime", NameSearch, false);
        Add("creationdate", "uploadTime", NameSearch, false);
        Add("date", "uploadTime", NameSearch, false);
        Add("clearrate", "clearrate", NameSearch, false);
        Add("stars", "stars", NameSearch, false);
        Add("attempts", "total_attempts", NameSearch, false);
        Add("totalruns", "total_attempts", NameSearch, false);
        Add("clears", "clears", NameSearch, false);
        Add("failures", "failures", NameSearch, false);
        Add("worldrecord", "world_record_ms", NameSearch, false);
        Add("downloads", "downloads", NameSearch, true);
        Add("objcount", "objcount", DetailSearch, true);
        Add("objects", "objcount", DetailSearch, true);
        Add("timelimit", "timelimit", DetailSearch, true);
        Add("gamestyle", "gamestyle", DetailSearch, true);
        Add("theme", "theme", DetailSearch, true);
        Add("coursewidth", "course_width", DetailSearch, true);
        Add("firstclear", "first_clear_ms", DetailSearch, true);
        Add("edittime", "creation_time", DetailSearch, true);
        Add("clearcheckdeaths", "clearcheck_deaths", DetailSearch, true);
        return data;
    }

    [Theory]
    [MemberData(nameof(OrderOptions))]
    public async Task Orderby_sorts_in_both_directions(string orderBy, string? field, string search, bool nullsLast)
    {
        if (!Enabled) return;

        foreach (var direction in new[] { "asc", "desc" })
        {
            var rows = await GetLevelsAsync($"{search}&orderby={orderBy}&order={direction}");
            Assert.NotEmpty(rows);
            if (field == null)
            {
                continue;
            }

            var values = rows.Select(row => SortKey(row, field)).ToList();
            var nonNull = values.Where(v => v != null).Cast<IComparable>().ToList();
            for (var i = 1; i < nonNull.Count; i++)
            {
                var cmp = nonNull[i - 1].CompareTo(nonNull[i]);
                Assert.True(direction == "asc" ? cmp <= 0 : cmp >= 0,
                    $"{orderBy} {direction}: {nonNull[i - 1]} before {nonNull[i]}");
            }

            if (nullsLast)
            {
                var firstNull = values.FindIndex(v => v == null);
                Assert.True(firstNull < 0 || values.Skip(firstNull).All(v => v == null),
                    $"{orderBy} {direction}: a value follows a missing one");
            }

            output.WriteLine($"{orderBy} {direction}: {rows.Count} rows, {nonNull.Count} with {field}");
        }
    }

    [Fact]
    public async Task Search_results_carry_the_detail_fields_and_the_course_file()
    {
        if (!Enabled) return;

        var rows = await GetLevelsAsync("1008512/1?courseid=1");
        var row = Assert.Single(rows);
        foreach (var field in new[]
                 {
                     "url", "name", "creator", "levelid", "creatorid", "clears", "failures", "total_attempts", "clearrate",
                     "uploadTime", "world_record_ms", "world_record_holder_nnid", "world_record_best_time_player_mii_data",
                     "creator_mii_data", "downloads", "stars",
                     "archive_status", "archive_status_name", "gamestyle", "theme", "timelimit", "objcount", "course_width",
                     "creation_time", "header_raw", "has_course_file", "course_data_ash", "first_clear_player_mii_data",
                 })
        {
            Assert.True(row.TryGetProperty(field, out _), $"missing field {field}");
        }

        Assert.True(row.GetProperty("has_course_file").GetBoolean());
        var ash = Convert.FromBase64String(row.GetProperty("course_data_ash").GetString()!);
        Assert.Equal("ASH0", System.Text.Encoding.ASCII.GetString(ash, 0, 4));
        Assert.Matches("^[0-9a-f]+$", row.GetProperty("header_raw").GetString()!);

        using var file = await SendAsync("coursefile/1008512");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        using var fileJson = JsonDocument.Parse(await file.Content.ReadAsStringAsync());
        Assert.True(fileJson.RootElement.GetProperty("found").GetBoolean());
        Assert.False(string.IsNullOrEmpty(fileJson.RootElement.GetProperty("course_data_sub_ash").GetString()));
    }

    [Theory]
    [InlineData("minstars=-1")]
    [InlineData("minstars=1.5")]
    [InlineData("maxclearrate=101")]
    [InlineData("minattempts=abc")]
    [InlineData("orderby=bogus")]
    public async Task Invalid_values_are_rejected(string query)
    {
        if (!Enabled) return;

        using var response = await SendAsync($"searchLevels/{NameSearch}&{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<List<JsonElement>> GetLevelsAsync(string pathAndQuery, bool searchPath = true)
    {
        using var response = await SendAsync(searchPath ? "searchLevels/" + pathAndQuery : pathAndQuery);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{pathAndQuery}: HTTP {(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        return document.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private static async Task<HttpResponseMessage> SendAsync(string pathAndQuery)
    {
        await Gate.WaitAsync();
        try
        {
            var wait = _lastRequest + TimeSpan.FromMilliseconds(700) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait);
            }

            _lastRequest = DateTime.UtcNow;
            return await Http.GetAsync($"{BaseUrl}/{pathAndQuery}");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static double? Number(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static IComparable? SortKey(JsonElement row, string field)
    {
        if (!row.TryGetProperty(field, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            // Game styles sort in their enum order M1, M3, MW, WU, which is also the ordinal order.
            JsonValueKind.String when DateTime.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var date) => date,
            JsonValueKind.String => new OrdinalString(value.GetString()!),
            _ => null,
        };
    }

    private readonly record struct OrdinalString(string Value) : IComparable
    {
        public int CompareTo(object? obj) => string.CompareOrdinal(Value, ((OrdinalString)obj!).Value);
        public override string ToString() => Value;
    }
}
