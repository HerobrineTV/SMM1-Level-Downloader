using System.Buffers.Binary;
using System.Net;
using SMMDownloader.LocalServer.Nex;
using SMMDownloader.LocalServer.Prudp;

namespace SMMDownloader.LocalServer.Rmc;

/// <summary>Information about the caller of one RMC method.</summary>
internal sealed class RmcContext(PrudpConnection connection, NexSettings settings)
{
    public PrudpConnection Connection { get; } = connection;
    public NexSettings Settings { get; } = settings;
    public ulong Pid => Connection.Pid;
    public IPEndPoint Remote => Connection.Remote;
}

/// <summary>A NEX protocol: answers the methods of one protocol id.</summary>
internal interface IRmcProtocol
{
    byte ProtocolId { get; }
    string Name { get; }
    /// <summary>Reads the parameters from <paramref name="input"/> and writes the response body to <paramref name="output"/>.
    /// Throw <see cref="NexException"/> to answer with an error code.</summary>
    Task HandleAsync(RmcContext context, uint methodId, NexReader input, NexWriter output);
}

/// <summary>Remote method calls over a <see cref="PrudpServer"/> (requests from the console, responses from us).</summary>
internal sealed class RmcServer : IDisposable
{
    private readonly NexSettings _settings;
    private readonly Dictionary<byte, IRmcProtocol> _protocols = new();
    private readonly PrudpServer _prudp;

    public RmcServer(NexSettings settings, SourceLog log, byte[]? serverKey = null)
    {
        _settings = settings;
        Log = log;
        _prudp = new PrudpServer(settings, log, serverKey)
        {
            MessageReceived = OnMessage
        };
    }

    public SourceLog Log { get; }
    public IPEndPoint? LocalEndPoint => _prudp.LocalEndPoint;

    // Calls seen per connection, with the response once it is sent: a call that arrives again (the console
    // resends a request it got no answer to in time) gets the same response instead of running twice.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PrudpConnection, System.Collections.Concurrent.ConcurrentDictionary<uint, byte[]?>> _calls = new();

    public void Register(IRmcProtocol protocol) => _protocols[protocol.ProtocolId] = protocol;

    public void Start(IPEndPoint endPoint) => _prudp.Start(endPoint);

    private void OnMessage(PrudpConnection connection, byte[] message)
    {
        if (message.Length < 13) return;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(message);
        if (length != message.Length - 4)
        {
            Log.Warn($"{connection.Remote}: RMC length mismatch ({length} vs {message.Length - 4})");
            return;
        }
        var protocolByte = message[4];
        if ((protocolByte & 0x80) == 0) return; // a response; we never call the console
        var protocolId = (byte)(protocolByte & 0x7F);
        var callId = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(5));
        var methodId = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(9));
        var input = new NexReader(message, _settings, 13);

        var calls = _calls.GetOrCreateValue(connection);
        if (!calls.TryAdd(callId, null))
        {
            var done = calls.TryGetValue(callId, out var previous) && previous != null;
            Log.Debug($"{connection.Remote}: call {callId} arrived again{(done ? ", response sent again" : " while still running")}");
            if (done) connection.Send(previous!);
            return;
        }
        if (calls.Count > 256)
        {
            foreach (var old in calls.Keys.Where(k => k + 200 < callId)) calls.TryRemove(old, out _);
        }

        // Handlers may wait for course downloads, so each call runs on its own task. The console
        // matches responses by call id, so their order does not matter.
        _ = Task.Run(() => HandleCallAsync(connection, protocolId, callId, methodId, input));
    }

    private async Task HandleCallAsync(PrudpConnection connection, byte protocolId, uint callId, uint methodId, NexReader input)
    {
        var output = new NexWriter(_settings);
        uint error = 0;
        if (!_protocols.TryGetValue(protocolId, out var protocol))
        {
            Log.Warn($"call to unknown protocol 0x{protocolId:X2} method {methodId}");
            error = NexResult.CoreNotImplemented;
        }
        else
        {
            Log.Debug($"{connection.Remote.Port}: {protocol.Name}.{methodId} call {callId}");
            try
            {
                await protocol.HandleAsync(new RmcContext(connection, _settings), methodId, input, output);
            }
            catch (NexException ex)
            {
                error = ex.Code;
                Log.Info($"{protocol.Name}.{methodId}: error 0x{ex.Code:X8}{(ex.Message.StartsWith("NEX error") ? "" : " (" + ex.Message + ")")}");
            }
            catch (Exception ex)
            {
                error = NexResult.CoreException;
                Log.Error($"{protocol.Name}.{methodId}: {ex}");
            }
        }

        var response = new NexWriter(_settings);
        response.U32(0); // length, patched below
        response.U8(protocolId);
        if (error != 0)
        {
            response.U8(0);
            response.U32(error);
            response.U32(callId);
        }
        else
        {
            response.U8(1);
            response.U32(callId);
            response.U32(methodId | 0x8000);
            response.Bytes(output.ToArray());
        }
        var bytes = response.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)(bytes.Length - 4));
        if (_calls.TryGetValue(connection, out var calls)) calls[callId] = bytes;
        connection.Send(bytes);
    }

    public void Dispose() => _prudp.Dispose();
}
