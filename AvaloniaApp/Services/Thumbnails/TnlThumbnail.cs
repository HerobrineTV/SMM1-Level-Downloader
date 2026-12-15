using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

public enum TnlStatus
{
    Valid,
    WrongSize,
    InvalidWrapper,
    ChecksumMismatch,
    InvalidJpeg,
    UnexpectedDimensions,
    UnsupportedJpeg,
    DecodeFailed
}

public readonly record struct TnlInfo(TnlStatus Status, int JpegLength, int Width, int Height)
{
    public bool IsValid => Status == TnlStatus.Valid;
}

/// <summary>
/// Validates the SMM1 TNL thumbnail wrapper and its declared baseline JPEG before any pixel allocation.
/// Layout: [0,4) big-endian CRC32 of [4,51200), [4,8) big-endian JPEG length, [8,8+length) the JPEG.
/// </summary>
public static class TnlThumbnail
{
    public const int StandardWidth = 320;
    public const int StandardHeight = 240;
    public const int StripHeight = 81;
    public const int StripMaxWidth = 720;
    public const int MaxAxis = 1024;
    public const int MaxPixels = 1024 * 1024;

    public static TnlInfo Check(CourseRole role, ReadOnlySpan<byte> data)
    {
        if (role is not (CourseRole.Strip or CourseRole.Thumbnail))
        {
            throw new ArgumentOutOfRangeException(nameof(role));
        }

        if (data.Length != CourseRoles.TnlSize)
        {
            return Fail(TnlStatus.WrongSize);
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (length < 4 || length > (uint)(data.Length - 8))
        {
            return Fail(TnlStatus.InvalidWrapper);
        }

        var end = 8 + (int)length;
        if (data[8] != 0xFF || data[9] != 0xD8 || data[end - 2] != 0xFF || data[end - 1] != 0xD9)
        {
            return Fail(TnlStatus.InvalidWrapper);
        }

        // The checksum covers the whole container after the CRC, including padding past the JPEG.
        if (BinaryPrimitives.ReadUInt32BigEndian(data) != Crc32.Compute(data[4..]))
        {
            return Fail(TnlStatus.ChecksumMismatch);
        }

        var status = WalkJpeg(role, data, end, out var width, out var height);
        return status == TnlStatus.Valid
            ? new TnlInfo(TnlStatus.Valid, (int)length, width, height)
            : Fail(status);
    }

    /// <summary>
    /// Decodes a validated representation into a detached bitmap. Returns null and a status on failure.
    /// Only the declared JPEG slice reaches the image decoder.
    /// </summary>
    public static Bitmap? Decode(CourseRole role, ReadOnlySpan<byte> data, out TnlStatus status)
    {
        var info = Check(role, data);
        status = info.Status;
        if (!info.IsValid)
        {
            return null;
        }

        Bitmap? bitmap = null;
        try
        {
            using var stream = new MemoryStream(data.Slice(8, info.JpegLength).ToArray(), writable: false);
            bitmap = new Bitmap(stream);
            if (bitmap.PixelSize != new PixelSize(info.Width, info.Height))
            {
                bitmap.Dispose();
                status = TnlStatus.DecodeFailed;
                return null;
            }

            return bitmap;
        }
        catch
        {
            bitmap?.Dispose();
            status = TnlStatus.DecodeFailed;
            return null;
        }
    }

    private static TnlInfo Fail(TnlStatus status) => new(status, 0, 0, 0);

    /// <summary>
    /// Walks length-delimited markers: one baseline SOF0 with the expected geometry, then a single SOS
    /// whose entropy data may only contain byte stuffing and restart markers up to the final EOI.
    /// </summary>
    private static TnlStatus WalkJpeg(CourseRole role, ReadOnlySpan<byte> data, int end, out int width, out int height)
    {
        width = 0;
        height = 0;
        var at = 10;
        while (at < end - 2)
        {
            if (data[at++] != 0xFF)
            {
                return TnlStatus.InvalidJpeg;
            }

            while (at < end && data[at] == 0xFF)
            {
                at++;
            }

            if (at > end - 5)
            {
                return TnlStatus.InvalidJpeg;
            }

            int marker = data[at++];
            var length = (data[at] << 8) | data[at + 1];
            if (length < 2 || length > end - 2 - at || marker == 0 || marker is >= 0xD0 and <= 0xD9)
            {
                return TnlStatus.InvalidJpeg;
            }

            // Progressive, lossless, arithmetic, hierarchical and DNL are outside the accepted profile.
            if ((marker is >= 0xC1 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC)) || marker == 0xDC)
            {
                return TnlStatus.UnsupportedJpeg;
            }

            if (marker == 0xC0)
            {
                if (width != 0 || length < 11 || length != 8 + 3 * data[at + 7])
                {
                    return TnlStatus.InvalidJpeg;
                }

                height = (data[at + 3] << 8) | data[at + 4];
                width = (data[at + 5] << 8) | data[at + 6];
                if (width == 0 || height == 0 || width > MaxAxis || height > MaxAxis || width * height > MaxPixels)
                {
                    return TnlStatus.UnexpectedDimensions;
                }

                var expected = role == CourseRole.Thumbnail
                    ? width == StandardWidth && height == StandardHeight
                    : height == StripHeight && width <= StripMaxWidth;
                if (!expected)
                {
                    return TnlStatus.UnexpectedDimensions;
                }
            }

            if (marker == 0xDA)
            {
                if (width == 0 || length < 8 || length != 6 + 2 * data[at + 2] || at + length >= end - 2)
                {
                    return TnlStatus.InvalidJpeg;
                }

                for (var pos = at + length; pos < end - 2; pos++)
                {
                    if (data[pos] != 0xFF)
                    {
                        continue;
                    }

                    while (pos < end - 2 && data[pos] == 0xFF)
                    {
                        pos++;
                    }

                    if (pos >= end - 2 || (data[pos] != 0 && data[pos] is < 0xD0 or > 0xD7))
                    {
                        return TnlStatus.InvalidJpeg;
                    }
                }

                return TnlStatus.Valid;
            }

            at += length;
        }

        return TnlStatus.InvalidJpeg;
    }
}
