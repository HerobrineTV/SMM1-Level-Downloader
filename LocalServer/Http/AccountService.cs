using System.Security;
using System.Security.Cryptography;

namespace SMMDownloader.LocalServer.Http;

/// <summary>
/// The account endpoints Cemu calls before a game goes online: OAuth token, NEX token (which game
/// server to use) and service token. Every account gets the local server's NEX account.
/// </summary>
internal sealed class AccountService(LocalServerOptions options, SourceLog log)
{
    private readonly string _accessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    private readonly string _refreshToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();
    private readonly string _serviceToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    public HttpResponse? TryHandle(HttpRequest request)
    {
        switch (request.Path)
        {
            case "/v1/api/oauth20/access_token/generate":
                log.Info("console requested an access token");
                return HttpResponse.Xml(
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    $"<OAuth20><access_token><token>{_accessToken}</token><refresh_token>{_refreshToken}</refresh_token><expires_in>3600</expires_in></access_token></OAuth20>");

            case "/v1/api/provider/nex_token/@me":
                return NexToken(request.QueryValue("game_server_id"));

            case "/v1/api/provider/service_token/@me":
                return HttpResponse.Xml(
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    $"<service_token><token>{_serviceToken}</token></service_token>");

            case "/v1/api/admin/time":
                return HttpResponse.Text(200, "");
        }
        return null;
    }

    private HttpResponse NexToken(string? gameServerId)
    {
        int port;
        switch (gameServerId?.ToUpperInvariant())
        {
            // Super Mario Maker: JPN, USA and EUR game server ids
            case "1018DB00":
            case "1018DC00":
            case "1018DD00":
                port = options.SmmAuthPort;
                break;
            // Friends service
            case "00003200":
                port = options.FriendsAuthPort;
                break;
            default:
                log.Warn($"NEX token for unknown game server {gameServerId}");
                return Error(400, "0004", "unknown game server");
        }
        log.Info($"console requested the NEX token for game server {gameServerId}");
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        return HttpResponse.Xml(
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<nex_token><host>{SecurityElement.Escape(options.Host)}</host><nex_password>{SecurityElement.Escape(options.UserPassword)}</nex_password>" +
            $"<pid>{options.UserPid}</pid><port>{port}</port><token>{token}</token></nex_token>");
    }

    private static HttpResponse Error(int status, string code, string message) =>
        HttpResponse.Text(status,
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<errors><error><code>{code}</code><message>{message}</message></error></errors>",
            "application/xml;charset=UTF-8");
}
