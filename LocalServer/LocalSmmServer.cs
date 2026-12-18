using System.Net;
using SMMDownloader.LocalServer.Courses;
using SMMDownloader.LocalServer.Http;
using SMMDownloader.LocalServer.Nex;
using SMMDownloader.LocalServer.Protocols;
using SMMDownloader.LocalServer.Rmc;

namespace SMMDownloader.LocalServer;

/// <summary>
/// The whole local Super Mario Maker server: account service (HTTP), SMM game server and friends
/// server (NEX over UDP). Start it, point Cemu at it, stop it.
/// </summary>
public sealed class LocalSmmServer : IDisposable
{
    private readonly List<IDisposable> _parts = [];

    private readonly HttpClient _http;

    /// <param name="archiveBudget">Shared budget for Wayback requests; the app passes its preview budget so both stay within 10 per minute.</param>
    public LocalSmmServer(LocalServerOptions options, ServerLog? log = null, IArchiveBudget? archiveBudget = null)
    {
        Options = options;
        Log = log ?? new ServerLog();
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SMM1-Level-Downloader-LocalServer/1.0");
        Catalog = new CourseCatalog(
            new LevelApi(_http, options.ApiBaseUrl),
            new WaybackCourseFetcher(_http, archiveBudget),
            new CourseStore(options.CacheDirectory),
            new MiiStore(),
            Log.For("Courses")) { Fetching = options.FetchCourses, LatestCourseDate = options.LatestCourseDate, OwnNnid = options.OwnNnid };
        SmmProtocols.Add(new DataStoreSmmProtocol(Catalog, CourseUrl, () => $"{BaseUrl}/smm/upload", Log.For("DataStore")));
    }

    /// <summary>Courses the game sees; the app pushes "show in game" lists and its local files here.</summary>
    public CourseCatalog Catalog { get; }

    private string BaseUrl => $"http://{Options.Host}:{Options.HttpPort}";
    private string CourseUrl(long id) => $"{BaseUrl}/smm/course/{id:D11}-00001";

    public LocalServerOptions Options { get; }
    public ServerLog Log { get; }
    public bool IsRunning { get; private set; }

    /// <summary>Extra protocols for the SMM secure server (the DataStore protocol is added here).</summary>
    internal List<IRmcProtocol> SmmProtocols { get; } = [];

    public void Start()
    {
        if (IsRunning) return;
        try
        {
            StartHttp();
            Catalog.Start();
            StartNex("SMM", NexSettings.SuperMarioMaker, Options.SmmAuthPort, Options.SmmSecurePort,
                "branch:origin/project/wup-ama build:3_8_27_3022_0", SmmProtocols);
            StartNex("Friends", NexSettings.Friends, Options.FriendsAuthPort, Options.FriendsSecurePort,
                "branch:origin/project/nfs build:3_10_18_2006_0", [new FriendsProtocol()]);
            IsRunning = true;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void StartNex(string name, NexSettings settings, int authPort, int securePort, string serverName, IEnumerable<IRmcProtocol> protocols)
    {
        var log = Log.For(name);
        var accounts = new NexAccounts(Options.UserPassword);

        var secure = new RmcServer(settings, log, accounts.KeyFor(NexAccounts.SecureServerPid));
        secure.Register(new SecureConnectionProtocol());
        foreach (var protocol in protocols) secure.Register(protocol);
        secure.Start(new IPEndPoint(Options.BindAddress, securePort));
        _parts.Add(secure);

        StationUrl SecureStation() => new StationUrl("prudps")
            .Set("address", Options.Host).Set("port", securePort)
            .Set("PID", NexAccounts.SecureServerPid).Set("CID", 1).Set("type", 2)
            .Set("sid", 1).Set("stream", 10);

        var auth = new RmcServer(settings, log);
        auth.Register(new AuthenticationProtocol(accounts, SecureStation, serverName, log));
        auth.Start(new IPEndPoint(Options.BindAddress, authPort));
        _parts.Add(auth);

        log.Info($"listening on {Options.BindAddress}:{authPort} (login) and :{securePort} (game)");
    }

    private void StartHttp()
    {
        var log = Log.For("HTTP");
        var account = new AccountService(Options, log);
        var http = new MiniHttpServer(log, request => Task.FromResult(Route(request, account, log)));
        http.Start(new IPEndPoint(Options.BindAddress, Options.HttpPort));
        _parts.Add(http);
        log.Info($"listening on {Options.BindAddress}:{Options.HttpPort}");
    }

    private HttpResponse Route(HttpRequest request, AccountService account, SourceLog log)
    {
        if (account.TryHandle(request) is { } response) return response;

        const string coursePrefix = "/smm/course/";
        if (request.Path.StartsWith(coursePrefix, StringComparison.Ordinal))
        {
            var name = request.Path[coursePrefix.Length..];
            if (name.EndsWith("-00001", StringComparison.Ordinal) && long.TryParse(name[..^6], out var id) &&
                Catalog.Store.Get(id) is { } course)
            {
                log.Info($"console downloads course {id} \"{course.Level.Name}\"");
                return new HttpResponse(200, "application/octet-stream", File.ReadAllBytes(course.FilePath));
            }
            return HttpResponse.NotFound();
        }

        if (request.Path.StartsWith("/smm/upload", StringComparison.Ordinal))
        {
            log.Info($"upload received ({request.Body.Length} bytes), not stored yet");
            return HttpResponse.Text(200, "");
        }

        log.Debug($"{request.Method} {request.Path}: not found");
        return HttpResponse.NotFound();
    }

    public void Stop()
    {
        foreach (var part in Enumerable.Reverse(_parts))
        {
            try
            {
                part.Dispose();
            }
            catch (Exception ex)
            {
                Log.Write(ServerLogLevel.Warning, "Server", $"stopping a part failed: {ex.Message}");
            }
        }
        _parts.Clear();
        IsRunning = false;
    }

    public void Dispose()
    {
        Stop();
        Catalog.Dispose();
        _http.Dispose();
    }
}
