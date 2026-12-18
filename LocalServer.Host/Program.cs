using System.Net;
using SMMDownloader.LocalServer;

var options = new LocalServerOptions();
var verbose = false;
string? setupCemu = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--bind" when i + 1 < args.Length:
            options = options with { BindAddress = IPAddress.Parse(args[++i]) };
            break;
        case "--host" when i + 1 < args.Length:
            options = options with { PublicHost = args[++i] };
            break;
        case "--http-port" when i + 1 < args.Length:
            options = options with { HttpPort = int.Parse(args[++i]) };
            break;
        case "--cache" when i + 1 < args.Length:
            options = options with { CacheDirectory = args[++i] };
            break;
        case "--offline":
            options = options with { FetchCourses = false };
            break;
        case "--setup-cemu" when i + 1 < args.Length:
            setupCemu = args[++i];
            break;
        case "--nnid" when i + 1 < args.Length:
            options = options with { OwnNnid = args[++i] };
            break;
        case "--no-update":
            options = options with { LatestCourseDate = LocalServerOptions.LatestCourseDateFor("1.00") };
            break;
        case "--game-version" when i + 1 < args.Length:
            options = options with { LatestCourseDate = LocalServerOptions.LatestCourseDateFor(args[++i]) };
            break;
        case "--verbose":
            verbose = true;
            break;
        default:
            Console.Error.WriteLine("usage: smm-local-server [--bind <ip>] [--host <ip>] [--http-port <port>] [--cache <dir>] [--offline] [--verbose] [--setup-cemu <cemu folder>] [--game-version <1.00..1.47>] [--nnid <your NNID>]");
            return 1;
    }
}

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (setupCemu != null)
{
    // Points Cemu at this server and exits; Cemu must be closed.
    var status = CemuSetup.Apply(setupCemu, options);
    Console.WriteLine($"Cemu config: {status.ConfigDirectory}");
    Console.WriteLine($"network_services.xml: {(status.NetworkFileWritten ? "ok" : "missing")}");
    Console.WriteLine($"custom network selected: {(status.ServiceSelected ? "yes" : "no")}");
    Console.WriteLine($"account online data: {(status.AccountReady ? "yes" : "no")}");
    Console.WriteLine(status.HasOnlineFiles ? "online files: ok" : "missing online files: " + string.Join(", ", status.MissingOnlineFiles));
    return status.Ready ? 0 : 2;
}
var log = new ServerLog { MinimumLevel = verbose ? ServerLogLevel.Debug : ServerLogLevel.Info };
log.Written += e => Console.WriteLine($"[{e.Time:HH:mm:ss}] {e.Level,-7} {e.Source,-8} {e.Message}");

using var server = new LocalSmmServer(options, log);
server.Start();
Console.WriteLine("Local SMM server running. Press Ctrl+C to stop.");

var stop = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Set();
};
stop.Wait();
return 0;
