using System.Buffers.Binary;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>
/// Strict ASH0 decoder for the SMM1 9-bit symbol / 11-bit distance profile. Unlike the lenient
/// <see cref="AshExtractor"/> used by the normal download pipeline, it requires the exact expected
/// output size, zero padding to the next 32-bit word in both streams and an exact frame end, so member
/// boundaries are proven by decoding instead of guessed from "ASH0" markers.
/// </summary>
public static class StrictAsh0Decoder
{
    private const uint Magic = 0x41534830; // "ASH0"
    private const int MaxTreeDepth = 64;

    public static bool HasHeaderAt(byte[] data, int at) =>
        at >= 0 && data.Length - at >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) == Magic;

    /// <summary>Decodes one frame at <paramref name="start"/>; <paramref name="frameEnd"/> is the tentative end.</summary>
    public static byte[] Decode(byte[] data, int start, int expectedSize, CancellationToken cancellationToken, out int frameEnd)
    {
        if (data.Length > Smm1CoursePackage.MaxInputBytes || expectedSize <= 0 || expectedSize > CourseRoles.CdtSize)
        {
            throw new PackageFormatException(PackageStatus.TooLarge);
        }

        if (start < 0 || start > data.Length || data.Length - start < 20)
        {
            throw new PackageFormatException(PackageStatus.Truncated);
        }

        if ((start & 3) != 0 || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start)) != Magic)
        {
            throw new PackageFormatException(PackageStatus.InvalidHeader);
        }

        if (data[start + 4] != 0)
        {
            throw new PackageFormatException(PackageStatus.UnsupportedProfile);
        }

        var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 4));
        if (size != (uint)expectedSize)
        {
            throw new PackageFormatException(PackageStatus.SizeMismatch);
        }

        var offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start + 8));
        if (offset < 16 || (offset & 3) != 0 || offset > (uint)(data.Length - start - 4))
        {
            throw new PackageFormatException(PackageStatus.InvalidOffset);
        }

        var middle = start + (int)offset;
        var symbols = new BitCursor(data, start + 12, middle);
        var distances = new BitCursor(data, middle, data.Length);
        var symbolTree = HuffmanTree.Read(symbols, 9);
        var distanceTree = HuffmanTree.Read(distances, 11);

        var output = new byte[expectedSize];
        var filled = 0;
        while (filled < expectedSize)
        {
            if ((filled & 0xFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var code = symbolTree.Next(symbols);
            if (code < 256)
            {
                output[filled++] = (byte)code;
                continue;
            }

            var distance = distanceTree.Next(distances) + 1;
            var count = code - 253;
            if (distance > filled)
            {
                throw new PackageFormatException(PackageStatus.InvalidReference);
            }

            if (count > expectedSize - filled)
            {
                throw new PackageFormatException(PackageStatus.SizeMismatch);
            }

            // Forward copy on purpose: overlapping references repeat recent output.
            for (var i = 0; i < count; i++, filled++)
            {
                output[filled] = output[filled - distance];
            }
        }

        if (symbols.FinishWord() != middle)
        {
            throw new PackageFormatException(PackageStatus.InvalidPadding);
        }

        frameEnd = distances.FinishWord();
        return output;
    }

    private sealed class BitCursor(byte[] data, int beginByte, int endByte)
    {
        private long _bit = (long)beginByte * 8;
        private readonly long _limit = (long)endByte * 8;

        public int Bit()
        {
            if (_bit >= _limit)
            {
                throw new PackageFormatException(PackageStatus.Truncated);
            }

            var position = _bit++;
            return (data[position >> 3] >> (7 - (int)(position & 7))) & 1;
        }

        public int Bits(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
            {
                value = (value << 1) | Bit();
            }

            return value;
        }

        /// <summary>Consumes zero padding up to the next 32-bit boundary and returns the byte position.</summary>
        public int FinishWord()
        {
            while ((_bit & 31) != 0)
            {
                if (Bit() != 0)
                {
                    throw new PackageFormatException(PackageStatus.InvalidPadding);
                }
            }

            return (int)(_bit / 8);
        }
    }

    /// <summary>Children are node indexes (>= 0) or complemented leaf values (&lt; 0).</summary>
    private sealed class HuffmanTree
    {
        private readonly int[] _left;
        private readonly int[] _right;
        private int _count;

        private HuffmanTree(int capacity)
        {
            _left = new int[capacity];
            _right = new int[capacity];
        }

        public static HuffmanTree Read(BitCursor cursor, int leafBits)
        {
            // A complete binary tree with at most 2^bits leaves has fewer than 2^bits branches.
            var tree = new HuffmanTree(1 << leafBits);
            if (cursor.Bit() == 0)
            {
                throw new PackageFormatException(PackageStatus.MalformedTree);
            }

            tree.ReadBranch(cursor, leafBits, 1);
            return tree;
        }

        private int ReadBranch(BitCursor cursor, int leafBits, int depth)
        {
            if (depth > MaxTreeDepth || _count >= _left.Length)
            {
                throw new PackageFormatException(PackageStatus.MalformedTree);
            }

            var index = _count++;
            _left[index] = ReadChild(cursor, leafBits, depth);
            _right[index] = ReadChild(cursor, leafBits, depth);
            return index;
        }

        private int ReadChild(BitCursor cursor, int leafBits, int depth) =>
            cursor.Bit() != 0 ? ReadBranch(cursor, leafBits, depth + 1) : ~cursor.Bits(leafBits);

        public int Next(BitCursor cursor)
        {
            var node = 0;
            while (node >= 0)
            {
                node = cursor.Bit() == 0 ? _left[node] : _right[node];
            }

            return ~node;
        }
    }
}
