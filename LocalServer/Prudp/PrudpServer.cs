using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SMMDownloader.LocalServer.Nex;

namespace SMMDownloader.LocalServer.Prudp;

/// <summary>One UDP port with PRUDP connections; every remote endpoint gets its own <see cref="PrudpConnection"/>.</summary>
internal sealed class PrudpServer : IDisposable
{
    private readonly NexSettings _settings;
    private readonly byte[]? _serverKey;
    private readonly ConcurrentDictionary<IPEndPoint, PrudpConnection> _connections = new();
    private readonly CancellationTokenSource _stop = new();
    private Socket? _socket;
    private Task? _receiveLoop;
    private Task? _tickLoop;

    public PrudpServer(NexSettings settings, SourceLog log, byte[]? serverKey = null, byte streamId = 1)
    {
        _settings = settings;
        _serverKey = serverKey;
        Log = log;
        StreamId = streamId;
    }

    public SourceLog Log { get; }
    public byte StreamId { get; }
    public IPEndPoint? LocalEndPoint => _socket?.LocalEndPoint as IPEndPoint;

    /// <summary>Called with every complete message a client sends (on the receive thread).</summary>
    public Action<PrudpConnection, byte[]>? MessageReceived { get; set; }
    public Action<PrudpConnection>? ConnectionClosed { get; set; }

    public void Start(IPEndPoint endPoint)
    {
        _socket = new Socket(endPoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        if (OperatingSystem.IsWindows())
        {
            // Without this an ICMP "port unreachable" from a closed client breaks the next receive.
            const int SioUdpConnReset = -1744830452;
            _socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
        }
        _socket.Bind(endPoint);
        _receiveLoop = Task.Run(ReceiveLoop);
        _tickLoop = Task.Run(TickLoop);
    }

    private async Task ReceiveLoop()
    {
        var buffer = new byte[65536];
        EndPoint any = new IPEndPoint(_socket!.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        while (!_stop.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                Log.Debug($"receive failed: {ex.SocketErrorCode}");
                continue;
            }

            var remote = (IPEndPoint)result.RemoteEndPoint;
            var datagram = buffer.AsSpan(0, result.ReceivedBytes).ToArray();
            try
            {
                Dispatch(remote, datagram);
            }
            catch (Exception ex)
            {
                Log.Error($"{remote}: {ex}");
            }
        }
    }

    private void Dispatch(IPEndPoint remote, byte[] datagram)
    {
        if (!_connections.TryGetValue(remote, out var connection) || connection.State == ConnectionState.Closed || IsNewSyn(connection, datagram))
        {
            connection?.Close("new connection from same address");
            connection = new PrudpConnection(this, remote, _settings, StreamId, _serverKey);
            _connections[remote] = connection;
        }
        connection.HandleDatagram(datagram);
    }

    /// <summary>A SYN on an established connection means the client started over.</summary>
    private bool IsNewSyn(PrudpConnection connection, byte[] datagram)
    {
        if (connection.State != ConnectionState.Connected) return false;
        int typeFlags;
        if (_settings.PrudpVersion == 1)
        {
            if (datagram.Length < 10) return false;
            typeFlags = datagram[8] | (datagram[9] << 8);
        }
        else
        {
            if (datagram.Length < 4) return false;
            typeFlags = datagram[2] | (datagram[3] << 8);
        }
        return (typeFlags & 0xF) == (int)PacketType.Syn && ((typeFlags >> 4) & (int)PacketFlags.Ack) == 0;
    }

    private async Task TickLoop()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                var now = DateTime.UtcNow;
                foreach (var connection in _connections.Values)
                {
                    try
                    {
                        connection.Tick(now);
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"{connection.Remote}: {ex}");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal void SendDatagram(byte[] datagram, IPEndPoint remote)
    {
        try
        {
            _socket?.SendTo(datagram, remote);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            Log.Debug($"{remote}: send failed ({ex.Message})");
        }
    }

    internal void OnMessage(PrudpConnection connection, byte[] message) => MessageReceived?.Invoke(connection, message);

    internal void OnClosed(PrudpConnection connection)
    {
        if (_connections.TryGetValue(connection.Remote, out var current) && ReferenceEquals(current, connection))
            _connections.TryRemove(connection.Remote, out _);
        ConnectionClosed?.Invoke(connection);
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var connection in _connections.Values) connection.Close("server stopped");
        _socket?.Dispose();
        try
        {
            Task.WaitAll([.. new[] { _receiveLoop, _tickLoop }.Where(t => t != null).Cast<Task>()], TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
        _stop.Dispose();
    }
}
