using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>Pan and zoom of the course viewers, and courses shown straight from the search result.</summary>
public class CourseViewerTests
{
    [Fact]
    public void Wheel_zooms_towards_the_cursor_and_double_click_resets() => WithViewer((window, scroll, viewer, panZoom) =>
    {
        var cursor = new Point(300, 200);
        scroll.Offset = new Vector(500, 100);
        window.UpdateLayout();
        var before = scroll.TranslatePoint(cursor, viewer)!.Value;

        window.MouseWheel(cursor, new Vector(0, 3));
        Assert.True(panZoom.Zoom > 1.4);
        var after = scroll.TranslatePoint(cursor, viewer)!.Value;
        Assert.Equal(before.X, after.X, 0);
        Assert.Equal(before.Y, after.Y, 0);

        window.MouseWheel(cursor, new Vector(0, -100));
        Assert.Equal(CoursePanZoom.MinZoom, panZoom.Zoom);

        for (var i = 0; i < 2; i++)
        {
            window.MouseDown(cursor, MouseButton.Left);
            window.MouseUp(cursor, MouseButton.Left);
        }

        Assert.Equal(1, panZoom.Zoom);
    });

    [Fact]
    public void Dragging_moves_the_course_and_stops_at_its_edges() => WithViewer((window, scroll, _, _) =>
    {
        scroll.Offset = new Vector(500, 100);
        window.MouseDown(new Point(300, 200), MouseButton.Left);
        window.MouseMove(new Point(200, 170));
        Assert.Equal(new Vector(600, 130), scroll.Offset);
        window.MouseMove(new Point(5000, 200));
        Assert.Equal(new Vector(0, 100), scroll.Offset);
        window.MouseUp(new Point(5000, 200), MouseButton.Left);

        window.MouseMove(new Point(100, 100));
        Assert.Equal(new Vector(0, 100), scroll.Offset);
    });

    [Fact]
    public void Supplied_course_stays_readable_but_is_never_saved()
    {
        var ash = SyntheticCourse.Ash(SyntheticCourse.Cdt(seed: 3, objectCount: 2));
        var level = new LevelInfo { LevelId = 5, CourseDataAsh = Convert.ToBase64String(ash) };
        level.KeepSuppliedCourse();

        Assert.Equal(2, new SmmCourseParser().ParseCompressed(level.SuppliedCourseAsh!).ObjectCount);
        var saved = JsonSerializer.Serialize(level, JsonStore.JsonOptions);
        Assert.DoesNotContain("ash", saved, StringComparison.OrdinalIgnoreCase);

        var broken = new LevelInfo { CourseDataAsh = "not base64!" };
        broken.KeepSuppliedCourse();
        Assert.Null(broken.SuppliedCourseAsh);
        Assert.Null(broken.CourseDataAsh);
    }

    private static void WithViewer(Action<Window, ScrollViewer, CoursePreviewControl, CoursePanZoom> test) =>
        SyntheticCourse.OnUiThread(() =>
        {
            var viewer = new CoursePreviewControl { Course = new CoursePreview { WidthBlocks = 160 } };
            var zoomHost = new LayoutTransformControl { Child = viewer };
            // No theme in the tests, so the ScrollViewer needs its presenter as a template.
            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = zoomHost,
                Template = new global::Avalonia.Controls.Templates.FuncControlTemplate<ScrollViewer>((_, scope) =>
                {
                    var presenter = new global::Avalonia.Controls.Presenters.ScrollContentPresenter
                    {
                        Name = "PART_ContentPresenter",
                        Background = global::Avalonia.Media.Brushes.Transparent
                    };
                    scope.Register(presenter.Name, presenter);
                    return presenter;
                })
            };
            var panZoom = new CoursePanZoom(scroll, zoomHost, viewer);
            var window = new Window
            {
                Width = 600,
                Height = 300,
                Content = scroll,
                Template = new global::Avalonia.Controls.Templates.FuncControlTemplate<Window>((owner, _) =>
                    new global::Avalonia.Controls.Presenters.ContentPresenter
                    {
                        Name = "PART_ContentPresenter",
                        [!global::Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = owner[!ContentControl.ContentProperty]
                    })
            };
            window.Show();
            window.UpdateLayout();
            try
            {
                test(window, scroll, viewer, panZoom);
            }
            finally
            {
                window.Close();
            }
        });
}
