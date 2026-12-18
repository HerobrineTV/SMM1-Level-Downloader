namespace SMMDownloader.LocalServer.Prudp;

internal enum PacketType : byte
{
    Syn = 0,
    Connect = 1,
    Data = 2,
    Disconnect = 3,
    Ping = 4
}

[Flags]
internal enum PacketFlags : ushort
{
    None = 0,
    Ack = 1,
    Reliable = 2,
    NeedAck = 4,
    HasSize = 8,
    MultiAck = 0x200
}

internal sealed class PrudpPacket
{
    public PacketType Type { get; set; }
    public PacketFlags Flags { get; set; }
    public byte SourcePort { get; set; }
    public byte SourceType { get; set; }
    public byte DestPort { get; set; }
    public byte DestType { get; set; }
    public byte SessionId { get; set; }
    public ushort PacketId { get; set; }
    public byte FragmentId { get; set; }
    public byte StreamId { get; set; }
    public byte[] ConnectionSignature { get; set; } = [];
    public byte[] Payload { get; set; } = [];

    public bool Has(PacketFlags flag) => (Flags & flag) != 0;

    public override string ToString() => $"{Type} flags={Flags} seq={PacketId} frag={FragmentId} len={Payload.Length}";
}

/// <summary>Turns packets into datagrams and back for one connection (it needs the connection's keys).</summary>
internal interface IPrudpCodec
{
    int SignatureSize { get; }
    byte[] Encode(PrudpPacket packet, PrudpKeys keys);
    /// <summary>Decodes all packets of one datagram; invalid data yields an empty list.</summary>
    List<PrudpPacket> Decode(byte[] datagram, PrudpKeys keys);
}

/// <summary>Key material a codec needs to sign and check packets.</summary>
internal sealed class PrudpKeys
{
    public required byte[] SignatureKey { get; init; }
    public required uint SignatureBase { get; init; }
    public byte[] SessionKey { get; set; } = [];
    /// <summary>Our connection signature (the peer signs its packets with it).</summary>
    public byte[] LocalSignature { get; set; } = [];
    /// <summary>The peer's connection signature (we sign our packets with it).</summary>
    public byte[] RemoteSignature { get; set; } = [];
    public int MinorVersion { get; init; }

    public static PrudpKeys ForAccessKey(string accessKey, int minorVersion)
    {
        var key = System.Text.Encoding.ASCII.GetBytes(accessKey);
        return new PrudpKeys
        {
            SignatureKey = System.Security.Cryptography.MD5.HashData(key),
            SignatureBase = (uint)key.Sum(b => b),
            MinorVersion = minorVersion
        };
    }
}
