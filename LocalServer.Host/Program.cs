using System.Net;
using SMMDownloader.LocalServer;

var options = new LocalServerOptions();
var verbose = false;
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
        case "--verbose":
            verbose = true;
            break;
        default:
            Console.Error.WriteLine("usage: smm-local-server [--bind <ip>] [--host <ip>] [--http-port <port>] [--cache <dir>] [--offline] [--verbose]");
            return 1;
    }
}

Console.OutputEncoding = System.Text.Encoding.UTF8;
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
