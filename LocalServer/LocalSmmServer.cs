using System.Net;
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

    public LocalSmmServer(LocalServerOptions options, ServerLog? log = null)
    {
        Options = options;
        Log = log ?? new ServerLog();
    }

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

    public void Dispose() => Stop();
}
