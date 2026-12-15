using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SMMDownloader.Avalonia.Services.Thumbnails;

// Behavior follows the SMM1 package rules documented for NobleD4's MARIO-MAKER-D4TA-EDITOR
// (bounded Download Level previews). Independent implementation, see README credits.

/// <summary>Members of an original SMM1 course package, in archive order.</summary>
public enum CourseRole
{
    /// <summary>thumbnail0.tnl, the course overview strip (81 px high).</summary>
    Strip = 0,
    /// <summary>course_data.cdt</summary>
    Main = 1,
    /// <summary>course_data_sub.cdt</summary>
    Secondary = 2,
    /// <summary>thumbnail1.tnl, the 320x240 standard thumbnail.</summary>
    Thumbnail = 3
}

public enum PackageStatus
{
    Valid,
    TooLarge,
    InvalidHeader,
    UnsupportedProfile,
    InvalidOffset,
    Truncated,
    MalformedTree,
    InvalidReference,
    SizeMismatch,
    InvalidPadding,
    InvalidBoundary,
    MemberCount,
    InvalidCdt,
    ChecksumMismatch,
    Cancelled
}

public sealed class PackageFormatException(PackageStatus status) : Exception(status.ToString())
{
    public PackageStatus Status { get; } = status;
}

public static class CourseRoles
{
    public const int CdtSize = 0x15000; // 86,016
    public const int TnlSize = 51200;
    public const int TotalMemberBytes = 2 * CdtSize + 2 * TnlSize; // 274,432

    public static readonly string[] FileNames = ["thumbnail0.tnl", "course_data.cdt", "course_data_sub.cdt", "thumbnail1.tnl"];

    public static int Size(CourseRole role) => role is CourseRole.Main or CourseRole.Secondary ? CdtSize : TnlSize;
    public static string FileName(CourseRole role) => FileNames[(int)role];
}

/// <summary>One decompressed original member. Bytes are private and handed out as copies.</summary>
public sealed class ValidatedMember
{
    private readonly byte[] _bytes;

    internal ValidatedMember(CourseRole role, byte[] bytes, int frameStart, int frameEnd)
    {
        Role = role;
        _bytes = bytes;
        FrameStart = frameStart;
        FrameEnd = frameEnd;
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes));
    }

    public CourseRole Role { get; }
    public int Length => _bytes.Length;
    public int FrameStart { get; }
    public int FrameEnd { get; }
    public string Sha256 { get; }
    public ReadOnlySpan<byte> Span => _bytes;
    public byte[] CopyBytes() => (byte[])_bytes.Clone();
}

/// <summary>
/// A raw archived ASH0 capture whose four original members were decoded and validated.
/// The raw capture is kept byte-for-byte so a later Download can publish exactly what was fetched.
/// </summary>
public sealed class Smm1CoursePackage
{
    private readonly byte[] _raw;

    private Smm1CoursePackage(byte[] raw, string rawSha256, ValidatedMember[] members)
    {
        _raw = raw;
        RawSha256 = rawSha256;
        Members = Array.AsReadOnly(members);
    }

    public string RawSha256 { get; }
    public int RawLength => _raw.Length;
    public IReadOnlyList<ValidatedMember> Members { get; }
    public ValidatedMember this[CourseRole role] => Members[(int)role];
    public byte[] CopyRaw() => (byte[])_raw.Clone();

    /// <summary>Re-hashes the retained capture; false means the cached bytes can no longer be trusted.</summary>
    public bool VerifyRawIntegrity() =>
        string.Equals(Convert.ToHexString(SHA256.HashData(_raw)), RawSha256, StringComparison.Ordinal);

    public const int MaxInputBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Validates an exact four-member SMM1 package. Thumbnail member contents (TNL/JPEG) are not part of
    /// package validity: each representation is checked independently when it is displayed.
    /// </summary>
    public static Smm1CoursePackage Validate(ReadOnlySpan<byte> input, CancellationToken cancellationToken = default)
    {
        if (input.Length > MaxInputBytes)
        {
            throw new PackageFormatException(PackageStatus.TooLarge);
        }

        var snapshot = input.ToArray();
        var rawHash = Convert.ToHexString(SHA256.HashData(snapshot));
        var members = new ValidatedMember[4];
        var position = 0;
        for (var index = 0; index < members.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (position == snapshot.Length)
            {
                throw new PackageFormatException(PackageStatus.MemberCount);
            }

            var role = (CourseRole)index;
            var decoded = StrictAsh0Decoder.Decode(snapshot, position, CourseRoles.Size(role), cancellationToken, out var frameEnd);
            var isLast = index == members.Length - 1;
            if (isLast && frameEnd != snapshot.Length)
            {
                throw new PackageFormatException(StrictAsh0Decoder.HasHeaderAt(snapshot, frameEnd)
                    ? PackageStatus.MemberCount
                    : PackageStatus.InvalidBoundary);
            }

            if (!isLast && frameEnd != snapshot.Length && !StrictAsh0Decoder.HasHeaderAt(snapshot, frameEnd))
            {
                throw new PackageFormatException(PackageStatus.InvalidBoundary);
            }

            if (role is CourseRole.Main or CourseRole.Secondary)
            {
                CheckCdt(decoded);
            }

            members[index] = new ValidatedMember(role, decoded, position, frameEnd);
            for (var previous = 0; previous < index; previous++)
            {
                if (members[previous].Sha256 == members[index].Sha256)
                {
                    throw new PackageFormatException(PackageStatus.InvalidBoundary);
                }
            }

            position = frameEnd;
        }

        return new Smm1CoursePackage(snapshot, rawHash, members);
    }

    /// <summary>Wii U course marker, stored CRC32 over [0x10, end) and object-count bound.</summary>
    public static void CheckCdt(ReadOnlySpan<byte> data)
    {
        if (data.Length != CourseRoles.CdtSize)
        {
            throw new PackageFormatException(PackageStatus.SizeMismatch);
        }

        for (var i = 0; i < 7; i++)
        {
            if (data[i] != 0)
            {
                throw new PackageFormatException(PackageStatus.InvalidCdt);
            }
        }

        if (data[7] != 0x0B)
        {
            throw new PackageFormatException(PackageStatus.InvalidCdt);
        }

        var stored = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        if (stored != Crc32.Compute(data[0x10..]))
        {
            throw new PackageFormatException(PackageStatus.ChecksumMismatch);
        }

        const int firstSoundOffset = 0x145F0;
        var objectCount = BinaryPrimitives.ReadUInt32BigEndian(data[0xEC..]);
        if (objectCount > (firstSoundOffset - 0xF0) / 32)
        {
            throw new PackageFormatException(PackageStatus.InvalidCdt);
        }
    }
}

/// <summary>Reflected CRC-32/ISO-HDLC (poly 0xEDB88320, init and xorout 0xFFFFFFFF).</summary>
public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc = Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var c = i;
            for (var bit = 0; bit < 8; bit++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
