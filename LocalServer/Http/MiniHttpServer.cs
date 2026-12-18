using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SMMDownloader.LocalServer.Http;

internal sealed class HttpRequest
{
    public required string Method { get; init; }
    public required string Path { get; init; }
    public required string Query { get; init; }
    public required Dictionary<string, string> Headers { get; init; }
    public required byte[] Body { get; init; }
    public required IPEndPoint Remote { get; init; }

    public string? QueryValue(string key)
    {
        foreach (var part in Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var name = Uri.UnescapeDataString(eq >= 0 ? part[..eq] : part);
            if (name.Equals(key, StringComparison.OrdinalIgnoreCase))
                return eq >= 0 ? Uri.UnescapeDataString(part[(eq + 1)..]) : "";
        }
        return null;
    }
}

internal sealed record HttpResponse(int Status, string ContentType, byte[] Body)
{
    public static HttpResponse Text(int status, string text, string contentType = "text/plain; charset=utf-8") =>
        new(status, contentType, Encoding.UTF8.GetBytes(text));

    public static HttpResponse Xml(string xml) => Text(200, xml, "application/xml;charset=UTF-8");
    public static HttpResponse NotFound() => Text(404, "Not Found");
}

/// <summary>
/// Small HTTP/1.1 server for the account service and course files. Cemu's requests are simple, so a
/// full web framework would only add weight to the app.
/// </summary>
internal sealed class MiniHttpServer(SourceLog log, Func<HttpRequest, Task<HttpResponse>> handler) : IDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 8 * 1024 * 1024;

    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private Task? _acceptLoop;

    public IPEndPoint? LocalEndPoint => _listener?.LocalEndpoint as IPEndPoint;

    public void Start(IPEndPoint endPoint)
    {
        _listener = new TcpListener(endPoint);
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        try
        {
            var stream = client.GetStream();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var request = await ReadRequestAsync(stream, remote, timeout.Token);
            if (request == null) return;

            HttpResponse response;
            try
            {
                response = await handler(request);
            }
            catch (Exception ex)
            {
                log.Error($"{request.Method} {request.Path}: {ex}");
                response = HttpResponse.Text(500, "Server Error");
            }

            var head = new StringBuilder()
                .Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(Reason(response.Status)).Append("\r\n")
                .Append("Content-Type: ").Append(response.ContentType).Append("\r\n")
                .Append("Content-Length: ").Append(response.Body.Length).Append("\r\n")
                .Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), timeout.Token);
            if (request.Method != "HEAD") await stream.WriteAsync(response.Body, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or InvalidDataException)
        {
            log.Debug($"{remote}: http connection dropped ({ex.Message})");
        }
    }

    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, IPEndPoint remote, CancellationToken token)
    {
        var buffer = new List<byte>();
        var chunk = new byte[8192];
        int headerEnd;
        while ((headerEnd = FindHeaderEnd(buffer)) < 0)
        {
            var read = await stream.ReadAsync(chunk, token);
            if (read == 0) return null;
            buffer.AddRange(chunk.AsSpan(0, read).ToArray());
            if (buffer.Count > MaxHeaderBytes) throw new InvalidDataException("header too large");
        }

        var headerText = Encoding.ASCII.GetString(buffer.GetRange(0, headerEnd).ToArray());
        var lines = headerText.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) throw new InvalidDataException("bad request line");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        var rest = new MemoryStream(buffer.GetRange(headerEnd + 4, buffer.Count - headerEnd - 4).ToArray());
        rest.Position = rest.Length;
        byte[] body;
        if (headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = await ReadChunkedAsync(stream, rest.ToArray(), token);
        }
        else
        {
            var length = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var n) ? n : 0;
            if (length > MaxBodyBytes) throw new InvalidDataException("body too large");
            while (rest.Length < length)
            {
                var read = await stream.ReadAsync(chunk, token);
                if (read == 0) break;
                rest.Write(chunk, 0, read);
            }
            body = rest.ToArray()[..Math.Min(length, (int)rest.Length)];
        }

        var target = requestLine[1];
        // Absolute URLs come from clients that treat us as a proxy.
        if (Uri.TryCreate(target, UriKind.Absolute, out var absolute) && absolute.Scheme.StartsWith("http"))
            target = absolute.PathAndQuery;
        var q = target.IndexOf('?');
        return new HttpRequest
        {
            Method = requestLine[0].ToUpperInvariant(),
            Path = q >= 0 ? target[..q] : target,
            Query = q >= 0 ? target[q..] : "",
            Headers = headers,
            Body = body,
            Remote = remote
        };
    }

    private static async Task<byte[]> ReadChunkedAsync(NetworkStream stream, byte[] already, CancellationToken token)
    {
        var data = new List<byte>(already);
        var chunk = new byte[8192];
        var body = new MemoryStream();
        var pos = 0;

        async Task<bool> Ensure(int count)
        {
            while (data.Count - pos < count)
            {
                var read = await stream.ReadAsync(chunk, token);
                if (read == 0) return false;
                data.AddRange(chunk.AsSpan(0, read).ToArray());
            }
            return true;
        }

        while (true)
        {
            int lineEnd;
            while ((lineEnd = IndexOf(data, pos, "\r\n"u8)) < 0)
            {
                if (!await Ensure(data.Count - pos + 1)) return body.ToArray();
            }
            var sizeText = Encoding.ASCII.GetString(data.GetRange(pos, lineEnd - pos).ToArray()).Split(';')[0].Trim();
            pos = lineEnd + 2;
            if (!int.TryParse(sizeText, System.Globalization.NumberStyles.HexNumber, null, out var size) || size == 0) break;
            if (body.Length + size > MaxBodyBytes) throw new InvalidDataException("body too large");
            if (!await Ensure(size + 2)) break;
            body.Write(data.GetRange(pos, size).ToArray());
            pos += size + 2;
        }
        return body.ToArray();
    }

    private static int FindHeaderEnd(List<byte> buffer) => IndexOf(buffer, 0, "\r\n\r\n"u8);

    private static int IndexOf(List<byte> buffer, int start, ReadOnlySpan<byte> pattern)
    {
        for (var i = start; i <= buffer.Count - pattern.Length; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length && match; j++) match = buffer[i + j] == pattern[j];
            if (match) return i;
        }
        return -1;
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        404 => "Not Found",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Status"
    };

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Stop();
        try
        {
            _acceptLoop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
        _stop.Dispose();
    }
}
