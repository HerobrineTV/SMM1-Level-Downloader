using System.Text;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// What a course_data.cdt header says about where the course came from
/// (offsets per https://nintendo-formats.com/games/smm/level.html, checked on real saves).
/// </summary>
public sealed record CourseHeaderInfo(
    long LevelId,
    bool IsDownloaded,
    int OfficialCourseId,
    string? CreatorMiiData,
    string CreatorMiiName)
{
    public static readonly CourseHeaderInfo Empty = new(0, false, 0, null, "");

    /// <summary>Nintendo event / official courses carry an official course id and no creator Mii.</summary>
    public bool IsOfficialCourse => OfficialCourseId > 0 && CreatorMiiData == null;
}

public static class CourseHeaderReader
{
    private const int OfficialIdOffset = 0x17;
    private const int LevelIdOffset = 0x1A;
    private const int DownloadedFlagOffset = 0x20;
    private const int MiiOffset = 0x78;
    private const int MiiLength = 0x60;
    private const int MiiNameOffset = 0x1A; // inside the Mii store data, 10 UTF-16LE chars
    private const int HeaderLength = MiiOffset + MiiLength;

    public static CourseHeaderInfo ReadFromFolder(string? courseFolder)
    {
        if (string.IsNullOrWhiteSpace(courseFolder))
        {
            return CourseHeaderInfo.Empty;
        }

        var path = Path.Combine(courseFolder, "course_data.cdt");
        try
        {
            if (!File.Exists(path))
            {
                return CourseHeaderInfo.Empty;
            }

            var header = new byte[HeaderLength];
            using (var stream = File.OpenRead(path))
            {
                if (stream.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false) < HeaderLength)
                {
                    return CourseHeaderInfo.Empty;
                }
            }

            return Parse(header);
        }
        catch (IOException)
        {
            return CourseHeaderInfo.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return CourseHeaderInfo.Empty;
        }
    }

    public static CourseHeaderInfo Parse(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderLength)
        {
            return CourseHeaderInfo.Empty;
        }

        long levelId = 0;
        for (var i = 0; i < 6; i++)
        {
            levelId = (levelId << 8) | header[LevelIdOffset + i];
        }

        var mii = header.Slice(MiiOffset, MiiLength);
        string? miiData = null;
        var miiName = "";
        if (mii.ContainsAnyExcept((byte)0))
        {
            miiData = Convert.ToBase64String(mii);
            miiName = Encoding.Unicode.GetString(mii.Slice(MiiNameOffset, 20)).Split('\0')[0].Trim();
        }

        return new CourseHeaderInfo(
            levelId,
            header[DownloadedFlagOffset] != 0,
            header[OfficialIdOffset],
            miiData,
            miiName);
    }
}
