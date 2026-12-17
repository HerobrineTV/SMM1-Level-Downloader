using SMMDownloader.Avalonia.Services;
using Xunit;

namespace SMMDownloader.Avalonia.Tests;

public class CourseFilePatcherTests
{
    private const long LevelId = 69511761;

    private static byte[] NewCourse()
    {
        var data = new byte[0x15000];
        new Random(7).NextBytes(data.AsSpan(0xD8));
        return data;
    }

    private static byte[] NewMii(byte seed) => Enumerable.Range(0, 0x60).Select(i => (byte)(i + seed)).ToArray();

    [Fact]
    public void ArchiveCourseNeedsPatchAndIsDoneAfterwards()
    {
        var data = NewCourse();
        var mii = NewMii(3);
        Assert.True(CourseFilePatcher.NeedsPatch(data, LevelId, mii));

        CourseFilePatcher.Patch(data, LevelId, mii);

        Assert.False(CourseFilePatcher.NeedsPatch(data, LevelId, mii));
        Assert.True(CourseFilePatcher.HasValidCrc(data));
    }

    [Fact]
    public void WrongIdMiiOrCrcEachNeedPatch()
    {
        var mii = NewMii(3);
        var data = NewCourse();
        CourseFilePatcher.Patch(data, LevelId, mii);

        Assert.True(CourseFilePatcher.NeedsPatch(data, LevelId + 1, mii));
        Assert.True(CourseFilePatcher.NeedsPatch(data, LevelId, NewMii(9)));

        var badCrc = (byte[])data.Clone();
        badCrc[0x08] ^= 0xFF;
        Assert.True(CourseFilePatcher.NeedsPatch(badCrc, LevelId, mii));

        var noFlag = (byte[])data.Clone();
        CourseFilePatcher.Patch(noFlag, LevelId, mii);
        noFlag[0x20] = 0;
        Assert.True(CourseFilePatcher.NeedsPatch(noFlag, LevelId, mii));
    }

    [Fact]
    public void UnknownMiiKeepsTheCourseMii()
    {
        var data = NewCourse();
        CourseFilePatcher.Patch(data, LevelId, NewMii(3));

        Assert.False(CourseFilePatcher.NeedsPatch(data, LevelId, null));
    }
}
