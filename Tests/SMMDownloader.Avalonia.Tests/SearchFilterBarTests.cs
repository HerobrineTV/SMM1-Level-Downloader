using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Controls;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

public class SearchFilterBarTests
{
    private static SearchParams RoundTrip(SearchParams options)
    {
        var saved = new SearchParams();
        SyntheticCourse.OnUiThread(() =>
        {
            var bar = new SearchFilterBar();
            bar.Load(options);
            bar.Save(saved);
        });
        return saved;
    }

    [Fact]
    public void Every_option_survives_loading_and_saving()
    {
        var saved = RoundTrip(new SearchParams
        {
            CreatorName = true,
            LevelID = true,
            Filters = new SearchFilters
            {
                MinStars = 1, MaxStars = 2, MinClearRate = 0.5, MaxClearRate = 99.5, MinAttempts = 3, MaxAttempts = 4,
                MinClears = 5, MaxClears = 6, MinObjects = 7, MaxObjects = 8, MinTimeLimit = 9, MaxTimeLimit = 500,
                UploadFrom = "2016-02-03", UploadTo = "2017-04-05", GameStyles = ["M1", "WU"], Themes = [0, 5],
                OnlyWithCourseFile = true, OrderBy = "clearcheckdeaths", OrderDirection = "asc"
            }
        });

        Assert.False(saved.LevelName);
        Assert.True(saved.LevelID);
        Assert.True(saved.CreatorName);
        Assert.Equal(
            "minstars=1&maxstars=2&minclearrate=0.5&maxclearrate=99.5&minattempts=3&maxattempts=4&minclears=5&maxclears=6" +
            "&minobjects=7&maxobjects=8&mintimelimit=9&maxtimelimit=500&uploadfrom=2016-02-03&uploadto=2017-04-05" +
            "&gamestyle=M1,WU&theme=0,5&hascoursefile=1&orderby=clearcheckdeaths&order=asc",
            saved.Filters.ToQueryString());
    }

    [Fact]
    public void Removed_sorting_and_missing_search_place_fall_back_to_defaults()
    {
        var saved = RoundTrip(new SearchParams { Filters = new SearchFilters { OrderBy = "firstclear" } });

        Assert.True(saved.LevelName);
        Assert.Equal("entry", saved.Filters.OrderBy);
    }

    [Fact]
    public void Swapped_and_too_large_bounds_are_corrected()
    {
        var saved = RoundTrip(new SearchParams
        {
            Filters = new SearchFilters
            {
                MinStars = 50, MaxStars = 10, MaxTimeLimit = 5000, UploadFrom = "2018-01-01", UploadTo = "2016-01-01"
            }
        });

        Assert.Equal((10, 50), (saved.Filters.MinStars, saved.Filters.MaxStars));
        Assert.Equal(1000, saved.Filters.MaxTimeLimit);
        Assert.Equal(("2016-01-01", "2018-01-01"), (saved.Filters.UploadFrom, saved.Filters.UploadTo));
    }

    [Fact]
    public void Sorting_reports_a_change_once_and_starts_with_the_fastest_world_record()
    {
        SyntheticCourse.OnUiThread(() =>
        {
            var bar = new SearchFilterBar();
            var changes = 0;
            bar.OptionsChanged += (_, _) => changes++;
            bar.Load(new SearchParams());
            Assert.Equal(0, changes);

            var sort = bar.FindControl<ComboBox>("SortComboBox")!;
            sort.SelectedItem = sort.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, "worldrecord"));

            var saved = new SearchParams();
            bar.Save(saved);
            Assert.Equal(1, changes);
            Assert.Equal(("worldrecord", "asc"), (saved.Filters.OrderBy, saved.Filters.OrderDirection));
        });
    }

    [Theory]
    [InlineData("X-Has-More: false\r\n", false)]
    [InlineData("X-Has-More: true\r\n", true)]
    [InlineData("", true)]
    public async Task Search_page_uses_the_has_more_header(string header, bool expected)
    {
        using var server = new OneShotServer(_ => (200, header, """[{"levelid":1}]"""));
        var page = await new LevelApiClient().SearchPageAsync(
            new AppSettings { ApiLink = server.Url, SearchParams = { LevelName = true } }, "a", 1, CancellationToken.None);

        Assert.Single(page.Levels);
        Assert.Equal(expected, page.HasMore);
    }

    [Fact]
    public async Task Random_levels_use_the_old_endpoint_when_the_new_one_is_missing()
    {
        using var server = new OneShotServer(path => path.StartsWith("/randomLevels", StringComparison.Ordinal)
            ? (404, "", "{}")
            : (200, "", """[{"levelid":7}]"""));
        var levels = await new LevelApiClient().RandomAsync(
            new AppSettings { ApiLink = server.Url }, CancellationToken.None,
            new SearchFilters { MinStars = 5, OrderBy = "stars" }, 10);

        Assert.Equal(7, Assert.Single(levels).LevelId);
        Assert.Equal("/randomLevels?count=10&minstars=5", server.Paths[0]);
        Assert.StartsWith("/searchRandomLevels/", server.Paths[1]);
        Assert.EndsWith("?minstars=5", server.Paths[1]);
    }

    /// <summary>Answers every request on a local port with a fixed response.</summary>
    private sealed class OneShotServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public OneShotServer(Func<string, (int Status, string Headers, string Body)> respond)
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII);
                    var path = (await reader.ReadLineAsync())!.Split(' ')[1];
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
                    {
                    }

                    Paths.Add(path);
                    var (status, headers, body) = respond(path);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(
                        $"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\n{headers}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
                }
            });
        }

        public string Url { get; }
        public List<string> Paths { get; } = [];
        public void Dispose() => _listener.Stop();
    }
}
