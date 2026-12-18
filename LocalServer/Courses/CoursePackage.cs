using System.Buffers.Binary;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>
/// An original SMM1 course file as Nintendo's server stored it: four ASH0 members in the order
/// thumbnail0 (strip), course_data, course_data_sub, thumbnail1. The game checks the sizes and
/// CRC32 values of the compressed members against the meta binary, so they are read from the file.
/// </summary>
public sealed class CoursePackage
{
    public const int CdtSize = 0x15000;
    public const int TnlSize = 51200;
    private static readonly int[] MemberSizes = [TnlSize, CdtSize, CdtSize, TnlSize];

    private CoursePackage(int length, int[] starts, int[] lengths, uint[] crcs, int gameStyle, int theme, DateTime? createdAt)
    {
        CreatedAt = createdAt;
        Length = length;
        Starts = starts;
        Lengths = lengths;
        Crcs = crcs;
        GameStyle = gameStyle;
        Theme = theme;
    }

    public int Length { get; }
    /// <summary>Member offsets in file order (strip, main, sub, thumbnail).</summary>
    public IReadOnlyList<int> Starts { get; }
    public IReadOnlyList<int> Lengths { get; }
    public IReadOnlyList<uint> Crcs { get; }
    /// <summary>0 SMB1, 1 SMB3, 2 SMW, 3 NSMBU.</summary>
    public int GameStyle { get; }
    public int Theme { get; }

    /// <summary>When the course was last saved in the editor (course header), if the date is valid.</summary>
    public DateTime? CreatedAt { get; }

    /// <summary>Decodes all four members and fails with <see cref="InvalidDataException"/> on anything unexpected.</summary>
    public static CoursePackage Parse(byte[] file)
    {
        if (file.Length is < 64 or > 4 * 1024 * 1024) throw new InvalidDataException("Course file has an invalid size.");

        var starts = new int[4];
        var lengths = new int[4];
        var crcs = new uint[4];
        byte[]? main = null;
        var position = 0;
        for (var i = 0; i < 4; i++)
        {
            var decoded = Ash0.Decode(file, position, MemberSizes[i], out var end);
            if (i < 3 ? !Ash0.HasHeaderAt(file, end) : end != file.Length)
            {
                throw new InvalidDataException("Course file members are not where they should be.");
            }
            starts[i] = position;
            lengths[i] = end - position;
            crcs[i] = Crc32.Compute(file.AsSpan(position, lengths[i]));
            if (i == 1) main = decoded;
            position = end;
        }

        CheckCdt(main!);
        var style = StyleOf(main!.AsSpan(0x6A, 2));
        return new CoursePackage(file.Length, starts, lengths, crcs, style, main![0x6D], ReadDate(main!));
    }

    private static DateTime? ReadDate(byte[] cdt)
    {
        int year = BinaryPrimitives.ReadUInt16BigEndian(cdt.AsSpan(0x10)), month = cdt[0x12], day = cdt[0x13];
        if (year is < 2015 or > 2100 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateTime(year, month, day, Math.Min((int)cdt[0x14], 23), Math.Min((int)cdt[0x15], 59), 0);
    }

    /// <summary>The 44 byte meta binary of a course object (big endian).</summary>
    public byte[] MetaBinary()
    {
        var meta = new byte[44];
        uint[] values =
        [
            (uint)GameStyle, (uint)Theme,
            (uint)Lengths[1], (uint)Lengths[2], (uint)Lengths[0], (uint)Lengths[3],
            1,
            Crcs[1], Crcs[2], Crcs[0], Crcs[3]
        ];
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(meta.AsSpan(i * 4), values[i]);
        return meta;
    }

    private static int StyleOf(ReadOnlySpan<byte> code) => (char)code[0] switch
    {
        'M' when code[1] == '1' => 0,
        'M' when code[1] == '3' => 1,
        'M' when code[1] == 'W' => 2,
        'W' when code[1] == 'U' => 3,
        _ => throw new InvalidDataException("Unknown game style in course data.")
    };

    private static void CheckCdt(byte[] cdt)
    {
        if (cdt[7] != 0x0B) throw new InvalidDataException("Course data has no Wii U marker.");
        var stored = BinaryPrimitives.ReadUInt32BigEndian(cdt.AsSpan(8));
        if (stored != Crc32.Compute(cdt.AsSpan(0x10))) throw new InvalidDataException("Course data checksum is wrong.");
    }
}

/// <summary>
/// Strict ASH0 decoder (9 bit symbols, 11 bit distances) that also reports where the frame ends,
/// so the members of a course file are found by decoding instead of searching for "ASH0".
/// Same algorithm as the app's StrictAsh0Decoder.
/// </summary>
internal static class Ash0
{
    private const uint Magic = 0x41534830;

    public static bool HasHeaderAt(byte[] data, int at) =>
        at >= 0 && data.Length - at >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) == Magic;

    public static byte[] Decode(byte[] data, int start, int expectedSize, out int frameEnd)
    {
        if (start < 0 || data.Length - start < 20 || (start & 3) != 0 || !HasHeaderAt(data, start))
            throw new InvalidDataException("No ASH0 header.");
        if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 4)) != (uint)expectedSize)
            throw new InvalidDataException("Unexpected ASH0 size.");
        var offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 8));
        if (offset < 16 || (offset & 3) != 0 || offset > (uint)(data.Length - start - 4))
            throw new InvalidDataException("Invalid ASH0 stream offset.");

        var middle = start + (int)offset;
        var symbols = new BitCursor(data, start + 12, middle);
        var distances = new BitCursor(data, middle, data.Length);
        var symbolTree = Tree.Read(symbols, 9);
        var distanceTree = Tree.Read(distances, 11);

        var output = new byte[expectedSize];
        var filled = 0;
        while (filled < expectedSize)
        {
            var code = symbolTree.Next(symbols);
            if (code < 256)
            {
                output[filled++] = (byte)code;
                continue;
            }
            var distance = distanceTree.Next(distances) + 1;
            var count = code - 253;
            if (distance > filled || count > expectedSize - filled) throw new InvalidDataException("Invalid ASH0 reference.");
            for (var i = 0; i < count; i++, filled++) output[filled] = output[filled - distance];
        }

        if (symbols.FinishWord() != middle) throw new InvalidDataException("Invalid ASH0 padding.");
        frameEnd = distances.FinishWord();
        return output;
    }

    private sealed class BitCursor(byte[] data, int beginByte, int endByte)
    {
        private long _bit = (long)beginByte * 8;
        private readonly long _limit = (long)endByte * 8;

        public int Bit()
        {
            if (_bit >= _limit) throw new InvalidDataException("ASH0 data ends early.");
            var position = _bit++;
            return (data[position >> 3] >> (7 - (int)(position & 7))) & 1;
        }

        public int Bits(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++) value = (value << 1) | Bit();
            return value;
        }

        public int FinishWord()
        {
            while ((_bit & 31) != 0)
            {
                if (Bit() != 0) throw new InvalidDataException("Invalid ASH0 padding.");
            }
            return (int)(_bit / 8);
        }
    }

    /// <summary>Children are node indexes (&gt;= 0) or complemented leaf values (&lt; 0).</summary>
    private sealed class Tree
    {
        private readonly int[] _left;
        private readonly int[] _right;
        private int _count;

        private Tree(int capacity)
        {
            _left = new int[capacity];
            _right = new int[capacity];
        }

        public static Tree Read(BitCursor cursor, int leafBits)
        {
            var tree = new Tree(1 << leafBits);
            if (cursor.Bit() == 0) throw new InvalidDataException("Malformed ASH0 tree.");
            tree.Branch(cursor, leafBits, 1);
            return tree;
        }

        private int Branch(BitCursor cursor, int leafBits, int depth)
        {
            if (depth > 64 || _count >= _left.Length) throw new InvalidDataException("Malformed ASH0 tree.");
            var index = _count++;
            _left[index] = Child(cursor, leafBits, depth);
            _right[index] = Child(cursor, leafBits, depth);
            return index;
        }

        private int Child(BitCursor cursor, int leafBits, int depth) =>
            cursor.Bit() != 0 ? Branch(cursor, leafBits, depth + 1) : ~cursor.Bits(leafBits);

        public int Next(BitCursor cursor)
        {
            var node = 0;
            while (node >= 0) node = cursor.Bit() == 0 ? _left[node] : _right[node];
            return ~node;
        }
    }
}

/// <summary>CRC-32/ISO-HDLC, as zlib computes it.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = Build();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data) crc = Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] Build()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var bit = 0; bit < 8; bit++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
