using System.Buffers.Binary;
using System.Text;
using SkiaSharp;
using SMMDownloader.Avalonia.Services;
using SMMDownloader.LocalServer.Courses;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>The local server builds course files from the database's main course data.</summary>
public class CourseBuilderTests
{
    private static byte[] MainCdt()
    {
        var cdt = SyntheticCourse.Cdt(seed: 3, objectCount: 0);
        Encoding.ASCII.GetBytes("M1").CopyTo(cdt, 0x6A);
        SyntheticCourse.SealCdt(cdt);
        return cdt;
    }

    [Fact]
    public void Built_course_file_parses_and_keeps_the_main_area()
    {
        var main = MainCdt();
        var mainAsh = SyntheticCourse.Ash(main);
        var thumbnails = new CourseThumbnails(
            SyntheticCourse.Tnl(SyntheticCourse.Jpeg(720, 81, SKColors.SkyBlue)),
            SyntheticCourse.Tnl(SyntheticCourse.Jpeg(320, 240, SKColors.OrangeRed)));

        var file = CourseBuilder.Build(mainAsh, CourseBuilder.DecodeMain(mainAsh)!, thumbnails);
        var package = CoursePackage.Parse(file);

        Assert.Equal(mainAsh.Length, package.Lengths[1]);
        Assert.Equal(mainAsh, file.AsSpan(package.Starts[1], package.Lengths[1]).ToArray());
        Assert.Equal(thumbnails.Thumbnail, AshExtractor.Decompress(file.AsSpan(package.Starts[3], package.Lengths[3]).ToArray()));
        Assert.Equal(CourseBuilder.EmptySubArea(main), AshExtractor.Decompress(file.AsSpan(package.Starts[2], package.Lengths[2]).ToArray()));
    }

    [Fact]
    public void Encoder_compresses_repetitive_course_data()
    {
        var main = MainCdt();
        main.AsSpan(0xF0).Clear();
        SyntheticCourse.SealCdt(main);
        var sub = CourseBuilder.EmptySubArea(main);
        var thumbnails = new CourseThumbnails(
            SyntheticCourse.Tnl(SyntheticCourse.Jpeg(720, 81, SKColors.SkyBlue)),
            SyntheticCourse.Tnl(SyntheticCourse.Jpeg(320, 240, SKColors.OrangeRed)));
        var file = CourseBuilder.Build(SyntheticCourse.Ash(main), main, thumbnails);
        var package = CoursePackage.Parse(file);

        Assert.True(package.Lengths[2] < 4000, $"sub area took {package.Lengths[2]} bytes");
        Assert.Equal(sub, AshExtractor.Decompress(file.AsSpan(package.Starts[2], package.Lengths[2]).ToArray()));
    }

    [Fact]
    public void Stored_sub_area_is_used_unchanged()
    {
        var main = MainCdt();
        var sub = SyntheticCourse.Cdt(seed: 9, objectCount: 4);
        var subAsh = SyntheticCourse.Ash(sub);
        var thumbnails = new CourseThumbnails(
            SyntheticCourse.Tnl(SyntheticCourse.Jpeg(720, 81, SKColors.SkyBlue)),
            SyntheticCourse.Tnl(SyntheticCourse.Jpeg(320, 240, SKColors.OrangeRed)));
        var file = CourseBuilder.Build(SyntheticCourse.Ash(main), main, thumbnails, subAsh);
        var package = CoursePackage.Parse(file);
        Assert.Equal(subAsh, file.AsSpan(package.Starts[2], package.Lengths[2]).ToArray());
    }

    [Fact]
    public void Pipe_into_the_sub_area_is_detected()
    {
        var main = MainCdt();
        BinaryPrimitives.WriteUInt32BigEndian(main.AsSpan(0xEC), 1);
        var pipe = main.AsSpan(0xF0, 0x20);
        pipe.Clear();
        pipe[0x18] = 9;
        BinaryPrimitives.WriteUInt32BigEndian(pipe[0x0C..], 0x06000840);
        Assert.False(CourseBuilder.UsesSubArea(main));
        BinaryPrimitives.WriteUInt32BigEndian(pipe[0x0C..], 0x06100840);
        Assert.True(CourseBuilder.UsesSubArea(main));
    }

    [Fact]
    public void Empty_sub_area_matches_original_files()
    {
        foreach (var path in LocalFixtures.OfficialPackages().Take(40))
        {
            var bytes = File.ReadAllBytes(path);
            CoursePackage package;
            try { package = CoursePackage.Parse(bytes); }
            catch (InvalidDataException) { continue; }
            var main = AshExtractor.Decompress(bytes.AsSpan(package.Starts[1], package.Lengths[1]).ToArray());
            var sub = AshExtractor.Decompress(bytes.AsSpan(package.Starts[2], package.Lengths[2]).ToArray());
            if (BinaryPrimitives.ReadUInt32BigEndian(sub.AsSpan(0xEC)) != 0) continue;

            var built = CourseBuilder.EmptySubArea(main);
            // Sub theme and width are not in the main data; the CRC follows from them.
            foreach (var i in new[] { 8, 9, 10, 11, 0x6D, 0x74, 0x75, 0x76, 0x77 }) built[i] = sub[i];
            Assert.Equal(sub, built);
        }
    }
}
