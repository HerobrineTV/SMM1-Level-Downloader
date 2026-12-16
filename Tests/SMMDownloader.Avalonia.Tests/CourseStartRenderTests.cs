using System.Buffers.Binary;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// The API sends the main course file (ASH0, Base64) with search results; the app renders the course
/// start from it when there is no real thumbnail.
/// </summary>
public class CourseStartRenderTests
{
    [Fact]
    public void Course_file_from_the_api_renders_the_course_start()
    {
        SyntheticCourse.EnsureAvalonia();

        var cdt = SyntheticCourse.Cdt(seed: 7, objectCount: 0);
        Encoding.ASCII.GetBytes("M1").CopyTo(cdt, 0x6A);
        cdt[0x6D] = 0; // overworld
        BinaryPrimitives.WriteUInt32BigEndian(cdt.AsSpan(0x74), 160 * 16);
        SyntheticCourse.SealCdt(cdt);
        var base64 = Convert.ToBase64String(SyntheticCourse.Ash(cdt));

        var course = new SmmCourseParser().Parse(AshExtractor.Decompress(Convert.FromBase64String(base64)));
        Assert.Equal("M1", course.Mode);
        Assert.Equal(160, course.WidthBlocks);

        using var bitmap = CoursePreviewControl.RenderStartSection(course);
        Assert.Equal(new PixelSize(24 * 18, 14 * 18), bitmap.PixelSize);
        Assert.True(HasVisiblePixels(bitmap), "the rendered course start is empty");
    }

    [Fact]
    public void Course_start_is_shown_only_until_a_real_thumbnail_arrives()
    {
        SyntheticCourse.EnsureAvalonia();

        var level = new LevelInfo();
        Assert.True(level.ShowNoDataPlaceholder);

        using var start = new RenderTargetBitmap(new PixelSize(4, 4));
        level.CourseStartImage = start;
        Assert.Same(start, level.DisplayThumbnail);
        Assert.False(level.ShowNoDataPlaceholder);

        using var thumbnail = new RenderTargetBitmap(new PixelSize(4, 4));
        level.Thumbnail = thumbnail;
        Assert.Same(thumbnail, level.DisplayThumbnail);
    }

    [Fact]
    public void Api_detail_fields_are_read_and_the_course_file_is_not_saved()
    {
        const string json = """
            {"levelid":1008512,"name":"x","gamestyle":"M1","theme":1,"objcount":208,"timelimit":500,
             "course_width":560,"has_course_file":true,"course_data_ash":"QVNIMA==","archive_status":1}
            """;
        var level = System.Text.Json.JsonSerializer.Deserialize<LevelInfo>(json, JsonStore.JsonOptions)!;
        Assert.Equal("M1", level.GameStyle);
        Assert.Equal(208, level.ObjectCount);
        Assert.True(level.HasCourseFile);
        Assert.Equal("QVNIMA==", level.CourseDataAsh);

        level.CourseDataAsh = null;
        var saved = System.Text.Json.JsonSerializer.Serialize(level, JsonStore.JsonOptions);
        Assert.DoesNotContain("course_data_ash", saved);

        var old = System.Text.Json.JsonSerializer.Deserialize<LevelInfo>("""{"levelid":5,"name":"old"}""", JsonStore.JsonOptions)!;
        Assert.Null(old.GameStyle);
        Assert.Null(old.HasCourseFile);
    }

    private static bool HasVisiblePixels(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var stride = size.Width * 4;
        var buffer = new byte[stride * size.Height];
        var pointer = System.Runtime.InteropServices.Marshal.AllocHGlobal(buffer.Length);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), pointer, buffer.Length, stride);
            System.Runtime.InteropServices.Marshal.Copy(pointer, buffer, 0, buffer.Length);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(pointer);
        }

        for (var i = 3; i < buffer.Length; i += 4)
        {
            if (buffer[i] != 0)
            {
                return true;
            }
        }

        return false;
    }
}
