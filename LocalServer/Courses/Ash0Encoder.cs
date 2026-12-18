using System.Buffers.Binary;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>
/// ASH0 encoder for the layout <see cref="Ash0"/> reads: header ("ASH0", size, offset of the distance
/// stream), then a Huffman coded stream of 9 bit symbols (bytes, or copy lengths 3..258) and a Huffman
/// coded stream of 11 bit copy distances (1..2048), each padded to 32 bits.
/// </summary>
internal static class Ash0Encoder
{
    private const int MinMatch = 3;
    private const int MaxMatch = 258;
    private const int Window = 2048;
    private const int MaxChain = 96;

    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        var symbols = new List<int>(data.Length);
        var distances = new List<int>();
        Tokenize(data, symbols, distances);

        var symbolTree = Huffman.Build(symbols, 512);
        var distanceTree = Huffman.Build(distances, 2048);

        var symbolBits = new BitWriter();
        symbolTree.WriteTree(symbolBits, 9);
        foreach (var s in symbols) symbolTree.WriteCode(symbolBits, s);
        var symbolBytes = symbolBits.ToPaddedArray();

        var distanceBits = new BitWriter();
        distanceTree.WriteTree(distanceBits, 11);
        foreach (var d in distances) distanceTree.WriteCode(distanceBits, d);
        var distanceBytes = distanceBits.ToPaddedArray();

        var output = new byte[12 + symbolBytes.Length + distanceBytes.Length];
        BinaryPrimitives.WriteUInt32BigEndian(output, 0x41534830);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(4), (uint)data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(8), (uint)(12 + symbolBytes.Length));
        symbolBytes.CopyTo(output, 12);
        distanceBytes.CopyTo(output, 12 + symbolBytes.Length);
        return output;
    }

    /// <summary>Greedy LZ77 with hash chains over the last 2048 bytes.</summary>
    private static void Tokenize(ReadOnlySpan<byte> data, List<int> symbols, List<int> distances)
    {
        var head = new int[1 << 15];
        Array.Fill(head, -1);
        var previous = new int[data.Length];
        static int Hash(ReadOnlySpan<byte> d, int i) => ((d[i] << 10) ^ (d[i + 1] << 5) ^ d[i + 2]) & 0x7FFF;

        void Insert(ReadOnlySpan<byte> d, int i)
        {
            if (i + 2 >= d.Length) return;
            var h = Hash(d, i);
            previous[i] = head[h];
            head[h] = i;
        }

        var pos = 0;
        while (pos < data.Length)
        {
            int bestLength = 0, bestDistance = 0;
            if (pos + MinMatch <= data.Length)
            {
                var candidate = head[Hash(data, pos)];
                var limit = Math.Min(MaxMatch, data.Length - pos);
                for (var chain = 0; candidate >= 0 && pos - candidate <= Window && chain < MaxChain; chain++)
                {
                    var length = 0;
                    while (length < limit && data[candidate + length] == data[pos + length]) length++;
                    if (length > bestLength)
                    {
                        bestLength = length;
                        bestDistance = pos - candidate;
                        if (length == limit) break;
                    }
                    candidate = previous[candidate];
                }
            }

            if (bestLength >= MinMatch)
            {
                symbols.Add(bestLength + 253);
                distances.Add(bestDistance - 1);
                for (var i = 0; i < bestLength; i++) Insert(data, pos + i);
                pos += bestLength;
            }
            else
            {
                symbols.Add(data[pos]);
                Insert(data, pos);
                pos++;
            }
        }
    }

    private sealed class Huffman
    {
        private sealed class Node(int value, long weight, Node? left = null, Node? right = null)
        {
            public int Value { get; } = value;
            public long Weight { get; } = weight;
            public Node? Left { get; } = left;
            public Node? Right { get; } = right;
        }

        private readonly Node _root;
        private readonly Dictionary<int, (ulong Bits, int Length)> _codes = new();

        private Huffman(Node root)
        {
            _root = root;
            Assign(root, 0, 0);
        }

        public static Huffman Build(List<int> values, int alphabet)
        {
            var counts = new long[alphabet];
            foreach (var v in values) counts[v]++;
            var queue = new PriorityQueue<Node, (long, int)>();
            var order = 0;
            for (var v = 0; v < alphabet; v++)
            {
                if (counts[v] > 0) queue.Enqueue(new Node(v, counts[v]), (counts[v], order++));
            }
            // The decoder needs a branch at the root: at least two leaves.
            for (var v = 0; queue.Count < 2; v++)
            {
                if (counts[v] == 0) queue.Enqueue(new Node(v, 0), (0, order++));
            }
            while (queue.Count > 1)
            {
                var a = queue.Dequeue();
                var b = queue.Dequeue();
                var parent = new Node(-1, a.Weight + b.Weight, a, b);
                queue.Enqueue(parent, (parent.Weight, order++));
            }
            return new Huffman(queue.Dequeue());
        }

        private void Assign(Node node, ulong bits, int length)
        {
            if (node.Left == null)
            {
                if (length > 64) throw new InvalidOperationException("Huffman code too long.");
                _codes[node.Value] = (bits, length);
                return;
            }
            Assign(node.Left, bits << 1, length + 1);
            Assign(node.Right!, (bits << 1) | 1, length + 1);
        }

        public void WriteTree(BitWriter writer, int leafBits) => WriteNode(writer, _root, leafBits);

        private static void WriteNode(BitWriter writer, Node node, int leafBits)
        {
            if (node.Left == null)
            {
                writer.Write(0, 1);
                writer.Write((ulong)node.Value, leafBits);
                return;
            }
            writer.Write(1, 1);
            WriteNode(writer, node.Left, leafBits);
            WriteNode(writer, node.Right!, leafBits);
        }

        public void WriteCode(BitWriter writer, int value)
        {
            var (bits, length) = _codes[value];
            writer.Write(bits, length);
        }
    }

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _current;
        private int _used;

        public void Write(ulong value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                _current = (_current << 1) | (int)((value >> i) & 1);
                if (++_used == 8)
                {
                    _bytes.Add((byte)_current);
                    _current = 0;
                    _used = 0;
                }
            }
        }

        public byte[] ToPaddedArray()
        {
            if (_used > 0) Write(0, 8 - _used);
            while (_bytes.Count % 4 != 0) _bytes.Add(0);
            return _bytes.ToArray();
        }
    }
}
