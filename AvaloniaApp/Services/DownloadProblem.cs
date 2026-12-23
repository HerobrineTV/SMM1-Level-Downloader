using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace SMMDownloader.Avalonia.Services;

public enum ConnectionProblemKind
{
    /// <summary>The certificate was refused: something reads along (VPN, virus scanner), or the clock is wrong.</summary>
    Certificate,

    /// <summary>The encrypted connection failed while it was being set up.</summary>
    Secure,

    /// <summary>The server name was not found.</summary>
    Dns,

    /// <summary>No connection, or it was cut off.</summary>
    Connection,
    Timeout
}

/// <summary>Finds out why a request got no answer. .NET hides that in the inner exceptions.</summary>
public static class DownloadProblem
{
    private const string HostKey = "SMMDownloader.Host";

    /// <summary>Remembers which server a failed request went to; the exception itself does not say it.</summary>
    public static void SetHost(Exception exception, Uri? uri)
    {
        if (uri != null)
        {
            exception.Data[HostKey] = uri.Host;
        }
    }

    public static string? GetHost(Exception exception) =>
        Chain(exception).Select(item => item.Data[HostKey] as string).FirstOrDefault(host => host != null);

    /// <summary>The kind of connection problem, or null if the server answered or it is another error.</summary>
    public static ConnectionProblemKind? Classify(Exception exception)
    {
        var chain = Chain(exception).ToList();
        if (chain.OfType<HttpRequestException>().Any(item => item.StatusCode != null))
        {
            return null;
        }

        if (chain.OfType<AuthenticationException>().Any(item =>
                item.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase)))
        {
            return ConnectionProblemKind.Certificate;
        }

        if (chain.OfType<TimeoutException>().Any() ||
            chain.OfType<SocketException>().Any(item => item.SocketErrorCode == SocketError.TimedOut))
        {
            return ConnectionProblemKind.Timeout;
        }

        var request = chain.OfType<HttpRequestException>().FirstOrDefault();
        return request?.HttpRequestError switch
        {
            null => null,
            HttpRequestError.SecureConnectionError => ConnectionProblemKind.Secure,
            HttpRequestError.NameResolutionError => ConnectionProblemKind.Dns,
            _ => ConnectionProblemKind.Connection
        };
    }

    /// <summary>Every exception from the outermost to the real cause, one per line.</summary>
    public static string Describe(Exception exception)
    {
        var text = new StringBuilder();
        var depth = 0;
        foreach (var item in Chain(exception))
        {
            if (depth > 0)
            {
                text.AppendLine().Append(' ', (depth - 1) * 2).Append("-> ");
            }

            text.Append(item.GetType().Name).Append(": ").Append(item.Message);
            depth++;
        }

        return text.ToString();
    }

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (var item = exception; item != null; item = item.InnerException)
        {
            yield return item;
        }
    }
}
