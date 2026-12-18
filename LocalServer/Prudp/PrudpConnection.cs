using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using SMMDownloader.LocalServer.Nex;

namespace SMMDownloader.LocalServer.Prudp;

internal enum ConnectionState
{
    Accepting,
    Connected,
    Closed
}

/// <summary>
/// Server side of one PRUDP connection: handshake, ordered reliable delivery, fragments, RC4 and
/// resends. Datagrams arrive from <see cref="PrudpServer"/>; complete messages go to the RMC layer.
/// </summary>
internal sealed class PrudpConnection
{
    private static readonly byte[] DefaultKey = "CD&ML"u8.ToArray();

    private readonly object _gate = new();
    private readonly PrudpServer _server;
    private readonly IPrudpCodec _codec;
    private readonly NexSettings _settings;
    private readonly byte[]? _serverKey;
    private readonly Rc4 _encrypt = new(DefaultKey);
    private readonly Rc4 _decrypt = new(DefaultKey);
    private readonly Dictionary<ushort, PrudpPacket> _window = new();
    private readonly Dictionary<(PacketType, byte, ushort), Pending> _pending = new();
    private readonly MemoryStream _fragments = new();
    private ushort _nextIncoming = 1;
    private ushort _reliableCounter;
    private byte[] _connectResponse = [];
    private DateTime _lastReceive = DateTime.UtcNow;
    private DateTime _lastPing = DateTime.UtcNow;

    private sealed class Pending
    {
        public required byte[] Datagram { get; init; }
        public required string Description { get; init; }
        public DateTime SentAt { get; set; }
        public int Resends { get; set; }
    }

    public PrudpConnection(PrudpServer server, IPEndPoint remote, NexSettings settings, byte localPort, byte[]? serverKey)
    {
        _server = server;
        _settings = settings;
        _serverKey = serverKey;
        Remote = remote;
        LocalPort = localPort;
        _codec = settings.PrudpVersion == 0 ? new PrudpCodecV0() : new PrudpCodecV1();
        Keys = PrudpKeys.ForAccessKey(settings.AccessKey, settings.PrudpMinorVersion);
    }

    public IPEndPoint Remote { get; }
    public byte LocalPort { get; }
    public byte RemotePort { get; private set; }
    public PrudpKeys Keys { get; }
    public ConnectionState State { get; private set; } = ConnectionState.Accepting;
    /// <summary>Principal id from the Kerberos ticket (secure server only).</summary>
    public ulong Pid { get; private set; }
    /// <summary>Set by the RMC layer for per connection data.</summary>
    public object? Tag { get; set; }

    public void HandleDatagram(byte[] datagram)
    {
        List<byte[]> messages = [];
        lock (_gate)
        {
            if (State == ConnectionState.Closed) return;
            var packets = _codec.Decode(datagram, Keys);
            if (packets.Count == 0)
            {
                _server.Log.Debug($"{Remote}: dropped invalid datagram ({datagram.Length} bytes)");
                return;
            }
            _lastReceive = DateTime.UtcNow;
            foreach (var packet in packets) HandlePacket(packet, messages);
        }
        foreach (var message in messages) _server.OnMessage(this, message);
    }

    private void HandlePacket(PrudpPacket packet, List<byte[]> messages)
    {
        if (packet.Has(PacketFlags.Ack))
        {
            _pending.Remove((packet.Type, packet.StreamId, packet.PacketId));
            return;
        }
        if (packet.Has(PacketFlags.MultiAck))
        {
            HandleAggregateAck(packet);
            return;
        }

        if (packet.Type == PacketType.Syn)
        {
            if (Keys.LocalSignature.Length == 0)
            {
                RemotePort = packet.SourcePort;
                Keys.LocalSignature = RandomNumberGenerator.GetBytes(_codec.SignatureSize);
            }
            var synAck = new PrudpPacket { Type = PacketType.Syn, Flags = PacketFlags.Ack, ConnectionSignature = Keys.LocalSignature };
            SendRaw(synAck);
            return;
        }

        if (packet.Has(PacketFlags.Reliable))
        {
            if (packet.StreamId != 0)
            {
                _server.Log.Debug($"{Remote}: packet on unsupported substream {packet.StreamId}");
                return;
            }
            foreach (var ordered in Order(packet))
            {
                if (!HandleOrdered(ordered, messages)) return;
            }
        }

        if (packet.Has(PacketFlags.NeedAck))
        {
            SendAck(packet);
            if (packet.Type == PacketType.Disconnect)
            {
                SendAck(packet);
                SendAck(packet);
                Close("closed by client");
            }
        }
    }

    /// <summary>Returns packets in sequence order; duplicates and early packets are held back.</summary>
    private List<PrudpPacket> Order(PrudpPacket packet)
    {
        var ready = new List<PrudpPacket>();
        var distance = (ushort)(packet.PacketId - _nextIncoming);
        if (distance >= 0x8000 || _window.ContainsKey(packet.PacketId)) return ready; // old or duplicate
        _window[packet.PacketId] = packet;
        while (_window.Remove(_nextIncoming, out var next))
        {
            ready.Add(next);
            _nextIncoming++;
        }
        return ready;
    }

    private bool HandleOrdered(PrudpPacket packet, List<byte[]> messages)
    {
        switch (packet.Type)
        {
            case PacketType.Connect:
                if (State != ConnectionState.Accepting) return true;
                Keys.RemoteSignature = packet.ConnectionSignature;
                var response = AcceptConnection(packet.Payload);
                if (response == null)
                {
                    Close("connection request rejected");
                    return false;
                }
                _connectResponse = response;
                State = ConnectionState.Connected;
                _server.Log.Info($"{Remote}: connected{(Pid != 0 ? $" (pid {Pid})" : "")}");
                return true;
            case PacketType.Data:
                var payload = _decrypt.Crypt(packet.Payload);
                _fragments.Write(payload);
                if (packet.FragmentId == 0)
                {
                    messages.Add(_fragments.ToArray());
                    _fragments.SetLength(0);
                }
                return true;
            default:
                return true;
        }
    }

    /// <summary>Checks the Kerberos ticket of a secure server connection; null rejects it.</summary>
    private byte[]? AcceptConnection(byte[] payload)
    {
        if (_serverKey == null) return [];
        try
        {
            var reader = new NexReader(payload, _settings);
            var ticket = reader.Buffer();
            var request = reader.Buffer();
            var (expiration, sourcePid, sessionKey) = Kerberos.OpenServerTicket(_settings, _serverKey, ticket);
            if (expiration.ToDateTime() is { } expires && expires < DateTime.Now)
            {
                _server.Log.Warn($"{Remote}: ticket expired");
                return null;
            }
            var decrypted = Kerberos.Decrypt(sessionKey, request);
            if (decrypted.Length != _settings.PidSize + 8)
            {
                _server.Log.Warn($"{Remote}: invalid ticket size");
                return null;
            }
            var inner = new NexReader(decrypted, _settings);
            if (inner.Pid() != sourcePid)
            {
                _server.Log.Warn($"{Remote}: pid mismatch in ticket");
                return null;
            }
            inner.U32(); // connection id
            var check = inner.U32();
            Pid = sourcePid;
            Keys.SessionKey = sessionKey;
            _encrypt.SetKey(sessionKey);
            _decrypt.SetKey(sessionKey);
            var response = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(response, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(4), check + 1);
            return response;
        }
        catch (Exception ex) when (ex is CryptographicException or EndOfStreamException or InvalidDataException)
        {
            _server.Log.Warn($"{Remote}: invalid connection request ({ex.Message})");
            return null;
        }
    }

    private void HandleAggregateAck(PrudpPacket packet)
    {
        var payload = packet.Payload;
        if (payload.Length % 2 != 0) return;
        byte stream;
        ushort baseId;
        var extra = new List<ushort>();
        if (packet.StreamId == 0)
        {
            stream = 0;
            baseId = packet.PacketId;
            for (var i = 0; i + 1 < payload.Length; i += 2) extra.Add(BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(i)));
        }
        else if (packet.StreamId == 1 && payload.Length >= 4 && payload.Length == 4 + payload[1] * 2)
        {
            stream = payload[0];
            baseId = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(2));
            for (var i = 0; i < payload[1]; i++) extra.Add(BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4 + i * 2)));
        }
        else return;

        foreach (var key in _pending.Keys.ToList())
        {
            if (key.Item1 == PacketType.Data && key.Item2 == stream &&
                ((ushort)(baseId - key.Item3) < 0x8000 || extra.Contains(key.Item3)))
                _pending.Remove(key);
        }
    }

    private void SendAck(PrudpPacket packet)
    {
        var ack = new PrudpPacket
        {
            Type = packet.Type,
            Flags = PacketFlags.Ack,
            PacketId = packet.PacketId,
            FragmentId = packet.FragmentId,
            StreamId = packet.StreamId
        };
        if (packet.Type == PacketType.Connect)
        {
            ack.Payload = _connectResponse;
            ack.ConnectionSignature = new byte[_codec.SignatureSize];
        }
        SendRaw(ack);
    }

    /// <summary>Sends one RMC message, split into reliable fragments.</summary>
    public void Send(byte[] message)
    {
        lock (_gate)
        {
            if (State != ConnectionState.Connected) return;
            var offset = 0;
            byte fragmentId = 1;
            do
            {
                var size = Math.Min(_settings.FragmentSize, message.Length - offset);
                var last = offset + size >= message.Length;
                var packet = new PrudpPacket
                {
                    Type = PacketType.Data,
                    Flags = PacketFlags.Reliable | PacketFlags.NeedAck,
                    FragmentId = last ? (byte)0 : fragmentId,
                    PacketId = ++_reliableCounter,
                    Payload = _encrypt.Crypt(message.AsSpan(offset, size))
                };
                SendTracked(packet);
                offset += size;
                fragmentId++;
            } while (offset < message.Length);
        }
    }

    private void SendTracked(PrudpPacket packet)
    {
        var datagram = SendRaw(packet);
        _pending[(packet.Type, packet.StreamId, packet.PacketId)] = new Pending
        {
            Datagram = datagram,
            Description = packet.ToString(),
            SentAt = DateTime.UtcNow
        };
    }

    private byte[] SendRaw(PrudpPacket packet)
    {
        packet.SourcePort = LocalPort;
        packet.SourceType = (byte)_settings.StreamType;
        packet.DestPort = RemotePort;
        packet.DestType = (byte)_settings.StreamType;
        packet.SessionId = 0;
        var datagram = _codec.Encode(packet, Keys);
        _server.SendDatagram(datagram, Remote);
        return datagram;
    }

    /// <summary>Resends unacknowledged packets, pings and drops dead connections. Called periodically.</summary>
    public void Tick(DateTime now)
    {
        lock (_gate)
        {
            if (State == ConnectionState.Closed) return;
            if (now - _lastReceive > _settings.IdleTimeout)
            {
                Close("timed out");
                return;
            }
            foreach (var (key, pending) in _pending.ToList())
            {
                if (now - pending.SentAt < _settings.ResendTimeout) continue;
                if (pending.Resends >= _settings.ResendLimit)
                {
                    Close($"no ack for {pending.Description}");
                    return;
                }
                pending.Resends++;
                pending.SentAt = now;
                _server.SendDatagram(pending.Datagram, Remote);
            }
            if (State == ConnectionState.Connected && now - _lastPing > _settings.PingInterval)
            {
                _lastPing = now;
                SendTracked(new PrudpPacket { Type = PacketType.Ping, Flags = PacketFlags.Reliable | PacketFlags.NeedAck, PacketId = ++_reliableCounter });
            }
        }
    }

    public void Close(string reason)
    {
        lock (_gate)
        {
            if (State == ConnectionState.Closed) return;
            State = ConnectionState.Closed;
            _pending.Clear();
        }
        _server.Log.Info($"{Remote}: disconnected ({reason})");
        _server.OnClosed(this);
    }
}
