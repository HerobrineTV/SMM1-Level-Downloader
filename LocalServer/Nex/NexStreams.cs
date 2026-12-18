using System.Buffers.Binary;
using System.Text;

namespace SMMDownloader.LocalServer.Nex;

/// <summary>Little endian NEX serialization (strings, buffers, lists, structures).</summary>
internal sealed class NexWriter(NexSettings settings)
{
    private readonly MemoryStream _data = new();

    public NexSettings Settings { get; } = settings;
    public int Length => (int)_data.Length;
    public byte[] ToArray() => _data.ToArray();

    public void Bytes(ReadOnlySpan<byte> data) => _data.Write(data);
    public void U8(byte value) => _data.WriteByte(value);
    public void S8(sbyte value) => _data.WriteByte((byte)value);
    public void Bool(bool value) => U8(value ? (byte)1 : (byte)0);

    public void U16(ushort value)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, value);
        Bytes(b);
    }

    public void S16(short value) => U16((ushort)value);

    public void U32(uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        Bytes(b);
    }

    public void S32(int value) => U32((uint)value);

    public void U64(ulong value)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(b, value);
        Bytes(b);
    }

    public void S64(long value) => U64((ulong)value);

    public void Pid(ulong pid)
    {
        if (Settings.PidSize == 8) U64(pid);
        else U32((uint)pid);
    }

    public void Result(uint code) => U32(code);
    public void DateTime(NexDateTime value) => U64(value.Value);

    public void String(string? value)
    {
        if (value is null)
        {
            U16(0);
            return;
        }
        var data = Encoding.UTF8.GetBytes(value + "\0");
        U16((ushort)data.Length);
        Bytes(data);
    }

    public void StationUrl(StationUrl url) => String(url.ToString());

    public void Buffer(ReadOnlySpan<byte> data)
    {
        U32((uint)data.Length);
        Bytes(data);
    }

    public void QBuffer(ReadOnlySpan<byte> data)
    {
        U16((ushort)data.Length);
        Bytes(data);
    }

    public void List<T>(IReadOnlyCollection<T> items, Action<NexWriter, T> write)
    {
        U32((uint)items.Count);
        foreach (var item in items) write(this, item);
    }

    /// <summary>
    /// Writes one structure level. NEX 3.5+ wraps it in a version byte and a size; older versions write
    /// the fields inline. Derived structures call this once per level of their hierarchy.
    /// </summary>
    public void Structure(byte version, Action<NexWriter> body)
    {
        if (!Settings.VersionedStructures)
        {
            body(this);
            return;
        }
        var inner = new NexWriter(Settings);
        body(inner);
        U8(version);
        Buffer(inner.ToArray());
    }
}

internal sealed class NexReader(byte[] data, NexSettings settings, int offset = 0)
{
    private int _pos = offset;

    public NexSettings Settings { get; } = settings;
    public int Position => _pos;
    public int Remaining => data.Length - _pos;
    public bool Eof => _pos >= data.Length;

    public ReadOnlySpan<byte> Read(int count)
    {
        if (count < 0 || count > Remaining)
            throw new EndOfStreamException($"Need {count} bytes, {Remaining} left");
        var span = data.AsSpan(_pos, count);
        _pos += count;
        return span;
    }

    public byte[] ReadBytes(int count) => Read(count).ToArray();
    public byte U8() => Read(1)[0];
    public sbyte S8() => (sbyte)U8();
    public bool Bool() => U8() != 0;
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Read(2));
    public short S16() => (short)U16();
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Read(4));
    public int S32() => (int)U32();
    public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Read(8));
    public long S64() => (long)U64();
    public ulong Pid() => Settings.PidSize == 8 ? U64() : U32();
    public NexDateTime DateTime() => new(U64());

    public string? String()
    {
        var length = U16();
        if (length == 0) return null;
        var bytes = Read(length);
        // Drop the null terminator.
        return Encoding.UTF8.GetString(bytes[..^1]);
    }

    public StationUrl StationUrl() => Nex.StationUrl.Parse(String());
    public byte[] Buffer() => ReadBytes((int)U32());
    public byte[] QBuffer() => ReadBytes(U16());

    public List<T> List<T>(Func<NexReader, T> read)
    {
        var count = U32();
        if (count > 100_000) throw new InvalidDataException("List too long");
        var list = new List<T>((int)count);
        for (var i = 0; i < count; i++) list.Add(read(this));
        return list;
    }

    /// <summary>Reads one structure level (see <see cref="NexWriter.Structure"/>).</summary>
    public T Structure<T>(Func<NexReader, T> body)
    {
        if (!Settings.VersionedStructures) return body(this);
        U8(); // version
        var inner = new NexReader(Buffer(), Settings);
        return body(inner);
    }

    /// <summary>Skips an AnyDataHolder (class name, then two nested size prefixes).</summary>
    public string? SkipAnyData()
    {
        var name = String();
        U32();
        Buffer();
        return name;
    }
}
