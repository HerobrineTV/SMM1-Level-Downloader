using System.Buffers.Binary;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Turns a course taken from the upload archive into a "downloaded" course, the way the game
/// stores a course it downloaded itself: sets the downloaded flag, writes the level ID and the
/// creator's Mii into the header of course_data.cdt and course_data_sub.cdt, and recomputes the
/// CRC32. Header layout: https://nintendo-formats.com/games/smm/level.html
/// </summary>
public static class CourseFilePatcher
{
    public static readonly string[] CourseFileNames = ["course_data.cdt", "course_data_sub.cdt"];

    private const int CourseFileLength = 0x15000;
    private const int CrcOffset = 0x08;
    private const int CrcStart = 0x10;
    private const int LevelIdOffset = 0x1A;
    private const int LevelIdLength = 6;
    private const int DownloadedFlagOffset = 0x20;
    private const int MiiOffset = 0x78;
    public const int MiiStoreDataLength = 0x60;

    // Mii data from the API can come wrapped in a BPFC/BPGC container with the store data at 0x18.
    private const int MiiContainerOffset = 0x18;

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Patches every course file in the folder. Returns the number of files patched.</summary>
    public static int PatchFolder(string courseFolder, long levelId, string? creatorMiiData)
    {
        var mii = TryDecodeMiiStoreData(creatorMiiData);
        var patched = 0;
        foreach (var name in CourseFileNames)
        {
            var path = Path.Combine(courseFolder, name);
            if (!File.Exists(path))
            {
                continue;
            }

            var data = File.ReadAllBytes(path);
            Patch(data, levelId, mii);
            File.WriteAllBytes(path, data);
            patched++;
        }

        return patched;
    }

    public static void Patch(byte[] courseData, long levelId, byte[]? miiStoreData)
    {
        if (courseData.Length != CourseFileLength)
        {
            throw new InvalidDataException(
                $"Course file has 0x{courseData.Length:X} bytes, expected 0x{CourseFileLength:X}.");
        }

        if (levelId < 0 || levelId >= 1L << (LevelIdLength * 8))
        {
            throw new ArgumentOutOfRangeException(nameof(levelId), levelId, "Level ID does not fit into 6 bytes.");
        }

        // Level ID: the last 12 hex digits of the course code, i.e. the ID as a 48-bit big-endian number.
        Span<byte> id = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(id, (ulong)levelId);
        id[(8 - LevelIdLength)..].CopyTo(courseData.AsSpan(LevelIdOffset, LevelIdLength));

        courseData[DownloadedFlagOffset] = 1;

        if (miiStoreData != null)
        {
            miiStoreData.AsSpan(0, MiiStoreDataLength).CopyTo(courseData.AsSpan(MiiOffset, MiiStoreDataLength));
        }

        UpdateCrc(courseData);
    }

    /// <summary>
    /// True when a course file lacks the level ID, the downloaded flag or the given Mii, or its CRC is wrong,
    /// i.e. when <see cref="Patch"/> would change it.
    /// </summary>
    public static bool NeedsPatch(byte[] courseData, long levelId, byte[]? miiStoreData)
    {
        if (courseData.Length != CourseFileLength)
        {
            return false;
        }

        return ReadLevelId(courseData) != levelId ||
               courseData[DownloadedFlagOffset] == 0 ||
               (miiStoreData != null &&
                !courseData.AsSpan(MiiOffset, MiiStoreDataLength).SequenceEqual(miiStoreData.AsSpan(0, MiiStoreDataLength))) ||
               !HasValidCrc(courseData);
    }

    /// <summary>True when any course file in the folder needs <see cref="PatchFolder"/>.</summary>
    public static bool FolderNeedsPatch(string courseFolder, long levelId, byte[]? miiStoreData)
    {
        foreach (var name in CourseFileNames)
        {
            var path = Path.Combine(courseFolder, name);
            if (File.Exists(path) && NeedsPatch(File.ReadAllBytes(path), levelId, miiStoreData))
            {
                return true;
            }
        }

        return false;
    }

    private static long ReadLevelId(byte[] courseData)
    {
        long levelId = 0;
        for (var i = 0; i < LevelIdLength; i++)
        {
            levelId = (levelId << 8) | courseData[LevelIdOffset + i];
        }

        return levelId;
    }

    public static bool HasValidCrc(byte[] courseData)
    {
        return courseData.Length > CrcStart &&
               BinaryPrimitives.ReadUInt32BigEndian(courseData.AsSpan(CrcOffset, 4)) ==
               ComputeCrc32(courseData.AsSpan(CrcStart));
    }

    /// <summary>
    /// Accepts the creator_mii_data value of the API (base64 or base64url, either the bare 96-byte
    /// store data or a BPFC/BPGC container, or hex) and returns the 96-byte Mii store data.
    /// </summary>
    public static byte[]? TryDecodeMiiStoreData(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        byte[] bytes;
        if (trimmed.Length == MiiStoreDataLength * 2 && trimmed.All(Uri.IsHexDigit))
        {
            bytes = Convert.FromHexString(trimmed);
        }
        else
        {
            try
            {
                var normalized = trimmed.Replace('-', '+').Replace('_', '/');
                var padding = normalized.Length % 4;
                bytes = Convert.FromBase64String(
                    padding == 0 ? normalized : normalized.PadRight(normalized.Length + 4 - padding, '='));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        if (bytes.Length >= MiiContainerOffset + MiiStoreDataLength &&
            bytes[0] == 'B' && bytes[1] == 'P' && (bytes[2] == 'G' || bytes[2] == 'F') && bytes[3] == 'C')
        {
            return bytes[MiiContainerOffset..(MiiContainerOffset + MiiStoreDataLength)];
        }

        return bytes.Length == MiiStoreDataLength ? bytes : null;
    }

    private static void UpdateCrc(byte[] courseData)
    {
        BinaryPrimitives.WriteUInt32BigEndian(
            courseData.AsSpan(CrcOffset, 4),
            ComputeCrc32(courseData.AsSpan(CrcStart)));
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < table.Length; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
