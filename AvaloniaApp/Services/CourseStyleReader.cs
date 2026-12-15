using System.Collections.Concurrent;
using System.Text;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Reads only the header of a course_data.cdt (game style at 0x6A, theme at 0x6D),
/// so whole lists of courses can show their style without parsing every object.
/// Results are cached per file and refreshed when the file changes.
/// </summary>
public static class CourseStyleReader
{
    private const int ModeOffset = 0x6a;
    private const int ThemeOffset = 0x6d;
    private const int HeaderLength = ThemeOffset + 1;

    private static readonly ConcurrentDictionary<string, (DateTime WriteTime, CourseStyleInfo Info)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static CourseStyleInfo ReadFromFolder(string? courseFolder, string courseFileName = "course_data.cdt")
    {
        if (string.IsNullOrWhiteSpace(courseFolder))
        {
            return CourseStyleInfo.Unknown;
        }

        return ReadFromFile(Path.Combine(courseFolder, courseFileName));
    }

    public static CourseStyleInfo ReadFromFile(string courseDataPath)
    {
        try
        {
            if (!File.Exists(courseDataPath))
            {
                return CourseStyleInfo.Unknown;
            }

            var writeTime = File.GetLastWriteTimeUtc(courseDataPath);
            if (Cache.TryGetValue(courseDataPath, out var cached) && cached.WriteTime == writeTime)
            {
                return cached.Info;
            }

            var header = new byte[HeaderLength];
            using (var stream = File.OpenRead(courseDataPath))
            {
                if (stream.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false) < HeaderLength)
                {
                    return CourseStyleInfo.Unknown;
                }
            }

            var mode = Encoding.ASCII.GetString(header, ModeOffset, 2);
            var info = CourseStyleInfo.FromRaw(mode, header[ThemeOffset]);
            Cache[courseDataPath] = (writeTime, info);
            return info;
        }
        catch (IOException)
        {
            return CourseStyleInfo.Unknown;
        }
        catch (UnauthorizedAccessException)
        {
            return CourseStyleInfo.Unknown;
        }
    }
}
