using System.Buffers.Binary;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using SkiaSharp;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// Builds disposable SMM1-shaped packages from scratch (no Nintendo data): literal-only ASH0 frames,
/// CDTs with a valid header and CRC, and TNLs wrapping baseline JPEGs encoded by Skia.
/// </summary>
internal static class SyntheticCourse
{
    // Avalonia belongs to the thread that sets it up. The tests run on changing pool threads, so it gets
    // one of its own that keeps working through the dispatcher queue.
    private static readonly Lazy<bool> AvaloniaReady = new(() =>
    {
        var ready = new TaskCompletionSource();
        new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<Application>()
                    .UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
                ready.SetResult();
            }
            catch (Exception ex)
            {
                ready.SetException(ex);
                return;
            }

            Dispatcher.UIThread.MainLoop(CancellationToken.None);
        }) { IsBackground = true, Name = "Avalonia UI" }.Start();
        ready.Task.GetAwaiter().GetResult();
        return true;
    });

    public static void EnsureAvalonia() => _ = AvaloniaReady.Value;

    /// <summary>Runs code that creates or changes controls on Avalonia's own thread.</summary>
    public static void OnUiThread(Action action)
    {
        EnsureAvalonia();
        Dispatcher.UIThread.Invoke(action);
    }

    public static byte[] Cdt(int seed, uint objectCount = 3)
    {
        var data = new byte[CourseRoles.CdtSize];
        var random = new Random(seed);
        random.NextBytes(data.AsSpan(0x10));
        data.AsSpan(0, 8).Clear();
        data[7] = 0x0B;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0xEC), objectCount);
        SealCdt(data);
        return data;
    }

    public static void SealCdt(byte[] cdt) =>
        BinaryPrimitives.WriteUInt32BigEndian(cdt.AsSpan(8), Crc32.Compute(cdt.AsSpan(0x10)));

    public static byte[] Jpeg(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(color);
            using var paint = new SKPaint { Color = SKColors.White };
            canvas.DrawRect(width / 4f, height / 4f, width / 2f, height / 2f, paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 80);
        return encoded.ToArray();
    }

    public static byte[] Tnl(byte[] jpeg)
    {
        var data = new byte[CourseRoles.TnlSize];
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)jpeg.Length);
        jpeg.CopyTo(data, 8);
        SealTnl(data);
        return data;
    }

    public static void SealTnl(byte[] tnl) =>
        BinaryPrimitives.WriteUInt32BigEndian(tnl, Crc32.Compute(tnl.AsSpan(4)));

    public static byte[][] Members(int seed = 1) =>
    [
        Tnl(Jpeg(720, 81, SKColors.SkyBlue)),
        Cdt(seed),
        Cdt(seed + 100, 0),
        Tnl(Jpeg(320, 240, SKColors.OrangeRed))
    ];

    public static byte[] Package(byte[][] members) => members.SelectMany(Ash).ToArray();

    public static byte[] Package(int seed = 1) => Package(Members(seed));

    /// <summary>
    /// Literal-only ASH0 frame: a complete 9-level symbol tree (code = 9-bit value) and a two-leaf
    /// distance tree, each stream zero-padded to a 32-bit boundary.
    /// </summary>
    public static byte[] Ash(byte[] payload)
    {
        var symbols = new BitWriter();
        WriteBalancedTree(symbols, 0, 9, 9);
        foreach (var value in payload)
        {
            symbols.Write(value, 9);
        }

        var symbolBytes = symbols.ToPaddedArray();
        var distances = new BitWriter();
        distances.Write(1, 1);
        distances.Write(0, 1);
        distances.Write(0, 11);
        distances.Write(0, 1);
        distances.Write(1, 11);
        var distanceBytes = distances.ToPaddedArray();

        var frame = new byte[12 + symbolBytes.Length + distanceBytes.Length];
        "ASH0"u8.CopyTo(frame);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(8), (uint)(12 + symbolBytes.Length));
        symbolBytes.CopyTo(frame, 12);
        distanceBytes.CopyTo(frame, 12 + symbolBytes.Length);
        return frame;
    }

    private static void WriteBalancedTree(BitWriter writer, int prefix, int depth, int width)
    {
        if (depth == 0)
        {
            writer.Write(0, 1);
            writer.Write(prefix, width);
            return;
        }

        writer.Write(1, 1);
        WriteBalancedTree(writer, prefix << 1, depth - 1, width);
        WriteBalancedTree(writer, (prefix << 1) | 1, depth - 1, width);
    }

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _bitCount;

        public void Write(int value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--)
            {
                if ((_bitCount & 7) == 0)
                {
                    _bytes.Add(0);
                }

                if (((value >> i) & 1) != 0)
                {
                    _bytes[^1] |= (byte)(0x80 >> (_bitCount & 7));
                }

                _bitCount++;
            }
        }

        public byte[] ToPaddedArray()
        {
            while (_bytes.Count % 4 != 0)
            {
                _bytes.Add(0);
            }

            return _bytes.ToArray();
        }
    }
}
