using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SMMDownloader.LocalServer.Prudp;

/// <summary>PRUDP v1 (magic EA D0, 16 byte HMAC-MD5 signatures), used by the Wii U game servers.</summary>
internal sealed class PrudpCodecV1 : IPrudpCodec
{
    private const byte OptionSupport = 0;
    private const byte OptionConnectionSig = 1;
    private const byte OptionFragmentId = 2;
    private const byte OptionUnreliableSeqId = 3;
    private const byte OptionMaxSubstreamId = 4;

    public int SignatureSize => 16;

    public byte[] Encode(PrudpPacket packet, PrudpKeys keys)
    {
        packet.Flags |= PacketFlags.HasSize;
        var sessionKey = packet.Type is PacketType.Syn or PacketType.Connect ? [] : keys.SessionKey;
        var options = EncodeOptions(packet, keys);
        var header = EncodeHeader(packet, options.Length);
        var signature = Sign(keys, sessionKey, header, options, keys.RemoteSignature, packet.Payload);
        return [0xEA, 0xD0, .. header, .. signature, .. options, .. packet.Payload];
    }

    private static byte[] EncodeHeader(PrudpPacket packet, int optionSize)
    {
        var header = new byte[12];
        header[0] = 1;
        header[1] = (byte)optionSize;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)packet.Payload.Length);
        header[4] = (byte)(packet.SourcePort | (packet.SourceType << 4));
        header[5] = (byte)(packet.DestPort | (packet.DestType << 4));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)((byte)packet.Type | ((ushort)packet.Flags << 4)));
        header[8] = packet.SessionId;
        header[9] = packet.StreamId;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), packet.PacketId);
        return header;
    }

    private static byte[] EncodeOptions(PrudpPacket packet, PrudpKeys keys)
    {
        var options = new List<byte>();
        if (packet.Type is PacketType.Syn or PacketType.Connect)
        {
            options.Add(OptionSupport);
            options.Add(4);
            options.AddRange(BitConverter.GetBytes((uint)keys.MinorVersion));
            options.Add(OptionConnectionSig);
            options.Add(16);
            var signature = new byte[16];
            packet.ConnectionSignature.AsSpan(0, Math.Min(16, packet.ConnectionSignature.Length)).CopyTo(signature);
            options.AddRange(signature);
            if (packet.Type == PacketType.Connect)
            {
                options.Add(OptionUnreliableSeqId);
                options.Add(2);
                options.AddRange(BitConverter.GetBytes((ushort)Random.Shared.Next(0, 0x10000)));
            }
            options.Add(OptionMaxSubstreamId);
            options.Add(1);
            options.Add(0);
        }
        else if (packet.Type == PacketType.Data)
        {
            options.Add(OptionFragmentId);
            options.Add(1);
            options.Add(packet.FragmentId);
        }
        return [.. options];
    }

    private static byte[] Sign(PrudpKeys keys, byte[] sessionKey, ReadOnlySpan<byte> header, byte[] options, byte[] connectionSignature, byte[] payload)
    {
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.MD5, keys.SignatureKey);
        mac.AppendData(header[4..]);
        mac.AppendData(sessionKey);
        Span<byte> baseBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(baseBytes, keys.SignatureBase);
        mac.AppendData(baseBytes);
        mac.AppendData(connectionSignature);
        mac.AppendData(options);
        mac.AppendData(payload);
        return mac.GetHashAndReset();
    }

    public List<PrudpPacket> Decode(byte[] datagram, PrudpKeys keys)
    {
        var packets = new List<PrudpPacket>();
        var pos = 0;
        while (datagram.Length - pos >= 30)
        {
            if (datagram[pos] != 0xEA || datagram[pos + 1] != 0xD0) return [];
            var header = datagram.AsSpan(pos + 2, 12);
            var signature = datagram.AsSpan(pos + 14, 16);
            if (header[0] != 1) return [];
            int optionSize = header[1];
            int payloadSize = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
            if (datagram.Length - pos < 30 + optionSize + payloadSize) return [];

            var typeFlags = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
            var packet = new PrudpPacket
            {
                SourceType = (byte)(header[4] >> 4),
                SourcePort = (byte)(header[4] & 0xF),
                DestType = (byte)(header[5] >> 4),
                DestPort = (byte)(header[5] & 0xF),
                Flags = (PacketFlags)(typeFlags >> 4),
                Type = (PacketType)(typeFlags & 0xF),
                SessionId = header[8],
                StreamId = header[9],
                PacketId = BinaryPrimitives.ReadUInt16LittleEndian(header[10..])
            };

            var options = datagram.AsSpan(pos + 30, optionSize).ToArray();
            if (!DecodeOptions(options, packet)) return [];
            packet.Payload = datagram.AsSpan(pos + 30 + optionSize, payloadSize).ToArray();

            var expected = Sign(keys, keys.SessionKey, header, options, keys.LocalSignature, packet.Payload);
            if (!expected.AsSpan().SequenceEqual(signature)) return [];

            packets.Add(packet);
            pos += 30 + optionSize + payloadSize;
        }
        return packets;
    }

    private static bool DecodeOptions(byte[] data, PrudpPacket packet)
    {
        var pos = 0;
        var hasSignature = false;
        var hasFragment = false;
        while (pos < data.Length)
        {
            if (data.Length - pos < 2) return false;
            var type = data[pos];
            var length = data[pos + 1];
            pos += 2;
            if (data.Length - pos < length) return false;
            switch (type)
            {
                case OptionConnectionSig when length == 16:
                    packet.ConnectionSignature = data.AsSpan(pos, 16).ToArray();
                    hasSignature = true;
                    break;
                case OptionFragmentId when length == 1:
                    packet.FragmentId = data[pos];
                    hasFragment = true;
                    break;
                case OptionSupport when length == 4:
                case OptionUnreliableSeqId when length == 2:
                case OptionMaxSubstreamId when length == 1:
                case 128 when length == 16: // lite connection signature
                    break;
                default:
                    return false;
            }
            pos += length;
        }
        if (packet.Type is PacketType.Syn or PacketType.Connect && !hasSignature) return false;
        if (packet.Type == PacketType.Data && !hasFragment) return false;
        return true;
    }
}

/// <summary>
/// PRUDP v0 as the Wii U friends server speaks it: 4 byte signatures (HMAC-MD5 of the payload for data
/// packets) and a one byte checksum.
/// </summary>
internal sealed class PrudpCodecV0 : IPrudpCodec
{
    public int SignatureSize => 4;

    public byte[] Encode(PrudpPacket packet, PrudpKeys keys)
    {
        if (packet.Type == PacketType.Data && !packet.Has(PacketFlags.Ack))
            packet.Flags |= PacketFlags.HasSize;

        var data = new List<byte>
        {
            (byte)(packet.SourcePort | (packet.SourceType << 4)),
            (byte)(packet.DestPort | (packet.DestType << 4))
        };
        data.AddRange(BitConverter.GetBytes((ushort)((byte)packet.Type | ((ushort)packet.Flags << 4))));
        data.Add(packet.SessionId);
        data.AddRange(PacketSignature(packet, keys, keys.RemoteSignature));
        data.AddRange(BitConverter.GetBytes(packet.PacketId));
        if (packet.Type is PacketType.Syn or PacketType.Connect)
        {
            var signature = new byte[4];
            packet.ConnectionSignature.AsSpan(0, Math.Min(4, packet.ConnectionSignature.Length)).CopyTo(signature);
            data.AddRange(signature);
        }
        if (packet.Type == PacketType.Data) data.Add(packet.FragmentId);
        if (packet.Has(PacketFlags.HasSize)) data.AddRange(BitConverter.GetBytes((ushort)packet.Payload.Length));
        data.AddRange(packet.Payload);
        var bytes = data.ToArray();
        return [.. bytes, Checksum(bytes, keys)];
    }

    private static byte[] PacketSignature(PrudpPacket packet, PrudpKeys keys, byte[] connectionSignature)
    {
        if (packet.Type == PacketType.Data)
        {
            if (packet.Payload.Length == 0) return BitConverter.GetBytes(0x12345678u);
            return HMACMD5.HashData(keys.SignatureKey, packet.Payload)[..4];
        }
        return connectionSignature.Length > 0 ? connectionSignature[..4] : new byte[4];
    }

    private static byte Checksum(ReadOnlySpan<byte> data, PrudpKeys keys)
    {
        uint words = 0;
        var aligned = data.Length & ~3;
        for (var i = 0; i < aligned; i += 4) words += BinaryPrimitives.ReadUInt32LittleEndian(data[i..]);
        uint checksum = keys.SignatureBase;
        for (var i = aligned; i < data.Length; i++) checksum += data[i];
        checksum += (words & 0xFF) + ((words >> 8) & 0xFF) + ((words >> 16) & 0xFF) + (words >> 24);
        return (byte)checksum;
    }

    public List<PrudpPacket> Decode(byte[] datagram, PrudpKeys keys)
    {
        var packets = new List<PrudpPacket>();
        var pos = 0;
        while (datagram.Length - pos >= 12)
        {
            var span = datagram.AsSpan(pos);
            var typeFlags = BinaryPrimitives.ReadUInt16LittleEndian(span[2..]);
            var packet = new PrudpPacket
            {
                SourceType = (byte)(span[0] >> 4),
                SourcePort = (byte)(span[0] & 0xF),
                DestType = (byte)(span[1] >> 4),
                DestPort = (byte)(span[1] & 0xF),
                Flags = (PacketFlags)(typeFlags >> 4),
                Type = (PacketType)(typeFlags & 0xF),
                SessionId = span[4],
                PacketId = BinaryPrimitives.ReadUInt16LittleEndian(span[9..])
            };
            var signature = span.Slice(5, 4).ToArray();
            var offset = 11;
            if (packet.Type is PacketType.Syn or PacketType.Connect)
            {
                if (span.Length < offset + 4) return [];
                packet.ConnectionSignature = span.Slice(offset, 4).ToArray();
                offset += 4;
            }
            if (packet.Type == PacketType.Data)
            {
                if (span.Length < offset + 1) return [];
                packet.FragmentId = span[offset++];
            }
            int payloadSize;
            if (packet.Has(PacketFlags.HasSize))
            {
                if (span.Length < offset + 2) return [];
                payloadSize = BinaryPrimitives.ReadUInt16LittleEndian(span[offset..]);
                offset += 2;
            }
            else
            {
                payloadSize = span.Length - offset - 1;
            }
            if (payloadSize < 0 || span.Length < offset + payloadSize + 1) return [];
            if (span[offset + payloadSize] != Checksum(span[..(offset + payloadSize)], keys)) return [];
            packet.Payload = span.Slice(offset, payloadSize).ToArray();
            if (!PacketSignature(packet, keys, keys.LocalSignature).AsSpan().SequenceEqual(signature)) return [];
            packets.Add(packet);
            pos += offset + payloadSize + 1;
        }
        return packets;
    }
}
