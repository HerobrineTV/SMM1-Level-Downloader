using System.Buffers.Binary;
using System.Security.Cryptography;
using Avalonia.Media.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>
/// 4x upscaling of course thumbnails with Real-ESRGAN (realesr-general-x4v3, BSD-3-Clause, run locally with
/// ONNX Runtime on the CPU). Results are kept in the thumbnail disk cache, keyed by a hash of the JPEG, so
/// every image is upscaled once. One image runs at a time; nothing here touches the network.
/// </summary>
public sealed class ThumbnailUpscaler : IDisposable
{
    public const int Scale = 4;
    private const int MaxInputAxis = 1024;
    private readonly string _modelPath;
    private readonly ThumbnailDiskCache _cache;
    private readonly SemaphoreSlim _single = new(1, 1);
    private readonly object _sessionGate = new();
    private InferenceSession? _session;
    private bool _unavailable;
    private bool _disposed;

    public ThumbnailUpscaler(string modelPath, ThumbnailDiskCache cache)
    {
        _modelPath = modelPath;
        _cache = cache;
    }

    public bool IsAvailable => !_unavailable && File.Exists(_modelPath);

    /// <summary>
    /// The upscaled image for a TNL file or a bare JPEG, from the cache or freshly computed. Returns null when
    /// the input is not a usable JPEG, the model is missing, or the work was cancelled.
    /// </summary>
    public async Task<Bitmap?> UpscaleAsync(byte[] tnlOrJpeg, CancellationToken cancellationToken)
    {
        if (!TryGetJpeg(tnlOrJpeg, out var jpeg))
        {
            return null;
        }

        var key = Convert.ToHexString(SHA256.HashData(jpeg.Span))[..32].ToLowerInvariant();
        var cached = _cache.TryLoadUpscaled(key);
        var bitmap = cached == null ? null : TryCreateBitmap(cached);
        if (bitmap != null)
        {
            return bitmap;
        }

        if (!IsAvailable)
        {
            return null;
        }

        await _single.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var encoded = await Task.Run(() => Run(jpeg), cancellationToken).ConfigureAwait(false);
            if (encoded == null)
            {
                return null;
            }

            _cache.StoreUpscaled(key, encoded);
            return TryCreateBitmap(encoded);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _single.Release();
        }
    }

    public void Dispose()
    {
        lock (_sessionGate)
        {
            _disposed = true;
            _session?.Dispose();
            _session = null;
        }
    }

    private byte[]? Run(ReadOnlyMemory<byte> jpeg)
    {
        using var source = Decode(jpeg);
        if (source == null)
        {
            return null;
        }

        var width = source.Width;
        var height = source.Height;
        var pixels = source.GetPixelSpan();
        var plane = width * height;
        var input = new DenseTensor<float>(new[] { 1, 3, height, width });
        var inputSpan = input.Buffer.Span;
        for (var p = 0; p < plane; p++)
        {
            inputSpan[p] = pixels[p * 4] / 255f;
            inputSpan[plane + p] = pixels[p * 4 + 1] / 255f;
            inputSpan[2 * plane + p] = pixels[p * 4 + 2] / 255f;
        }

        var session = Session();
        if (session == null)
        {
            return null;
        }

        using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor("input", input) });
        var outWidth = width * Scale;
        var outHeight = height * Scale;
        if (results[0].AsTensor<float>() is not DenseTensor<float> output ||
            output.Dimensions.Length != 4 || output.Dimensions[2] != outHeight || output.Dimensions[3] != outWidth)
        {
            return null;
        }

        var outPlane = outWidth * outHeight;
        var outputSpan = output.Buffer.Span;
        var info = new SKImageInfo(outWidth, outHeight, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var target = new byte[outPlane * 4];
        for (var p = 0; p < outPlane; p++)
        {
            target[p * 4] = ToByte(outputSpan[p]);
            target[p * 4 + 1] = ToByte(outputSpan[outPlane + p]);
            target[p * 4 + 2] = ToByte(outputSpan[2 * outPlane + p]);
            target[p * 4 + 3] = 255;
        }

        using var image = SKImage.FromPixelCopy(info, target, outWidth * 4);
        using var data = image?.Encode(SKEncodedImageFormat.Webp, 92);
        return data?.ToArray();
    }

    private InferenceSession? Session()
    {
        lock (_sessionGate)
        {
            if (_session != null || _unavailable || _disposed)
            {
                return _session;
            }

            try
            {
                var options = new SessionOptions
                {
                    // Leave most cores to the UI, downloads and the game.
                    IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
                    InterOpNumThreads = 1,
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
                };
                _session = new InferenceSession(_modelPath, options);
            }
            catch (Exception)
            {
                // Missing native runtime or a damaged model: thumbnails simply stay at their original size.
                _unavailable = true;
            }

            return _session;
        }
    }

    private static SKBitmap? Decode(ReadOnlyMemory<byte> jpeg)
    {
        using var data = SKData.CreateCopy(jpeg.Span);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Jpeg)
        {
            return null;
        }

        var size = codec.Info;
        if (size.Width <= 0 || size.Height <= 0 || size.Width > MaxInputAxis || size.Height > MaxInputAxis)
        {
            return null;
        }

        var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) is SKCodecResult.Success or SKCodecResult.IncompleteInput)
        {
            return bitmap;
        }

        bitmap.Dispose();
        return null;
    }

    /// <summary>Accepts a TNL (CRC, length, JPEG) or a bare JPEG and returns the JPEG bytes.</summary>
    internal static bool TryGetJpeg(byte[] data, out ReadOnlyMemory<byte> jpeg)
    {
        jpeg = default;
        if (data.Length > 2 && data[0] == 0xFF && data[1] == 0xD8)
        {
            jpeg = data;
            return true;
        }

        if (data.Length < 10)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4));
        if (length < 4 || length > data.Length - 8 || data[8] != 0xFF || data[9] != 0xD8)
        {
            return false;
        }

        jpeg = data.AsMemory(8, (int)length);
        return true;
    }

    private static Bitmap? TryCreateBitmap(byte[] encoded)
    {
        try
        {
            using var stream = new MemoryStream(encoded, writable: false);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);
}
