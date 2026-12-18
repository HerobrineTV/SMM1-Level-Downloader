using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Controls;

public sealed class CoursePreviewControl : Control
{
    private const double Tile = 18;
    private const int MaxCachedPixels = 20_000_000;
    private const int GroundStateCount = 72;
    private const string AssetRoot = "avares://SMMDownloader.Avalonia/Assets/CourseViewer";
    private static readonly HashSet<int> ObjectBoundsFromDataOrigin = [27];
    private static readonly SpriteCell LeftWingCell = new(0, 0, 0, 2);
    private static readonly SpriteCell RightWingCell = new(0, 0, 1, 2);
    private static readonly RenderOptions PixelArtRenderOptions = new()
    {
        BitmapInterpolationMode = BitmapInterpolationMode.None
    };

    public static readonly StyledProperty<CoursePreview?> CourseProperty =
        AvaloniaProperty.Register<CoursePreviewControl, CoursePreview?>(nameof(Course));

    public static readonly StyledProperty<bool> ShowHiddenBlocksProperty =
        AvaloniaProperty.Register<CoursePreviewControl, bool>(nameof(ShowHiddenBlocks));

    public static readonly StyledProperty<bool> DebugLevelViewerProperty =
        AvaloniaProperty.Register<CoursePreviewControl, bool>(nameof(DebugLevelViewer));

    public static readonly StyledProperty<bool> DebugTileRegionsProperty =
        AvaloniaProperty.Register<CoursePreviewControl, bool>(nameof(DebugTileRegions));

    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<CoursePreviewControl, bool>(nameof(ShowGrid), true);

    private Point? _debugPointerPosition;
    private DebugTileSelection? _debugAnchor;
    private RenderTargetBitmap? _courseBitmap;
    private CoursePreview? _cachedCourse;
    private bool _cachedShowHiddenBlocks;
    private bool _cachedDebugTileRegions;
    private bool _cachedShowGrid;
    private PixelSize _cachedPixelSize;
    private DebugHitCache? _debugHitCache;
    private CoursePreview? _debugHitCacheCourse;

    static CoursePreviewControl()
    {
        AffectsRender<CoursePreviewControl>(CourseProperty);
        AffectsMeasure<CoursePreviewControl>(CourseProperty);
        AffectsRender<CoursePreviewControl>(ShowHiddenBlocksProperty);
        AffectsRender<CoursePreviewControl>(DebugLevelViewerProperty);
        AffectsRender<CoursePreviewControl>(DebugTileRegionsProperty);
        AffectsRender<CoursePreviewControl>(ShowGridProperty);
    }

    public CoursePreview? Course
    {
        get => GetValue(CourseProperty);
        set => SetValue(CourseProperty, value);
    }

    public bool ShowHiddenBlocks
    {
        get => GetValue(ShowHiddenBlocksProperty);
        set => SetValue(ShowHiddenBlocksProperty, value);
    }

    public bool DebugLevelViewer
    {
        get => GetValue(DebugLevelViewerProperty);
        set => SetValue(DebugLevelViewerProperty, value);
    }

    public bool DebugTileRegions
    {
        get => GetValue(DebugTileRegionsProperty);
        set => SetValue(DebugTileRegionsProperty, value);
    }

    public bool ShowGrid
    {
        get => GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    /// <summary>
    /// Renders the course start (bottom left, one 16:9 screen) to a bitmap, used as a stand-in thumbnail
    /// when no real thumbnail is available. SMM1 does not store where its thumbnail was taken.
    /// </summary>
    public static RenderTargetBitmap RenderStartSection(CoursePreview course, int widthBlocks = 24, int heightBlocks = 14)
    {
        heightBlocks = Math.Min(heightBlocks, course.HeightBlocks);
        var pixelSize = new PixelSize((int)(widthBlocks * Tile), (int)(heightBlocks * Tile));
        var bitmap = new RenderTargetBitmap(pixelSize);
        using (var context = bitmap.CreateDrawingContext())
        using (context.PushRenderOptions(PixelArtRenderOptions))
        using (context.PushClip(new Rect(0, 0, pixelSize.Width, pixelSize.Height)))
        using (context.PushTransform(Matrix.CreateTranslation(0, -(course.HeightBlocks - heightBlocks) * Tile)))
        {
            var width = Math.Max(widthBlocks, course.WidthBlocks) * Tile;
            DrawCourseContent(context, course, width, course.HeightBlocks * Tile,
                showGrid: false, showHiddenBlocks: false, debugTileRegions: false);
        }

        return bitmap;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = Math.Max(520, Course?.WidthBlocks * Tile ?? 520);
        return new Size(width, 27 * Tile);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var course = Course;
        if (course == null)
        {
            DrawCenteredText(context, "No course preview loaded", Bounds.Size);
            return;
        }

        var width = Math.Max(Bounds.Width, course.WidthBlocks * Tile);
        var height = course.HeightBlocks * Tile;

        using (context.PushRenderOptions(PixelArtRenderOptions))
        {
            if (TryDrawCachedCourse(context, course, width, height))
            {
                DrawDebugOverlay(context, course, height);
                return;
            }

            DrawCourseContent(context, course, width, height);
            DrawDebugOverlay(context, course, height);
        }
    }

    private bool TryDrawCachedCourse(DrawingContext context, CoursePreview course, double width, double height)
    {
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(width));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(height));
        if ((long)pixelWidth * pixelHeight > MaxCachedPixels)
        {
            ClearCourseBitmap();
            return false;
        }

        var pixelSize = new PixelSize(pixelWidth, pixelHeight);
        if (_courseBitmap == null ||
            !ReferenceEquals(_cachedCourse, course) ||
            _cachedShowHiddenBlocks != ShowHiddenBlocks ||
            _cachedDebugTileRegions != DebugTileRegions ||
            _cachedShowGrid != ShowGrid ||
            _cachedPixelSize != pixelSize)
        {
            ClearCourseBitmap();
            var bitmap = new RenderTargetBitmap(pixelSize);
            using (var bitmapContext = bitmap.CreateDrawingContext())
            using (bitmapContext.PushRenderOptions(PixelArtRenderOptions))
            {
                DrawCourseContent(bitmapContext, course, width, height);
            }

            _courseBitmap = bitmap;
            _cachedCourse = course;
            _cachedShowHiddenBlocks = ShowHiddenBlocks;
            _cachedDebugTileRegions = DebugTileRegions;
            _cachedShowGrid = ShowGrid;
            _cachedPixelSize = pixelSize;
        }

        context.DrawImage(
            _courseBitmap,
            new Rect(0, 0, pixelSize.Width, pixelSize.Height),
            new Rect(0, 0, pixelSize.Width, pixelSize.Height));
        return true;
    }

    private void ClearCourseBitmap()
    {
        _courseBitmap?.Dispose();
        _courseBitmap = null;
        _cachedCourse = null;
        _cachedPixelSize = default;
        ClearDebugHitCache();
    }

    private void ClearDebugHitCache()
    {
        _debugHitCache = null;
        _debugHitCacheCourse = null;
    }

    private void DrawCourseContent(DrawingContext context, CoursePreview course, double width, double height) =>
        DrawCourseContent(context, course, width, height, ShowGrid, ShowHiddenBlocks, DebugTileRegions);

    private static void DrawCourseContent(DrawingContext context, CoursePreview course, double width, double height,
        bool showGrid, bool showHiddenBlocks, bool debugTileRegions)
    {
        DrawCourseBackground(context, course, width, height);
        DrawGoalScenery(context, course, height);
        if (showGrid)
        {
            using (context.PushOpacity(0.45))
            {
                var gridPen = new Pen(new SolidColorBrush(Color.Parse("#7CB7D4")), 1);
                for (var x = 0; x <= course.WidthBlocks; x++)
                {
                    context.DrawLine(gridPen, new Point(x * Tile, 0), new Point(x * Tile, height));
                }

                for (var y = 0; y <= course.HeightBlocks; y++)
                {
                    context.DrawLine(gridPen, new Point(0, y * Tile), new Point(width, y * Tile));
                }
            }
        }

        var visibleObjects = course.Objects
            .Where(obj => showHiddenBlocks || !IsHiddenQuestionBlock(obj))
            .OrderBy(item => item.Z)
            .ToList();
        var drawableObjects = visibleObjects
            .Where(obj => ShouldDrawObject(course, obj))
            .ToList();
        var pipes = drawableObjects
            .Where(obj => obj.Type == 9)
            .ToList();
        var pipeContentObjects = drawableObjects
            .Where(obj => IsPipeContentObject(obj, pipes))
            .ToHashSet();
        var curvedTracks = drawableObjects
            .Where(obj => obj.Type == 59 && ((obj.Flags >> 22) & 7) >= 4)
            .GroupBy(obj => obj.LinkId)
            .ToDictionary(group => group.Key, group => group.First());

        // Back to front like the game: air signs, the start arrow, plants on the ground, blocks and terrain,
        // tracks, then enemies, items, checkpoint flags and the rest.
        void DrawObjectsOf(DrawLayer layer, PipeDrawLayer part = PipeDrawLayer.All)
        {
            foreach (var obj in drawableObjects)
            {
                // Tracks (59) are drawn by DrawTracks; their sheet cell is only an endpoint marker.
                if (obj.Type == 59 || GetDrawLayer(obj) != layer || pipeContentObjects.Contains(obj))
                {
                    continue;
                }

                // Objects riding a curved track sit at the middle of its arc.
                using var onCurve = context.PushTransform(Matrix.CreateTranslation(GetCurvedTrackOffset(obj, curvedTracks, height)));

                if (TryDrawSpecialObject(context, course, obj, height))
                {
                    continue;
                }

                var objPart = obj.Type == 9 ? PipeDrawLayer.Body : part;
                DrawCourseObject(context, course, obj, height, objPart);
            }
        }

        DrawObjectsOf(DrawLayer.AirSign);
        DrawObjectsOf(DrawLayer.StartSign);
        DrawObjectsOf(DrawLayer.Terrain, PipeDrawLayer.GroundDecoration);
        DrawObjectsOf(DrawLayer.Terrain, PipeDrawLayer.GroundBase);
        DrawTracks(context, drawableObjects.Where(obj => obj.Type == 59).ToList(), height);

        // Objects in pipes come out of the opening: they go behind the pipes.
        foreach (var pipeContent in pipeContentObjects)
        {
            if (TryFindPipeForContent(pipeContent, pipes, out var pipe))
            {
                DrawPipeChild(context, course, pipe, pipeContent, height);
            }
        }

        foreach (var pipe in pipes)
        {
            if (TryCreatePipeChild(pipe, out var pipeChild))
            {
                DrawPipeChild(context, course, pipe, pipeChild, height);
            }
        }

        DrawObjectsOf(DrawLayer.Object);

        foreach (var pipe in pipes)
        {
            DrawCourseObject(context, course, pipe, height, PipeDrawLayer.Outlet);
        }

        DrawCastleLava(context, course, width, height);

        if (debugTileRegions)
        {
            DrawDebugTileRegions(context, course, height);
        }
    }

    /// <summary>
    /// Castle courses have the game style's lava along the bottom row, drawn in front of every object.
    /// The lava surface tile sits in each monster sheet at tile (15, 9).
    /// </summary>
    private static void DrawCastleLava(DrawingContext context, CoursePreview course, double width, double courseHeight)
    {
        if (course.ThemeName != "castle")
        {
            return;
        }

        var sheet = SpriteAssets.GetSheet(course, block: false);
        if (sheet == null)
        {
            return;
        }

        var ts = SpriteAssets.GetSourceTileSize(course.Mode, block: false);
        var y = courseHeight - Tile;
        for (var x = 0.0; x < width; x += Tile)
        {
            DrawSheetTiles(context, sheet, ts, 15, 9, 1, 1, new Rect(x, y, Tile, Tile));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (!DebugLevelViewer || Course == null)
        {
            _debugPointerPosition = null;
            return;
        }

        var position = e.GetPosition(this);
        if (_debugPointerPosition is { } previous &&
            TryGetTile(previous, Course, out var previousX, out var previousY) &&
            TryGetTile(position, Course, out var nextX, out var nextY) &&
            previousX == nextX &&
            previousY == nextY)
        {
            return;
        }

        _debugPointerPosition = position;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (!DebugLevelViewer || Course == null)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var position = point.Position;
        if (!TryGetTile(position, Course, out var tileX, out var tileY))
        {
            return;
        }

        if (_debugAnchor is { } anchor && anchor.X == tileX && anchor.Y == tileY)
        {
            _debugAnchor = null;
        }
        else
        {
            _debugAnchor = new DebugTileSelection(tileX, tileY, position);
        }

        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _debugPointerPosition = null;
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == DebugLevelViewerProperty && DebugLevelViewer)
        {
            return;
        }

        if (change.Property != DebugLevelViewerProperty &&
            change.Property != DebugTileRegionsProperty &&
            change.Property != ShowGridProperty &&
            change.Property != CourseProperty)
        {
            return;
        }

        _debugPointerPosition = null;
        _debugAnchor = null;
        ClearCourseBitmap();
        InvalidateVisual();
    }

    /// <summary>
    /// Height in tiles of the rendered NSMBU backgrounds, measured against in-game screenshots
    /// (in the overworld the mountain top sits about 18 tiles above the ground).
    /// </summary>
    private static readonly Dictionary<string, double> WuBackgroundTiles = new()
    {
        ["overworld"] = 22.5,
        ["castle"] = 27,
        ["water"] = 27,
        ["underground"] = 26,
        ["ghostHouse"] = 17,
        ["airship"] = 27,
    };

    /// <summary>Tiles of an NSMBU background that sit below the course bottom (the game shows the overworld panorama with its nearest hills cut off).</summary>
    private static readonly Dictionary<string, double> WuBackgroundSink = new() { ["overworld"] = 2.5 };

    /// <summary>NSMBU backgrounds that the game repeats upwards instead of ending in a sky.</summary>
    private static readonly HashSet<string> WuBackgroundRepeatUp = new() { "underground" };

    private static void DrawCourseBackground(DrawingContext context, CoursePreview course, double width, double height)
    {
        var themeName = course.ThemeName;
        var background = SpriteAssets.GetBackground(course);
        if (background != null)
        {
            // Sprite backgrounds are 16 px per tile like the game. The NSMBU renders are
            // high resolution and say how many tiles tall they are. Anchor them to the
            // bottom of the course and repeat them horizontally.
            var scale = SpriteAssets.NormalizeMode(course.Mode) == "WU" && WuBackgroundTiles.TryGetValue(themeName, out var tiles)
                ? Tile * tiles / background.Size.Height
                : Tile / 16.0;
            var imageWidth = background.Size.Width * scale;
            var imageHeight = background.Size.Height * scale;
            var sink = SpriteAssets.NormalizeMode(course.Mode) == "WU" && WuBackgroundSink.TryGetValue(themeName, out var sinkTiles) ? sinkTiles * Tile : 0;
            var imageTop = height - imageHeight + sink;
            if (background.Size.Height <= 64)
            {
                // Small swatches from the sprite sheets (solid colours, the SMB3
                // speck pattern) are a single tile: repeat them in both directions,
                // anchored at the course bottom like the game tiles.
                for (var y = imageTop; y > -imageHeight; y -= imageHeight)
                {
                    for (var x = 0.0; x < width; x += imageWidth)
                    {
                        context.DrawImage(
                            background,
                            new Rect(0, 0, background.Size.Width, background.Size.Height),
                            new Rect(x, y, imageWidth, imageHeight));
                    }
                }

                return;
            }

            var repeatUp = SpriteAssets.NormalizeMode(course.Mode) == "WU" && WuBackgroundRepeatUp.Contains(themeName);
            for (var x = 0.0; x < width; x += imageWidth)
            {
                if (repeatUp)
                {
                    for (var y = imageTop; y > -imageHeight; y -= imageHeight)
                    {
                        context.DrawImage(
                            background,
                            new Rect(0, 0, background.Size.Width, background.Size.Height),
                            new Rect(x, y, imageWidth + 1, imageHeight));
                    }

                    continue;
                }

                if (imageTop > 0)
                {
                    // Extend the top row of the image up to the course top.
                    context.DrawImage(background, new Rect(0, 0, background.Size.Width, 1), new Rect(x, 0, imageWidth + 1, imageTop + 1));
                }

                context.DrawImage(
                    background,
                    new Rect(0, 0, background.Size.Width, background.Size.Height),
                    new Rect(x, imageTop, imageWidth + 1, imageHeight));
            }

            return;
        }

        var top = themeName == "castle" || themeName == "ghostHouse" ? "#2B335E" : "#69C8FF";
        var bottom = themeName == "underground" ? "#2E204C" : themeName == "castle" ? "#5A2834" : "#CFF4FF";
        context.FillRectangle(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse(top), 0),
                new GradientStop(Color.Parse(bottom), 1)
            }
        }, new Rect(0, 0, width, height));

        using (context.PushOpacity(0.18))
        {
            var cloud = new SolidColorBrush(Colors.White);
            for (double x = 22; x < width; x += 180)
            {
                DrawEllipse(context, cloud, new Rect(x, 32, 42, 18));
                DrawEllipse(context, cloud, new Rect(x + 20, 22, 48, 24));
                DrawEllipse(context, cloud, new Rect(x + 50, 34, 38, 16));
            }
        }
    }

    private static void DrawDebugTileRegions(DrawingContext context, CoursePreview course, double courseHeight)
    {
        if (!course.Objects.Any())
        {
            return;
        }

        foreach (var obj in course.Objects.OrderBy(item => item.Z))
        {
            var bounds = GetRawBounds(obj);
            var rect = new Rect(
                bounds.X * Tile,
                courseHeight - ((bounds.Y + bounds.Height) * Tile),
                bounds.Width * Tile,
                bounds.Height * Tile);
            var color = GetDebugRegionColor(obj);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(48, color.R, color.G, color.B)), rect);
            context.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(155, color.R, color.G, color.B)), 1), rect);
        }
    }

    private static Color GetDebugRegionColor(CourseObjectPreview obj)
    {
        var palette = new[]
        {
            Color.Parse("#F45B69"),
            Color.Parse("#2EC4B6"),
            Color.Parse("#FF9F1C"),
            Color.Parse("#7B61FF"),
            Color.Parse("#4D96FF"),
            Color.Parse("#8AC926")
        };
        return palette[Math.Abs(obj.Type) % palette.Length];
    }

    private void DrawDebugOverlay(DrawingContext context, CoursePreview course, double courseHeight)
    {
        if (!DebugLevelViewer)
        {
            return;
        }

        DebugTileSelection? selection = _debugAnchor;
        if (selection == null &&
            _debugPointerPosition is { } position &&
            TryGetTile(position, course, out var hoverX, out var hoverY))
        {
            selection = new DebugTileSelection(hoverX, hoverY, position);
        }

        if (selection is not { } active)
        {
            return;
        }

        var rect = new Rect(active.X * Tile, courseHeight - ((active.Y + 1) * Tile), Tile, Tile);
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(70, 255, 233, 99)), rect);
        context.DrawRectangle(new Pen(new SolidColorBrush(Color.Parse("#FFB000")), 2), rect);
        DrawDebugPanel(context, course, active);
    }

    private void DrawDebugPanel(DrawingContext context, CoursePreview course, DebugTileSelection selection)
    {
        var lines = BuildDebugLines(course, selection.X, selection.Y, selection.Position);
        if (lines.Count == 0)
        {
            return;
        }

        const double fontSize = 11;
        const double lineHeight = 15;
        const double padding = 8;
        var formattedLines = lines
            .Select(line => new FormattedText(
                line,
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                fontSize,
                Brushes.White))
            .ToList();

        var maxTextWidth = formattedLines.Count == 0 ? 0 : formattedLines.Max(line => line.Width);
        var panelWidth = Math.Min(720, Math.Max(260, maxTextWidth + padding * 2));
        var panelHeight = Math.Max(44, Math.Min(Math.Max(44, Bounds.Height - 12), formattedLines.Count * lineHeight + padding * 2));
        var x = selection.Position.X + 14;
        var y = selection.Position.Y + 14;
        if (x + panelWidth > Bounds.Width)
        {
            x = Math.Max(6, selection.Position.X - panelWidth - 14);
        }

        if (y + panelHeight > Bounds.Height)
        {
            y = Math.Max(6, Bounds.Height - panelHeight - 6);
        }

        var panel = new Rect(x, y, panelWidth, panelHeight);
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(235, 31, 35, 43)), panel, 4);
        context.DrawRectangle(new Pen(new SolidColorBrush(Color.Parse("#FFB000")), _debugAnchor == null ? 1 : 2), panel, 4);

        using (context.PushClip(panel))
        {
            var maxLines = Math.Max(1, (int)Math.Floor((panelHeight - padding * 2) / lineHeight));
            for (var i = 0; i < Math.Min(maxLines, formattedLines.Count); i++)
            {
                context.DrawText(formattedLines[i], new Point(x + padding, y + padding + i * lineHeight));
            }
        }
    }

    private IReadOnlyList<string> BuildDebugLines(CoursePreview course, int tileX, int tileY, Point position)
    {
        var hits = GetDebugHitCache(course)
            .GetHits(tileX, tileY)
            .OrderBy(item => item.Object.Z)
            .ToList();
        var renderedHits = hits
            .Where(item => item.Hit.RenderedSprite)
            .ToList();
        var rawOnlyHits = hits
            .Where(item => item.Hit.RawBounds && !item.Hit.RenderedSprite)
            .ToList();

        var lines = new List<string>
        {
            $"Tile: x={tileX}, y={tileY}",
            $"Screen: x={position.X:0.##}, y={position.Y:0.##}",
            $"Course: {course.Name}",
            $"Mode={course.Mode}, Theme={course.ThemeName} ({course.Theme}), Scroll={course.ScrollName} ({course.Scroll}), WidthBlocks={course.WidthBlocks}",
            $"Rendered objects on tile: {renderedHits.Count}",
            $"Raw bounds only on tile: {rawOnlyHits.Count}"
        };

        AddDebugObjectLines(lines, renderedHits, "Rendered");
        AddDebugObjectLines(lines, rawOnlyHits, "Raw bounds only");

        return lines;
    }

    private DebugHitCache GetDebugHitCache(CoursePreview course)
    {
        if (_debugHitCache != null && ReferenceEquals(_debugHitCacheCourse, course))
        {
            return _debugHitCache;
        }

        _debugHitCache = DebugHitCache.Build(course);
        _debugHitCacheCourse = course;
        return _debugHitCache;
    }

    private static void AddDebugObjectLines(
        ICollection<string> lines,
        IEnumerable<DebugObjectHit> objects,
        string heading)
    {
        var list = objects.ToList();
        if (list.Count == 0)
        {
            return;
        }

        lines.Add("");
        lines.Add($"{heading}:");
        foreach (var item in list)
        {
            var obj = item.Object;
            lines.Add("");
            lines.Add($"#{item.Index} {obj.Name} [{(obj.IsBlock ? "Block" : "Object")}]");
            lines.Add($"match={FormatTileHit(item.Hit)}");
            lines.Add($"type={obj.Type}, subtype={obj.SubType}, childType={obj.ChildType}");
            lines.Add($"construct={FormatObjectConstruct(obj)}");
            lines.Add($"pos x={obj.X}, y={obj.Y}, z={obj.Z}, width={obj.Width}, height={obj.Height}, size={obj.Size}");
            lines.Add($"rawPos x={obj.RawX}, y={obj.RawY}, z={obj.RawZ}, rem x={FloorMod(obj.RawX, 160)}, y={FloorMod(obj.RawY, 160)}, z={FloorMod(obj.RawZ, 160)}");
            lines.Add($"flags=0x{obj.Flags:X8}, childFlags=0x{obj.ChildFlags:X8}, extended=0x{obj.ExtendedData:X8} ({obj.ExtendedData})");
            lines.Add($"linkId={obj.LinkId}, effect={obj.Effect}, transform={obj.Transform}, childTransform={obj.ChildTransform}, wing={obj.Wing}");
            if (IsDirectionalObject(obj))
            {
                lines.Add($"direction={GetDirectionalObjectDirection(obj)}, rotation={GetDirectionalObjectRotation(obj) * 180 / Math.PI:0.#}deg");
                lines.Add($"direction candidates={FormatDirectionCandidates(obj)}");
            }
        }
    }

    private static string FormatObjectConstruct(CourseObjectPreview obj)
    {
        if (obj.RawDataHex.Length < 64)
        {
            return obj.RawDataHex;
        }

        return string.Join(" ",
            $"00:x={obj.RawDataHex[..8]}",
            $"04:z={obj.RawDataHex.Substring(8, 8)}",
            $"08:y={obj.RawDataHex.Substring(16, 4)}",
            $"0A:w={obj.RawDataHex.Substring(20, 2)}",
            $"0B:h={obj.RawDataHex.Substring(22, 2)}",
            $"0C:flags={obj.RawDataHex.Substring(24, 8)}",
            $"10:childFlags={obj.RawDataHex.Substring(32, 8)}",
            $"14:ext={obj.RawDataHex.Substring(40, 8)}",
            $"18:type={obj.RawDataHex.Substring(48, 2)}",
            $"19:child={obj.RawDataHex.Substring(50, 2)}",
            $"1A:link={obj.RawDataHex.Substring(52, 4)}",
            $"1C:effect={obj.RawDataHex.Substring(56, 4)}",
            $"1E:tr={obj.RawDataHex.Substring(60, 2)}",
            $"1F:childTr={obj.RawDataHex.Substring(62, 2)}");
    }

    private static bool TryGetTile(Point position, CoursePreview course, out int tileX, out int tileY)
    {
        tileX = (int)Math.Floor(position.X / Tile);
        tileY = course.HeightBlocks - 1 - (int)Math.Floor(position.Y / Tile);
        return tileX >= 0 && tileY >= 0 && tileX < course.WidthBlocks && tileY < course.HeightBlocks;
    }

    private static int FloorMod(int value, int divisor)
    {
        var mod = value % divisor;
        return mod < 0 ? mod + divisor : mod;
    }

    private static TileHit GetTileHit(CoursePreview course, CourseObjectPreview obj, int tileX, int tileY)
    {
        var rawBounds = ContainsTile(GetRawBounds(obj), tileX, tileY);
        var renderedSprite = ShouldDrawObject(course, obj) &&
                             GetRenderedTileRects(obj).Any(rect => ContainsTile(rect, tileX, tileY));
        return new TileHit(rawBounds, renderedSprite);
    }

    private static bool ShouldDrawObject(CoursePreview course, CourseObjectPreview obj)
    {
        if (obj.Type == 49 && course.ThemeName != "castle")
        {
            return false;
        }

        if (obj.Type != 7)
        {
            return true;
        }

        var renderedRects = GetRenderedTileRects(obj).ToList();
        return renderedRects.Count == 0 ||
               renderedRects.Any(rect => !IsCoveredByBaseTerrain(course, rect));
    }

    private static bool IsCoveredByBaseTerrain(CoursePreview course, TileRect rect)
    {
        foreach (var terrain in course.Objects.Where(IsBaseTerrain))
        {
            foreach (var terrainRect in GetRenderedTileRects(terrain))
            {
                if (ContainsTile(terrainRect, rect.X, rect.Y))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsBaseTerrain(CourseObjectPreview obj)
    {
        return obj.Type is 26 or 37;
    }

    private static string FormatTileHit(TileHit hit)
    {
        return hit switch
        {
            { RawBounds: true, RenderedSprite: true } => "raw bounds + rendered sprite",
            { RawBounds: true } => "raw bounds only",
            { RenderedSprite: true } => "rendered sprite only",
            _ => "none"
        };
    }

    private static TileRect GetRawBounds(CourseObjectPreview obj)
    {
        if (obj.Type == 9)
        {
            return GetPipeBounds(obj);
        }

        if (!obj.IsBlock &&
            !ObjectBoundsFromDataOrigin.Contains(obj.Type) &&
            TryGetRenderedTileBounds(obj, out var renderedBounds))
        {
            return renderedBounds;
        }

        var width = Math.Max(1, Math.Abs(obj.Width));
        var height = Math.Max(1, Math.Abs(obj.Height));
        if (!obj.IsBlock)
        {
            width = Math.Max(width, obj.Size);
            height = Math.Max(height, obj.Size == 2 ? 2 : 1);
            var x = obj.Size > 1 ? obj.X - (width / 2) : obj.X;
            return new TileRect(x, obj.Y, width, height);
        }

        return new TileRect(obj.X, obj.Y, width, height);
    }

    private static bool TryGetRenderedTileBounds(CourseObjectPreview obj, out TileRect bounds)
    {
        return TryGetTileBounds(GetRenderedTileRects(obj), out bounds);
    }

    private static bool TryGetTileBounds(IEnumerable<TileRect> tileRects, out TileRect bounds)
    {
        var rects = tileRects.ToList();
        if (rects.Count == 0)
        {
            bounds = default;
            return false;
        }

        var minX = rects.Min(rect => rect.X);
        var minY = rects.Min(rect => rect.Y);
        var maxX = rects.Max(rect => rect.X + rect.Width);
        var maxY = rects.Max(rect => rect.Y + rect.Height);
        bounds = new TileRect(minX, minY, maxX - minX, maxY - minY);
        return true;
    }

    private static IEnumerable<TileRect> GetRenderedTileRects(CourseObjectPreview obj)
    {
        foreach (var rect in GetBaseRenderedTileRects(obj))
        {
            yield return rect;
        }

        foreach (var rect in GetWingTileRects(obj))
        {
            yield return rect;
        }
    }

    private static IEnumerable<TileRect> GetBaseRenderedTileRects(CourseObjectPreview obj)
    {
        foreach (var cell in SpriteMap.GetCells(obj))
        {
            var size = Math.Max(1, obj.Size);
            var x = obj.Size == 1
                ? obj.X + (int)Math.Floor(cell.X)
                : obj.X + (int)Math.Floor(cell.X * size) - (2 - (int)Math.Ceiling(obj.Width / 2.0));
            var y = obj.Size == 1
                ? obj.Y + (int)Math.Floor(cell.Y)
                : obj.Y + (int)Math.Floor(cell.Y * size);
            yield return new TileRect(x, y, size, size);
        }
    }

    private static IEnumerable<TileRect> GetWingTileRects(CourseObjectPreview obj)
    {
        if (obj.Wing <= 0 || !TryGetTileBounds(GetBaseRenderedTileRects(obj), out var baseBounds))
        {
            yield break;
        }

        var y = baseBounds.Y + Math.Max(0, baseBounds.Height - 2);
        yield return new TileRect(baseBounds.X - 1, y, 1, 1);
        yield return new TileRect(baseBounds.X + baseBounds.Width, y, 1, 1);
    }

    private static IEnumerable<SpriteCell> GetCellsForPipeLayer(CourseObjectPreview obj, PipeDrawLayer pipeLayer)
    {
        var cells = SpriteMap.GetCells(obj);
        if (pipeLayer is PipeDrawLayer.GroundBase or PipeDrawLayer.GroundDecoration)
        {
            // Ground decorations sit in the rows above the ground tile itself.
            return obj.Type != 7
                ? pipeLayer == PipeDrawLayer.GroundBase ? cells : []
                : cells.Where(cell => pipeLayer == PipeDrawLayer.GroundDecoration ? cell.Y > 0 : cell.Y <= 0);
        }

        if (obj.Type != 9 || pipeLayer == PipeDrawLayer.All)
        {
            return cells;
        }

        return cells.Where(cell => pipeLayer == PipeDrawLayer.Outlet
            ? IsPipeOutletCell(obj, cell)
            : !IsPipeOutletCell(obj, cell));
    }

    private static bool IsPipeOutletCell(CourseObjectPreview pipe, SpriteCell cell)
    {
        var direction = GetPipeDirection(pipe);
        var length = Math.Max(1, pipe.Height);
        return direction switch
        {
            0 => cell.X >= length - 1,
            1 => cell.X <= -(length - 1),
            2 => cell.Y >= length - 1,
            _ => cell.Y <= -(length - 1)
        };
    }

    private static bool IsPipeContentObject(CourseObjectPreview obj, IReadOnlyList<CourseObjectPreview> pipes)
    {
        return TryFindPipeForContent(obj, pipes, out _);
    }

    private static bool TryFindPipeForContent(
        CourseObjectPreview obj,
        IReadOnlyList<CourseObjectPreview> pipes,
        out CourseObjectPreview pipe)
    {
        pipe = null!;
        if (obj.Type is 9 or 59 || obj.IsBlock)
        {
            return false;
        }

        foreach (var candidate in pipes)
        {
            if (!IsPipeContentMatch(obj, candidate))
            {
                continue;
            }

            pipe = candidate;
            return true;
        }

        return false;
    }

    private static bool IsPipeContentMatch(CourseObjectPreview obj, CourseObjectPreview pipe)
    {
        return pipe.LinkId >= 0 && obj.LinkId == pipe.LinkId;
    }

    private static bool TryCreatePipeChild(CourseObjectPreview pipe, out CourseObjectPreview child)
    {
        child = null!;
        if (pipe.Type != 9 || pipe.ChildType < 0)
        {
            return false;
        }

        var childFlags = pipe.ChildFlags;
        var childType = pipe.ChildType;
        var isBlock = false;
        var size = childType != 3 ? (int)(((childFlags & 0x4000) >> 14) + 1) : 1;

        child = new CourseObjectPreview
        {
            X = pipe.X,
            Y = pipe.Y,
            Z = pipe.Z,
            Width = 1,
            Height = 1,
            Flags = childFlags,
            ChildFlags = 0,
            ExtendedData = pipe.ExtendedData,
            Type = childType,
            ChildType = -1,
            LinkId = pipe.LinkId,
            Effect = pipe.Effect,
            Transform = pipe.ChildTransform,
            ChildTransform = -1,
            Name = $"Pipe child type {childType}",
            IsBlock = isBlock,
            SubType = (int)((childFlags & 7 & 4) >> 2),
            Wing = (int)((childFlags & 7 & 2) >> 1),
            Size = Math.Max(1, size)
        };
        return true;
    }

    private static TileRect GetPipeBounds(CourseObjectPreview pipe)
    {
        var direction = GetPipeDirection(pipe);
        var length = Math.Max(1, pipe.Height);
        return direction switch
        {
            0 => new TileRect(pipe.X, pipe.Y - 1, length, 2),
            1 => new TileRect(pipe.X - (length - 1), pipe.Y, length, 2),
            2 => new TileRect(pipe.X, pipe.Y, 2, length),
            _ => new TileRect(pipe.X - 1, pipe.Y - (length - 1), 2, length)
        };
    }

    private static CourseRect GetPipeOutletPlacement(CourseObjectPreview pipe)
    {
        var direction = GetPipeDirection(pipe);
        var length = Math.Max(1, pipe.Height);
        return direction switch
        {
            0 => new CourseRect(pipe.X + length - 1, pipe.Y - 0.5, 1, 1),
            1 => new CourseRect(pipe.X - (length - 1), pipe.Y + 0.5, 1, 1),
            2 => new CourseRect(pipe.X + 0.5, pipe.Y + length - 1, 1, 1),
            _ => new CourseRect(pipe.X - 0.5, pipe.Y - (length - 1), 1, 1)
        };
    }

    private static int GetPipeDirection(CourseObjectPreview pipe)
    {
        return (int)((pipe.Flags & 0x60) / 0x20);
    }

    private static bool ContainsTile(TileRect rect, int tileX, int tileY)
    {
        return tileX >= rect.X &&
               tileX < rect.X + rect.Width &&
               tileY >= rect.Y &&
               tileY < rect.Y + rect.Height;
    }

    private static bool Intersects(TileRect a, TileRect b)
    {
        return a.X < b.X + b.Width &&
               a.X + a.Width > b.X &&
               a.Y < b.Y + b.Height &&
               a.Y + a.Height > b.Y;
    }

    private static void DrawEllipse(DrawingContext context, IBrush brush, Rect rect)
    {
        context.DrawEllipse(brush, null, rect.Center, rect.Width / 2, rect.Height / 2);
    }

    private static void DrawCourseObject(
        DrawingContext context,
        CoursePreview course,
        CourseObjectPreview obj,
        double courseHeight,
        PipeDrawLayer pipeLayer = PipeDrawLayer.All)
    {
        var cells = GetCellsForPipeLayer(obj, pipeLayer).ToList();
        if (cells.Count == 0)
        {
            if (pipeLayer is not (PipeDrawLayer.All or PipeDrawLayer.GroundBase))
            {
                return;
            }

            if (SpriteAssets.TryGetFormatSprite(obj, out var formatBitmap))
            {
                DrawWings(context, course, obj, courseHeight);
                DrawFormatSprite(context, course, obj, courseHeight, formatBitmap);
                return;
            }

            DrawWings(context, course, obj, courseHeight);
            DrawFallback(context, obj, courseHeight);
            return;
        }

        var bitmap = SpriteAssets.GetSheet(course, obj.IsBlock);
        var sourceSize = SpriteAssets.GetSourceTileSize(course.Mode, obj.IsBlock);
        if (bitmap == null)
        {
            if (SpriteAssets.TryGetFormatSprite(obj, out var formatBitmap))
            {
                DrawWings(context, course, obj, courseHeight);
                DrawFormatSprite(context, course, obj, courseHeight, formatBitmap);
                return;
            }

            DrawWings(context, course, obj, courseHeight);
            DrawFallback(context, obj, courseHeight);
            return;
        }

        var rotateDirectionalObject = IsDirectionalObject(obj);
        var rotation = GetObjectRotation(obj);
        var flip = !rotateDirectionalObject && ShouldFlipHorizontally(obj);
        // Enemies on a right-hand wall or the ceiling are mirrored after turning, so they still face their way.
        if (obj.Type is 25 or 28 or 40 && ((obj.Flags >> 25) & 3) is 0 or 2)
        {
            flip = !flip;
        }
        var center = GetObjectRotationPivot(obj, cells, courseHeight);
        IDisposable? transform = Math.Abs(rotation) > double.Epsilon
            ? context.PushTransform(Matrix.CreateTranslation(-center.X, -center.Y) *
                                    Matrix.CreateRotation(rotation) *
                                    Matrix.CreateTranslation(center.X, center.Y))
            : null;
        using (transform)
        {
            foreach (var rawCell in cells)
            {
                var cell = AdjustCell(course, obj, rawCell);
                var custom = cell.Custom == null ? null : SpriteAssets.GetCustom(cell.Custom);
                var cellBitmap = custom ?? bitmap;
                var source = custom != null
                    ? new Rect(0, 0, custom.PixelSize.Width, custom.PixelSize.Height)
                    : new Rect(cell.SourceX * sourceSize, cell.SourceY * sourceSize, sourceSize, sourceSize);
                var size = Math.Max(1, obj.Size);
                var destX = obj.Size == 1
                    ? (obj.X + cell.X) * Tile
                    : (obj.X + (cell.X * size) - (2 - Math.Ceiling(obj.Width / 2.0))) * Tile;
                var destY = obj.Size == 1
                    ? courseHeight - ((obj.Y + cell.Y + 1) * Tile)
                    : courseHeight - ((obj.Y + (cell.Y * size) + 2) * Tile);
                var dest = new Rect(destX, destY, Tile * size, Tile * size);
                if (custom != null && custom.PixelSize.Height != custom.PixelSize.Width)
                {
                    // Taller custom sprites (shoe with its Goomba) keep their aspect and stand on the cell's bottom.
                    var height = dest.Width * custom.PixelSize.Height / custom.PixelSize.Width;
                    dest = new Rect(dest.X, dest.Bottom - height, dest.Width, height);
                }
                if (dest.Right < 0 || dest.Left > course.WidthBlocks * Tile || dest.Bottom < 0 || dest.Top > courseHeight)
                {
                    continue;
                }

                if (obj.Type == 47 && custom == null)
                {
                    DrawCannonCell(context, cellBitmap, source, dest, flip, obj, SpriteAssets.NormalizeMode(course.Mode));
                    continue;
                }

                if (cell.Opacity < 1)
                {
                    using (context.PushOpacity(cell.Opacity))
                    {
                        DrawSpriteImage(context, cellBitmap, source, dest, flip);
                    }
                }
                else
                {
                    DrawSpriteImage(context, cellBitmap, source, dest, flip);
                }
            }

            if (pipeLayer != PipeDrawLayer.Outlet)
            {
                DrawWings(context, course, obj, courseHeight);
            }
        }

        if (obj.Type == 55)
        {
            DrawDoorSuit(context, obj, courseHeight);
        }
    }

    /// <summary>
    /// Per course style and theme changes to a sprite cell, and the custom sprites for variants the
    /// sheets lack (from ThePalmetto's smm-course-viewer pull requests).
    /// </summary>
    private static SpriteCell AdjustCell(CoursePreview course, CourseObjectPreview obj, SpriteCell cell)
    {
        var mode = SpriteAssets.NormalizeMode(course.Mode);
        var folder = SpriteAssets.CustomFolder(mode);
        var retro = mode is "M1" or "M3";
        var dark = course.ThemeName is "underground" or "castle" or "ghostHouse";

        if (obj.Type == 52 && mode == "WU")
        {
            // NSMBU Wiggler: a little further left, head higher, flower is part of the head sprite.
            var shift = ShouldFlipHorizontally(obj) ? 0.25 : -0.25;
            if (cell is { SourceX: 8, SourceY: 4 })
            {
                return cell with { Opacity = 0 };
            }

            cell = cell with { X = cell.X + shift, Y = cell.SourceY == 5 ? cell.Y + 0.25 : cell.Y };
        }

        // NSMBU burner: the flame sprite fades out at its bottom, so it is moved down onto the nozzle.
        if (obj.Type == 54 && mode == "WU" && cell.SourceX == 10)
        {
            return cell with { Y = cell.Y - 0.4 };
        }

        switch (obj.Type)
        {
            // Shellmet: the empty shell a shaken Spiny / Buzzy Beetle becomes.
            case 25 when obj.SubType == 1:
                return cell with { Custom = $"{folder}/spiny-shelmet.png" };
            case 28 when obj.SubType == 1:
                return cell with { Custom = retro ? $"{folder}/buzzy-shelmet-{(dark ? "green" : "black")}.png" : $"{folder}/buzzy-shelmet.png" };
            // SMB1/SMB3: black Buzzy Beetles outside, blue-grey in dark areas.
            case 28 when retro && !dark && cell is { SourceX: 4, SourceY: 4 }:
                return cell with { SourceX = 3 };
            // Goomba's Shoe / Stiletto with the Goomba in it (SMW/NSMBU show Yoshi's egg instead).
            case 45 when retro:
                return cell with { Custom = $"{folder}/{(obj.SubType == 1 ? "stiletto" : "shoe")}-goomba.png" };
            // Angry Wiggler body segments.
            case 52 when obj.SubType == 1 && cell is { SourceX: 9, SourceY: 4 }:
                return cell with { Custom = mode switch
                {
                    "M1" => "smb1/angry-wiggler-body-smb1.png",
                    "M3" => "smb3/angry-wiggler-body-smb3.png",
                    "MW" => "smw/angry-wiggler-body-smw.png",
                    _ => "nsmbu/angry-wiggler-body-nsmb.png"
                } };
            // P Switch (not the P Door) in SMB1 and NSMBU.
            case 18 when obj.SubType == 0 && mode is "M1" or "WU":
                return cell with { Custom = $"{folder}/p-switch.png" };
            // SMB1/SMB3 dark themes use the green palette for these.
            case 15 when retro && dark && cell.SourceX == 13:
                return cell with { SourceY = 1 };
            case 57 when retro && dark && cell.SourceY == 7:
                return cell with { SourceX = 6 };
            case 61 when retro && dark && cell is { SourceX: 11, SourceY: 7 }:
                return cell with { SourceX = 12 };
            default:
                return cell;
        }
    }

    /// <summary>
    /// Doors come in pairs (up to four per area); the editor marks each pair with a card symbol on the
    /// lower tile. Bits 20-22 of the flags are the door index, two per pair.
    /// </summary>
    private static void DrawDoorSuit(DrawingContext context, CourseObjectPreview door, double courseHeight)
    {
        var pair = (int)((door.Flags >> 20) & 7) >> 1;
        var symbol = SpriteAssets.GetCustom($"symbols/{pair switch { 0 => "spade", 1 => "club", 2 => "heart", _ => "diamond" }}.png");
        if (symbol == null)
        {
            return;
        }

        var size = Math.Max(1, door.Size);
        var edge = Tile * 0.8 * size;
        var left = door.X * Tile + (Tile * size - edge) / 2;
        var top = courseHeight - ((door.Y + size) * Tile) + (Tile * size - edge) / 2;
        context.DrawImage(symbol, new Rect(0, 0, symbol.PixelSize.Width, symbol.PixelSize.Height), new Rect(left, top, edge, edge));
    }

    /// <summary>
    /// Rotation of objects that can sit on walls and ceilings or point somewhere (clockwise, radians).
    /// Bits 25-26 of the flags say which surface an enemy or cannon is stuck to: 3 floor, 2 ceiling,
    /// 1 wall on its left, 0 wall on its right (checked against the blocks next to them in 544 courses).
    /// </summary>
    private static double GetObjectRotation(CourseObjectPreview obj)
    {
        if (IsDirectionalObject(obj))
        {
            return GetDirectionalObjectRotation(obj);
        }

        var surface = ((obj.Flags >> 25) & 3) switch
        {
            2 => Math.PI,
            1 => Math.PI / 2,
            0 => -Math.PI / 2,
            _ => 0.0
        };
        return obj.Type switch
        {
            // Spike Top walks on every surface; Spiny and Buzzy Beetle also hang from ceilings.
            40 => surface,
            25 or 28 => surface,
            // Cannon: the mount stands on its surface, the barrel is aimed on top (GetCannonAim).
            47 => surface,
            // Burner: bits 3-4 are the flame direction, 0 up, 1 right, 2 down, 3 left.
            54 => ((obj.Flags >> 3) & 3) * Math.PI / 2,
            _ => 0
        };
    }

    /// <summary>
    /// Cannon barrel angle relative to its mount (clockwise, radians). Bits 22-24: 0 up-left, 1 up,
    /// 2 up-right, 3 right, 4 left, seen on the floor (ThePalmetto's smm-course-viewer cannon fix).
    /// </summary>
    private static double GetCannonAim(CourseObjectPreview obj) =>
        (((obj.Flags >> 22) & 7) switch { 0 => -45, 2 => 45, 3 => 90, 4 => -90, _ => 0 }) * Math.PI / 180;

    /// <summary>
    /// Draws a cannon as its body turning on the pivot bolt, with the feet on top of it, staying on
    /// their surface. Body and feet are cut from the sheet's cannon tile by tools/cannonparts.py.
    /// </summary>
    private static void DrawCannonCell(DrawingContext context, Bitmap bitmap, Rect source, Rect dest, bool flip,
        CourseObjectPreview obj, string mode)
    {
        var parts = $"{SpriteAssets.CustomFolder(mode)}/cannon-{(obj.SubType == 1 ? "red" : "black")}";
        var barrel = SpriteAssets.GetCustom(parts + "-barrel.png");
        var mount = SpriteAssets.GetCustom(parts + "-mount.png");
        if (barrel == null || mount == null)
        {
            DrawSpriteImage(context, bitmap, source, dest, flip);
            return;
        }

        // Centre of the pivot bolt inside the tile, from the top, in 16ths of the tile.
        var pivot = mode switch { "M1" => 7.5, "WU" => 9.5, _ => 6.5 } / 16;
        var center = new Point(dest.Center.X, dest.Y + dest.Height * pivot);
        using (context.PushTransform(Matrix.CreateTranslation(-center.X, -center.Y) *
                                     Matrix.CreateRotation(GetCannonAim(obj)) *
                                     Matrix.CreateTranslation(center.X, center.Y)))
        {
            DrawSpriteImage(context, barrel, new Rect(0, 0, barrel.PixelSize.Width, barrel.PixelSize.Height), dest, flip);
        }

        DrawSpriteImage(context, mount, new Rect(0, 0, mount.PixelSize.Width, mount.PixelSize.Height), dest, flip);
    }

    /// <summary>Burners turn around their base tile; everything else around the middle of its sprite.</summary>
    private static Point GetObjectRotationPivot(CourseObjectPreview obj, IReadOnlyList<SpriteCell> cells, double courseHeight)
    {
        if (obj.Type == 54)
        {
            var size = Math.Max(1, obj.Size);
            return new Point((obj.X + size / 2.0) * Tile, courseHeight - ((obj.Y + size / 2.0) * Tile));
        }

        return GetObjectRenderCenter(obj, cells, courseHeight);
    }

    // Scenery at the end of the course, drawn behind all objects.
    private static void DrawGoalScenery(DrawingContext context, CoursePreview course, double courseHeight)
    {
        var goal = course.Objects.FirstOrDefault(obj => obj.Type == 27);
        if (goal == null)
        {
            return;
        }

        var sheet = SpriteAssets.GetSheet(course, block: false);
        if (sheet == null)
        {
            return;
        }

        var ts = SpriteAssets.GetSourceTileSize(course.Mode, block: false);
        var right = course.WidthBlocks * Tile;

        if (course.ThemeName == "castle")
        {
            // 5x5 castle at the right course edge, 3x3 door on its lower left.
            var castleX = right - (5 * Tile);
            var castleY = courseHeight - ((goal.Y + 5) * Tile);
            DrawSheetTiles(context, sheet, ts, 6, 11, 5, 5, new Rect(castleX, castleY, 5 * Tile, 5 * Tile));
            DrawSheetTiles(context, sheet, ts, 3, 13, 3, 3, new Rect(castleX, castleY + (2 * Tile), 3 * Tile, 3 * Tile));
            return;
        }

        switch (course.Mode)
        {
            case "M1":
            case "WU":
            {
                var castleY = courseHeight - ((goal.Y + 5) * Tile);
                DrawSheetTiles(context, sheet, ts, 11, 11, 5, 5, new Rect(right - (5 * Tile), castleY, 5 * Tile, 5 * Tile));
                return;
            }
            case "M3":
                DrawSmb3GoalScenery(context, course, sheet, ts, goal, courseHeight);
                return;
        }
    }

    private static void DrawSmb3GoalScenery(
        DrawingContext context,
        CoursePreview course,
        Bitmap sheet,
        int ts,
        CourseObjectPreview goal,
        double courseHeight)
    {
        var widthBlocks = course.WidthBlocks;
        const double hillWidth = 4;
        const double hillHeight = 4.5;
        var drawY = courseHeight - ((goal.Y + 3.5) * Tile);

        // Black area over the last 19 tiles, built from the black sheet tile.
        var backgroundX = (widthBlocks - 19) * Tile;
        DrawSheetTiles(context, sheet, ts, 0, 0, 1, 1, new Rect(backgroundX, 0, 19 * Tile, courseHeight));

        var leftHillX = (widthBlocks - 16) * Tile;
        var leftHillY = drawY - (3 * Tile);
        var lowerHillX = leftHillX + Tile;
        var lowerHillY = leftHillY + (2 * Tile);

        // Mirrored hill to the right of the goal.
        var rightHillX = (widthBlocks - 3 - hillWidth) * Tile;
        DrawSpriteImage(
            context,
            sheet,
            new Rect(12 * ts, 12 * ts, hillWidth * ts, hillHeight * ts),
            new Rect(rightHillX, drawY, hillWidth * Tile, hillHeight * Tile),
            flipHorizontally: true);

        // Lower hill group on the left.
        DrawSheetTiles(context, sheet, ts, 13, 12, 3, hillHeight, new Rect(lowerHillX + Tile, lowerHillY, 3 * Tile, hillHeight * Tile));
        DrawSheetTiles(context, sheet, ts, 12, 12, 1, 1.5, new Rect(lowerHillX, lowerHillY, Tile, 1.5 * Tile));
        DrawSheetTiles(context, sheet, ts, 0, 0, 1, 1, new Rect(lowerHillX, lowerHillY + (1.5 * Tile), Tile, 2.5 * Tile));
        DrawSheetTiles(context, sheet, ts, 12, 14, 1, 2, new Rect(lowerHillX - Tile, lowerHillY + (2 * Tile), Tile, 2 * Tile));
        DrawSheetTiles(context, sheet, ts, 15, 15, 1, 0.5, new Rect(lowerHillX + (3 * Tile), lowerHillY + ((hillHeight - 0.5) * Tile), Tile, 0.5 * Tile));

        // Upper hill on the left.
        DrawSheetTiles(context, sheet, ts, 12, 12, hillWidth, hillHeight, new Rect(leftHillX, leftHillY, hillWidth * Tile, hillHeight * Tile));

        // Small hill below it, without its top half tile.
        var smallHillX = leftHillX - Tile;
        var smallHillY = leftHillY + (5 * Tile);
        DrawSheetTiles(context, sheet, ts, 13, 14.5, 2, 1, new Rect(smallHillX, smallHillY + (0.5 * Tile), 2 * Tile, Tile));

        // White outlines and fading dotted trails below the hills.
        var pixel = Tile / 16.0;
        var white = Brushes.White;
        context.FillRectangle(white, new Rect(leftHillX, leftHillY + (2 * Tile), pixel, (smallHillY + (0.5 * Tile)) - (leftHillY + (2 * Tile))));
        context.FillRectangle(white, new Rect(lowerHillX + (3 * Tile) - pixel, lowerHillY + ((hillHeight - 0.5) * Tile), pixel, 0.5 * Tile));

        void DrawHillDots(double x, double startY, double length)
        {
            for (var offset = 0.0; offset < length; offset += 2 * pixel)
            {
                using (context.PushOpacity(1 - ((offset / length) * 0.85)))
                {
                    context.FillRectangle(white, new Rect(Math.Round(x), Math.Round(startY + offset), pixel, pixel));
                }
            }
        }

        DrawHillDots(smallHillX + pixel, smallHillY + (1.5 * Tile), 2 * Tile);
        DrawHillDots(smallHillX + (2 * Tile) - (2 * pixel), smallHillY + (1.5 * Tile), 2 * Tile);
        DrawHillDots(lowerHillX + (3 * Tile) - pixel, lowerHillY + (hillHeight * Tile), 2 * Tile);

        // Vertical sawtooth edge: the 5x1 strip at (11, 11) rotated 90ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€¦Ã‚Â¡ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã…Â¡ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â° counterclockwise.
        var sawX = (widthBlocks - 19.5) * Tile;
        var stripHeight = 5 * Tile;
        using (context.PushClip(new Rect(sawX, 0, Tile, courseHeight)))
        {
            for (var sawY = 0.0; sawY < courseHeight; sawY += stripHeight)
            {
                using (context.PushTransform(Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(sawX, sawY + stripHeight)))
                {
                    DrawSheetTiles(context, sheet, ts, 11, 11, 5, 1, new Rect(0, 0, 5 * Tile, Tile));
                }
            }
        }
    }

    private static bool TryDrawSpecialObject(DrawingContext context, CoursePreview course, CourseObjectPreview obj, double courseHeight)
    {
        if (obj.Type is not (24 or 27))
        {
            return false;
        }

        var sheet = SpriteAssets.GetSheet(course, block: false);
        if (sheet == null)
        {
            return false;
        }

        var sourceSize = SpriteAssets.GetSourceTileSize(course.Mode, block: false);
        if (obj.Type == 24)
        {
            DrawFireBar(context, sheet, sourceSize, obj, courseHeight);
        }
        else
        {
            DrawGoal(context, course, sheet, sourceSize, obj, courseHeight);
        }

        return true;
    }

    private static void DrawSheetTiles(
        DrawingContext context,
        Bitmap sheet,
        int sourceSize,
        double sourceX,
        double sourceY,
        double sourceWidth,
        double sourceHeight,
        Rect dest)
    {
        context.DrawImage(
            sheet,
            new Rect(sourceX * sourceSize, sourceY * sourceSize, sourceWidth * sourceSize, sourceHeight * sourceSize),
            dest);
    }

    // Fire bar: bits 22-24 of the flags select the length (4 to 18 fireballs),
    // the full 32-bit extended data is the start angle as a fraction of a turn.
    private static void DrawFireBar(DrawingContext context, Bitmap sheet, int sourceSize, CourseObjectPreview obj, double courseHeight)
    {
        var lengthIndex = (int)((obj.Flags >> 22) & 7);
        var fireballCount = 4 + (lengthIndex * 2);
        var rotationFraction = obj.ExtendedData / 4294967296.0;
        var angle = ((90 - (rotationFraction * 360) + 360) % 360) * Math.PI / 180;

        var baseRect = new Rect(obj.X * Tile, courseHeight - ((obj.Y + 1) * Tile), Tile, Tile);
        DrawSheetTiles(context, sheet, sourceSize, 13, 2, 1, 1, baseRect);

        var center = baseRect.Center;
        var spacing = Tile / 2;
        for (var i = 0; i < fireballCount; i++)
        {
            var distance = i * spacing;
            var fireCenter = new Point(center.X + (Math.Sin(angle) * distance), center.Y - (Math.Cos(angle) * distance));
            using (context.PushTransform(Matrix.CreateRotation(angle) * Matrix.CreateTranslation(fireCenter.X, fireCenter.Y)))
            {
                DrawSheetTiles(context, sheet, sourceSize, 14, 2, 1, 1, new Rect(-Tile / 2, -Tile / 2, Tile, Tile));
            }
        }
    }

    private static void DrawGoal(DrawingContext context, CoursePreview course, Bitmap sheet, int sourceSize, CourseObjectPreview obj, double courseHeight)
    {
        var x = obj.X * Tile;
        // Top edge of the tile row the goal stands on.
        var bottomY = courseHeight - ((obj.Y + 1) * Tile);

        if (course.ThemeName == "castle")
        {
            // Axe (2x3) above the bridge end, chain and base below it.
            var axeY = bottomY - (3 * Tile);
            DrawSheetTiles(context, sheet, sourceSize, 1, 14, 2, 1, new Rect(x - (2 * Tile), bottomY, 2 * Tile, Tile));
            DrawSheetTiles(context, sheet, sourceSize, 1, 15, 2, 1, new Rect(x, bottomY, 2 * Tile, Tile));
            DrawSheetTiles(context, sheet, sourceSize, 13, 8, 2, 3, new Rect(x, axeY, 2 * Tile, 3 * Tile));
            return;
        }

        switch (course.Mode)
        {
            case "MW":
                DrawWorldGoal(context, sheet, sourceSize, obj, x, bottomY);
                return;
            case "M3":
            {
                // 2x2 goal box with the roulette mushroom in its center.
                var goalY = bottomY - (4.5 * Tile);
                DrawSheetTiles(context, sheet, sourceSize, 6, 2, 2, 2, new Rect(x, goalY, 2 * Tile, 2 * Tile));
                DrawSheetTiles(context, sheet, sourceSize, 15, 6, 1, 1, new Rect(x + (Tile / 2), goalY + (Tile / 2), Tile, Tile));
                return;
            }
            default:
                DrawFlagpole(context, sheet, sourceSize, obj, x, bottomY);
                return;
        }
    }

    private static void DrawFlagpole(DrawingContext context, Bitmap sheet, int sourceSize, CourseObjectPreview obj, double x, double bottomY)
    {
        var poleHeight = Math.Max(2, obj.Height);
        DrawSheetTiles(context, sheet, sourceSize, 6, 3, 1, 1, new Rect(x, bottomY, Tile, Tile));
        for (var row = 1; row < poleHeight - 1; row++)
        {
            DrawSheetTiles(context, sheet, sourceSize, 7, 2, 1, 1, new Rect(x, bottomY - (row * Tile), Tile, Tile));
        }

        var topY = bottomY - ((poleHeight - 1) * Tile);
        DrawSheetTiles(context, sheet, sourceSize, 6, 2, 1, 1, new Rect(x, topY, Tile, Tile));

        // Flag hangs one tile below the ball, mirrored to the left of the pole.
        DrawSpriteImage(
            context,
            sheet,
            new Rect(7 * sourceSize, 3 * sourceSize, sourceSize, sourceSize),
            new Rect(x + (Tile / 2) - Tile, topY + Tile, Tile, Tile),
            flipHorizontally: true);
    }

    private static void DrawWorldGoal(DrawingContext context, Bitmap sheet, int sourceSize, CourseObjectPreview obj, double x, double bottomY)
    {
        var goalHeight = Math.Max(2, obj.Height - 2);
        var rightX = x + (2 * Tile);
        var topY = bottomY - ((goalHeight - 1) * Tile);

        for (var row = 0; row < goalHeight - 1; row++)
        {
            var drawY = bottomY - (row * Tile);
            // The topmost left post section stays open for the goal tape.
            if (row != goalHeight - 2)
            {
                DrawSheetTiles(context, sheet, sourceSize, 6, 3, 1, 1, new Rect(x, drawY, Tile, Tile));
            }

            DrawSheetTiles(context, sheet, sourceSize, 7, 3, 1, 1, new Rect(rightX, drawY, Tile, Tile));
        }

        DrawSheetTiles(context, sheet, sourceSize, 7, 3.5, 1, 0.5, new Rect(rightX, topY + (Tile / 2), Tile, Tile / 2));
        DrawSheetTiles(context, sheet, sourceSize, 7, 2, 1, 1, new Rect(rightX, topY - (Tile / 2), Tile, Tile));

        var tape = SpriteAssets.GetFormatBitmap("27-0.png");
        if (tape != null)
        {
            context.DrawImage(tape, new Rect(0, 0, tape.Size.Width, tape.Size.Height), new Rect(x, topY, 2 * Tile, 2 * Tile));
        }
    }

    private static bool IsDirectionalObject(CourseObjectPreview obj)
    {
        return obj.Type is 66 or 67;
    }

    private static double GetDirectionalObjectRotation(CourseObjectPreview obj)
    {
        // One-way walls have four orientations (90ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€¦Ã‚Â¡ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã…Â¡ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â° steps); arrow signs and
        // checkpoint flags have eight (45ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€¦Ã‚Â¡ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã…Â¡ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â° steps). Rotation is clockwise.
        var step = obj.Type == 67 ? Math.PI / 2 : Math.PI / 4;
        return GetDirectionalObjectDirection(obj) * step;
    }

    private static int GetDirectionalObjectDirection(CourseObjectPreview obj)
    {
        return obj.Type switch
        {
            // Arrow sign: direction index in bits 22-24 of the object flags.
            66 when obj.SubType == 0 => (int)((obj.Flags >> 22) & 7),
            // Checkpoint flag: direction index in bits 22-24 of the child flags.
            66 => (int)((obj.ChildFlags >> 22) & 7),
            // One-way wall: direction index in bits 22-23 of the object flags.
            67 => (int)((obj.Flags >> 22) & 3),
            _ => 0
        };
    }

    private static string FormatDirectionCandidates(CourseObjectPreview obj)
    {
        return $"direction:{GetDirectionalObjectDirection(obj)}, flags22:{(obj.Flags >> 22) & 7}, childFlags22:{(obj.ChildFlags >> 22) & 7}, transform:{obj.Transform}";
    }

    /// <summary>Things in a pipe sit upright in its opening, whichever way the pipe points.</summary>
    /// <summary>Objects in a pipe stand on its opening, so they turn with the pipe (0 right, 1 left, 2 up, 3 down).</summary>
    private static double GetPipeChildRotation(CourseObjectPreview pipe) =>
        GetPipeDirection(pipe) switch { 0 => Math.PI / 2, 1 => -Math.PI / 2, 3 => Math.PI, _ => 0 };

    private static Point GetObjectRenderCenter(CourseObjectPreview obj, IReadOnlyList<SpriteCell> cells, double courseHeight)
    {
        var size = Math.Max(1, obj.Size);
        var minX = cells.Min(cell => obj.Size == 1
            ? obj.X + cell.X
            : obj.X + (cell.X * size) - (2 - Math.Ceiling(obj.Width / 2.0)));
        var maxX = cells.Max(cell => obj.Size == 1
            ? obj.X + cell.X + size
            : obj.X + (cell.X * size) - (2 - Math.Ceiling(obj.Width / 2.0)) + size);
        var minY = cells.Min(cell => obj.Size == 1
            ? obj.Y + cell.Y
            : obj.Y + (cell.Y * size));
        var maxY = cells.Max(cell => obj.Size == 1
            ? obj.Y + cell.Y + size
            : obj.Y + (cell.Y * size) + size);
        return new Point(((minX + maxX) / 2) * Tile, courseHeight - (((minY + maxY) / 2) * Tile));
    }

    private static void DrawPipeChild(
        DrawingContext context,
        CoursePreview course,
        CourseObjectPreview pipe,
        CourseObjectPreview child,
        double courseHeight)
    {
        var cells = SpriteMap.GetCells(child).ToList();
        if (cells.Count == 0)
        {
            return;
        }

        var bitmap = SpriteAssets.GetSheet(course, block: false);
        if (bitmap == null)
        {
            return;
        }

        var sourceSize = SpriteAssets.GetSourceTileSize(course.Mode, block: false);
        var size = Math.Max(1, child.Size);
        var minX = cells.Min(cell => cell.X * size);
        var maxX = cells.Max(cell => (cell.X * size) + size);
        var minY = cells.Min(cell => cell.Y * size);
        var maxY = cells.Max(cell => (cell.Y * size) + size);
        var sourceWidth = Math.Max(1, maxX - minX);
        var sourceHeight = Math.Max(1, maxY - minY);
        // The object is drawn upright (as if the pipe pointed up), standing a quarter tile inside the
        // pipe's opening, then turned with the pipe. The pipe is drawn over its feet.
        var target = GetPipeOutletPlacement(pipe);
        var outward = GetPipeDirection(pipe) switch { 0 => new Vector(1, 0), 1 => new Vector(-1, 0), 3 => new Vector(0, -1), _ => new Vector(0, 1) };
        // Items (coins, power-ups, springs, switches) stay upright and sit just outside the opening.
        var isItem = child.Type is 8 or 10 or 18 or 19 or 20 or 33 or 34 or 35 or 44;
        var rotation = isItem ? 0 : GetPipeChildRotation(pipe);
        var inset = isItem ? -0.5 : 0.25;
        var pivotX = target.X + (target.Width / 2) + (outward.X * (0.5 - inset));
        var pivotY = target.Y + (target.Height / 2) + (outward.Y * (0.5 - inset));
        if (isItem)
        {
            // Centre the item on the point half a tile out of the opening.
            pivotY -= sourceHeight / 2.0;
        }

        var originX = pivotX - (sourceWidth / 2) - minX;
        var originY = pivotY - minY;
        var rotateDirectionalObject = IsDirectionalObject(child);
        var center = new Point(pivotX * Tile, courseHeight - (pivotY * Tile));
        IDisposable? transform = Math.Abs(rotation) > double.Epsilon
            ? context.PushTransform(Matrix.CreateTranslation(-center.X, -center.Y) *
                                    Matrix.CreateRotation(rotation) *
                                    Matrix.CreateTranslation(center.X, center.Y))
            : null;

        using (transform)
        {
            foreach (var cell in cells)
            {
                var source = new Rect(cell.SourceX * sourceSize, cell.SourceY * sourceSize, sourceSize, sourceSize);
                var dest = new Rect(
                    (originX + (cell.X * size)) * Tile,
                    courseHeight - ((originY + (cell.Y * size) + size) * Tile),
                    Tile * size,
                    Tile * size);
                if (dest.Right < 0 || dest.Left > course.WidthBlocks * Tile || dest.Bottom < 0 || dest.Top > courseHeight)
                {
                    continue;
                }

                if (cell.Opacity < 1)
                {
                    using (context.PushOpacity(cell.Opacity))
                    {
                        DrawSpriteImage(context, bitmap, source, dest, !rotateDirectionalObject && ShouldFlipHorizontally(child));
                    }
                }
                else
                {
                    DrawSpriteImage(context, bitmap, source, dest, !rotateDirectionalObject && ShouldFlipHorizontally(child));
                }
            }
        }
    }

    private static void DrawSpriteImage(DrawingContext context, Bitmap bitmap, Rect source, Rect dest, bool flipHorizontally)
    {
        if (!flipHorizontally)
        {
            context.DrawImage(bitmap, source, dest);
            return;
        }

        // Mirror around the vertical center line of dest: x' = left + right - x.
        using (context.PushTransform(Matrix.CreateScale(-1, 1) * Matrix.CreateTranslation(dest.Left + dest.Right, 0)))
        {
            context.DrawImage(bitmap, source, dest);
        }
    }

    private static void DrawWings(
        DrawingContext context,
        CoursePreview course,
        CourseObjectPreview obj,
        double courseHeight)
    {
        if (obj.Wing <= 0)
        {
            return;
        }

        var bitmap = SpriteAssets.GetSheet(course, block: false);
        if (bitmap == null)
        {
            return;
        }

        var layout = WingLayouts.Get(SpriteAssets.NormalizeMode(course.Mode), obj);
        if (layout == null)
        {
            return;
        }

        var sourceSize = SpriteAssets.GetSourceTileSize(course.Mode, block: false);
        var (count, scale, leftX, rightX, y) = layout.Value;
        var wing = Tile * scale;
        var top = courseHeight - ((obj.Y + y + scale) * Tile);
        if (count == 2)
        {
            DrawWingCell(context, bitmap, sourceSize, LeftWingCell, new Rect((obj.X + leftX) * Tile, top, wing, wing));
        }

        DrawWingCell(context, bitmap, sourceSize, RightWingCell, new Rect((obj.X + rightX) * Tile, top, wing, wing));
    }

    /// <summary>
    /// Where wings go, per object, size and course style, in tiles from the object's own tile.
    /// Calibrated by ThePalmetto for smm-course-viewer (wing rendering pull request): enemies get one
    /// wing on their back, items and blocks two.
    /// </summary>
    private static class WingLayouts
    {
        private sealed record Rule(int[] Types, int? SubType, double Scale, double LeftX, double RightX, double Y);

        private static readonly HashSet<int> OneWing = [1, 3, 15, 25, 28, 39, 40, 45, 46, 52, 56, 58, 61, 62];
        private static readonly HashSet<int> TwoWings = [0, 2, 4, 5, 6, 8, 10, 11, 12, 18, 19, 20, 21, 22, 23, 29, 30, 33, 34, 35, 44, 48, 57, 60, 63];

        private static Rule One(int[] types, double scale, double rightX, double y, int? subType = null) => new(types, subType, scale, 0, rightX, y);
        private static Rule Two(int[] types, double scale, double leftX, double rightX, double y, int? subType = null) => new(types, subType, scale, leftX, rightX, y);

        private static readonly Rule[] NormalOne =
        [
            One([25, 28, 40], 1, 0.5, 0.2), One([45], 1, 0.7, 0.1, 0), One([1], 1, 0.5, 0.8),
            One([15, 39, 58, 61], 1, 0.7, 0.5), One([45], 1, 0.7, 0.5, 1), One([52, 56], 1, 0.7, 0.3),
            One([46], 1, 0.6, 0.8), One([3], 1, 0.8, 0.55), One([62], 1, 0.1, 1.1, 0), One([62], 1, 1.3, 0.7, 1)
        ];

        private static readonly Rule[] NormalTwo =
        [
            Two([4, 5, 6, 8, 10, 18, 19, 20, 21, 22, 23, 29, 33, 34, 35, 44, 60], 1, -1, 1, 0.2),
            Two([2], 1, -0.9, 0.9, 0.1), Two([12], 1, -1.7, 0.7, 0.7), Two([30], 1, -0.8, 0.8, -0.3),
            Two([0], 1, -0.9, 0.9, 0.3), Two([11], 1, -3, 2, 0.3), Two([57], 1, -0.9, 0.9, 0), Two([48], 1, -0.9, 0.9, 0.7)
        ];

        private static readonly Rule[] EnlargedOne =
        [
            One([25, 28, 40], 2, 0, 0.1), One([15, 56], 2, 0.1, 0.5), One([52], 2, 0.6, 0.7, 0), One([52], 2, 0.4, 0.3, 1),
            One([61], 2, 0.6, 0.7), One([39], 2, 0.6, 1), One([58], 2, 0.7, 0.6), One([45], 2, 0.5, 0.3, 0),
            One([45], 2, 0.2, 0.8, 1), One([1], 2, 0, 1.5), One([46], 2, 0.2, 1.5), One([62], 2, 1.4, 1.3, 1),
            One([62], 2, 0.2, 2.2, 0), One([3], 1, 0.5, 0.7)
        ];

        private static readonly Rule[] EnlargedTwo =
        [
            Two([0], 2, -2.9, 0.9, 0.5), Two([48], 2, -2.6, 0.6, 1.3), Two([60], 2, -2.6, 0.6, 0.4),
            Two([57], 2, -2.8, 0.8, 0), Two([2], 2, -2.9, 0.9, 0.2), Two([12], 2, -3.5, 1.5, 1.4)
        ];

        private static readonly Dictionary<string, Rule[]> StyleRules = new()
        {
            ["M1/enlarged/1"] = [One([62], 2, 0.2, 2.5, 0), One([3], 1, 0.5, 1), One([39], 2, 0.7, 1.3), One([56], 2, 0, 0.9)],
            ["M1/enlarged/2"] = [Two([12], 2, -3.5, 1.5, 1.8)],
            ["MW/normal/1"] = [One([62], 1, 0.2, 1.6, 0), One([62], 1, 1.5, 0.7, 1)],
            ["MW/normal/2"] = [Two([45], 1, -0.9, 0.9, 0.2), Two([48], 1, -0.8, 0.8, 1)],
            ["MW/enlarged/1"] = [One([62], 2, 0.2, 3, 0), One([62], 2, 1.7, 1.5, 1), One([52], 2, 0.6, 0.7, 1), One([46], 2, 0.5, 1.4)],
            ["MW/enlarged/2"] = [Two([60], 2, -3.0, 1, 0.5), Two([48], 2, -2.6, 0.6, 2), Two([45], 2, -2.8, 0.8, 0.5)],
            ["WU/normal/1"] =
            [
                One([62], 1.5, 0.1, 1.3, 0), One([52], 1, 0.6, 0.2), One([61, 15], 1, 0.6, 0.1), One([46], 1, 0.8, 0.4),
                One([58], 1, 0.6, 0.2), One([0], 1, 0.6, 0.2), One([1], 1, 0.7, 0.4), One([25, 28, 40], 1, 0.4, 0)
            ],
            ["WU/normal/2"] =
            [
                Two([4, 5, 6, 10, 18, 19, 20, 21, 22, 23, 29, 33, 34, 35, 44, 60], 1, -0.9, 0.9, -0.1), Two([8], 1, -0.9, 0.9, 0.1),
                Two([2], 1, -0.9, 0.9, 0.1), Two([48], 1, -0.8, 0.6, 0.7, 1), Two([48], 1, -0.7, 0.7, 0.7, 0)
            ],
            ["WU/enlarged/1"] =
            [
                One([62], 3, 0.2, 2.8, 0), One([62], 2, 1.6, 1.3, 1), One([61], 2.5, 0.5, 0.2), One([15], 2.2, 0, -0.1),
                One([46], 2.2, 0.4, 0.7), One([58], 2, 0.4, 0.3), One([0], 2.2, 0.2, 0.2), One([56], 2.5, -0.2, -0.2),
                One([52], 1.5, 0.3, 0.3)
            ],
            ["WU/enlarged/2"] =
            [
                Two([12], 2, -3.2, 1.2, 1), Two([45], 2, -2.4, 0.4, -0.1), Two([2], 2, -2.6, 0.6, -0.3),
                Two([57], 2, -2.5, 0.5, -0.5), Two([48], 2, -2.5, 0.2, 1.5, 1), Two([48], 2, -2.3, 0.3, 1.5, 0)
            ]
        };

        public static (int Count, double Scale, double LeftX, double RightX, double Y)? Get(string mode, CourseObjectPreview obj)
        {
            var count = mode is "MW" or "WU" && obj.Type == 45 ? 2
                : mode == "WU" && obj.Type == 0 ? 1
                : OneWing.Contains(obj.Type) ? 1
                : TwoWings.Contains(obj.Type) ? 2
                : 0;
            if (count == 0)
            {
                return null;
            }

            // Hammer Bro's big variant is marked by its width.
            var enlarged = obj.Size > 1 || (obj.Type == 3 && obj.Width > 1);
            var key = $"{mode}/{(enlarged ? "enlarged" : "normal")}/{count}";
            var rules = enlarged ? (count == 1 ? EnlargedOne : EnlargedTwo) : (count == 1 ? NormalOne : NormalTwo);
            var rule = (StyleRules.TryGetValue(key, out var styleRules) ? styleRules.FirstOrDefault(Matches) : null)
                       ?? rules.FirstOrDefault(Matches);
            if (rule != null)
            {
                return (count, rule.Scale, rule.LeftX, rule.RightX, rule.Y);
            }

            return enlarged
                ? count == 1 ? (1, 2, 0, 0.6, 0.7) : (2, 2, -3.5, 1.5, 1.4)
                : count == 1 ? (1, 1, 0, 1.3, 0.7) : (2, 1, -0.9, 0.9, 0);

            bool Matches(Rule r) => r.Types.Contains(obj.Type) && (r.SubType == null || r.SubType == obj.SubType);
        }
    }

    private static void DrawWingCell(DrawingContext context, Bitmap bitmap, int sourceSize, SpriteCell cell, Rect dest)
    {
        var source = new Rect(cell.SourceX * sourceSize, cell.SourceY * sourceSize, sourceSize, sourceSize);
        context.DrawImage(bitmap, source, dest);
    }

    private static bool ShouldFlipHorizontally(CourseObjectPreview obj)
    {
        return obj.Transform == 1 || obj.ChildTransform == 1;
    }

    /// <summary>Flag bit 10 marks objects riding a track (their link id is the track's).</summary>
    private static bool IsOnTrack(CourseObjectPreview obj) => ((obj.Flags >> 10) & 1) == 1;

    private static bool IsHiddenQuestionBlock(CourseObjectPreview obj)
    {
        return obj.Type == 29;
    }

    /// <summary>
    /// Pixel offset that moves an object riding a curved track from its stored tile to the middle
    /// of the track's arc (the course file keeps the tile the object was placed on).
    /// </summary>
    private static Vector GetCurvedTrackOffset(CourseObjectPreview obj, IReadOnlyDictionary<int, CourseObjectPreview> curvedTracks,
        double courseHeight)
    {
        if (obj.Type == 59 || !IsOnTrack(obj) || !curvedTracks.TryGetValue(obj.LinkId, out var track))
        {
            return default;
        }

        var (arcCenter, startAngle, endAngle) = GetTrackArc(track, courseHeight);
        var middle = (startAngle + endAngle) / 2;
        var target = arcCenter + new Vector(Math.Cos(middle) * 2 * Tile, Math.Sin(middle) * 2 * Tile);
        var current = new Point((obj.X + obj.Width / 2.0) * Tile, courseHeight - ((obj.Y + obj.Height / 2.0) * Tile));
        return target - current;
    }

    /// <summary>Centre (in pixels) and angles of a curved track's quarter circle, radius two tiles.</summary>
    private static (Point Center, double Start, double End) GetTrackArc(CourseObjectPreview track, double courseHeight)
    {
        var center = new Point((track.RawX / 160.0 + 1) * Tile, courseHeight - ((track.RawY / 160.0 + 1) * Tile));
        return ((track.Flags >> 22) & 7) switch
        {
            4 => (center + new Vector(Tile, -Tile), Math.PI / 2, Math.PI),
            5 => (center + new Vector(-Tile, Tile), -Math.PI / 2, 0.0),
            6 => (center + new Vector(Tile, Tile), Math.PI, Math.PI * 1.5),
            _ => (center + new Vector(-Tile, -Tile), 0.0, Math.PI / 2)
        };
    }

    private static void DrawTracks(DrawingContext context, IReadOnlyList<CourseObjectPreview> tracks, double courseHeight)
    {
        if (tracks.Count == 0)
        {
            return;
        }

        var railSprite = SpriteAssets.GetFormatBitmap("59.png");
        foreach (var track in tracks)
        {
            DrawTrack(context, track, railSprite, courseHeight);
        }
    }

    // Track geometry: bits 22-24 of the flags select one of eight shapes
    // (0 horizontal, 1 vertical, 2/3 diagonals, 4-7 quarter circles), all
    // spanning two tiles around the stored position. The extended data
    // holds the two endpoint codes: 0x70-0x77 closed, 0x80-0x87 open.
    private static void DrawTrack(DrawingContext context, CourseObjectPreview track, Bitmap? railSprite, double courseHeight)
    {
        var shape = (int)((track.Flags >> 22) & 7);
        var endpointA = (track.ExtendedData >> 16) & 0xFFFF;
        var endpointB = track.ExtendedData & 0xFFFF;
        var endpointAClosed = endpointA is >= 0x70 and <= 0x77;
        var endpointBClosed = endpointB is >= 0x70 and <= 0x77;

        // Tracks keep fractional tile coordinates; the stored position is one
        // tile left of and below the track's center.
        var center = new Point((track.RawX / 160.0 + 1) * Tile, courseHeight - ((track.RawY / 160.0 + 1) * Tile));

        if (shape <= 3)
        {
            var (offsetA, offsetB) = shape switch
            {
                0 => (new Vector(-Tile, 0), new Vector(Tile, 0)),
                1 => (new Vector(0, -Tile), new Vector(0, Tile)),
                2 => (new Vector(-Tile, -Tile), new Vector(Tile, Tile)),
                _ => (new Vector(-Tile, Tile), new Vector(Tile, -Tile))
            };
            var first = center + offsetA;
            var second = center + offsetB;
            DrawRailSegment(context, railSprite, first, second);

            // Vertical tracks store their endpoints in reverse order.
            var positionA = shape == 1 ? second : first;
            var positionB = shape == 1 ? first : second;
            if (endpointAClosed)
            {
                DrawRailEndCap(context, railSprite, positionA);
            }

            if (endpointBClosed)
            {
                DrawRailEndCap(context, railSprite, positionB);
            }

            return;
        }

        var radius = 2 * Tile;
        var (arcCenter, startAngle, endAngle) = GetTrackArc(track, courseHeight);

        const int segmentCount = 32;
        var angleStep = (endAngle - startAngle) / segmentCount;
        for (var i = 0; i < segmentCount; i++)
        {
            var a1 = startAngle + (i * angleStep);
            var a2 = a1 + angleStep;
            DrawRailSegment(
                context,
                railSprite,
                arcCenter + new Vector(Math.Cos(a1) * radius, Math.Sin(a1) * radius),
                arcCenter + new Vector(Math.Cos(a2) * radius, Math.Sin(a2) * radius));
        }

        var arcStart = arcCenter + new Vector(Math.Cos(startAngle) * radius, Math.Sin(startAngle) * radius);
        var arcEnd = arcCenter + new Vector(Math.Cos(endAngle) * radius, Math.Sin(endAngle) * radius);

        // For curves the closed flag of endpoint B belongs to the first
        // physical position of the shape and endpoint A to the second.
        var startIsFirst = shape is 4 or 7;
        var first2 = startIsFirst ? arcStart : arcEnd;
        var second2 = startIsFirst ? arcEnd : arcStart;
        if (endpointBClosed)
        {
            DrawRailEndCap(context, railSprite, first2);
        }

        if (endpointAClosed)
        {
            DrawRailEndCap(context, railSprite, second2);
        }
    }

    private static void DrawRailSegment(DrawingContext context, Bitmap? railSprite, Point start, Point end)
    {
        var vector = end - start;
        var length = Math.Sqrt((vector.X * vector.X) + (vector.Y * vector.Y));
        if (length <= 0)
        {
            return;
        }

        var angle = Math.Atan2(vector.Y, vector.X);
        var scale = Tile / 16.0;
        using (context.PushTransform(Matrix.CreateRotation(angle) * Matrix.CreateTranslation(start.X, start.Y)))
        {
            if (railSprite == null)
            {
                context.DrawLine(new Pen(Brushes.Black, 4 * scale), new Point(0, 0), new Point(length, 0));
                return;
            }

            // The rail sprite holds a repeatable 12x4 px rail section at (3, 6).
            const double sourceX = 3;
            const double sourceY = 6;
            const double sourceWidth = 12;
            const double sourceHeight = 4;
            var segmentLength = sourceWidth * scale;
            var railHeight = sourceHeight * scale;
            for (var offset = 0.0; offset < length; offset += segmentLength)
            {
                var drawWidth = Math.Min(segmentLength, length - offset);
                context.DrawImage(
                    railSprite,
                    new Rect(sourceX, sourceY, sourceWidth * (drawWidth / segmentLength), sourceHeight),
                    new Rect(offset, -railHeight / 2, drawWidth, railHeight));
            }
        }
    }

    private static void DrawRailEndCap(DrawingContext context, Bitmap? railSprite, Point position)
    {
        // Closed endpoint: upright 9x9 px square at (20, 4) in the rail sprite.
        var size = 9 * (Tile / 16.0);
        var dest = new Rect(position.X - (size / 2), position.Y - (size / 2), size, size);
        if (railSprite == null)
        {
            context.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 1), dest);
            return;
        }

        context.DrawImage(railSprite, new Rect(20, 4, 9, 9), dest);
    }

    private readonly record struct TileRect(int X, int Y, int Width, int Height);

    private readonly record struct CourseRect(double X, double Y, double Width, double Height);

    private enum PipeDrawLayer
    {
        All,
        Body,
        Outlet,
        // Ground (type 7): the plants and fences on top are drawn behind everything else.
        GroundBase,
        GroundDecoration
    }

    private enum DrawLayer
    {
        AirSign,
        StartSign,
        Terrain,
        Object
    }

    private static DrawLayer GetDrawLayer(CourseObjectPreview obj) => obj switch
    {
        { Type: 66, SubType: 0 } => DrawLayer.AirSign,
        { Type: 38 } => DrawLayer.StartSign,
        { Type: 59 } => DrawLayer.Object, // tracks are drawn on their own between terrain and objects
        { IsBlock: true } when !IsOnTrack(obj) => DrawLayer.Terrain, // blocks riding a track go in front of it
        _ => DrawLayer.Object
    };

    private readonly record struct TileHit(bool RawBounds, bool RenderedSprite)
    {
        public bool Hit => RawBounds || RenderedSprite;
    }

    private readonly record struct DebugObjectHit(int Index, CourseObjectPreview Object, TileHit Hit);

    private readonly record struct DebugTileSelection(int X, int Y, Point Position);

    private sealed class DebugHitCache
    {
        private readonly Dictionary<(int X, int Y), List<DebugObjectHit>> _hits;

        private DebugHitCache(Dictionary<(int X, int Y), List<DebugObjectHit>> hits)
        {
            _hits = hits;
        }

        public static DebugHitCache Build(CoursePreview course)
        {
            var hits = new Dictionary<(int X, int Y), List<DebugObjectHit>>();
            for (var i = 0; i < course.Objects.Count; i++)
            {
                var obj = course.Objects[i];
                AddTileRectHits(hits, course, i, obj, GetRawBounds(obj), rawBounds: true);

                if (!ShouldDrawObject(course, obj))
                {
                    continue;
                }

                foreach (var rect in GetRenderedTileRects(obj))
                {
                    AddTileRectHits(hits, course, i, obj, rect, rawBounds: false);
                }

                if (TryCreatePipeChild(obj, out var pipeChild) && SpriteMap.GetCells(pipeChild).Any())
                {
                    AddTileRectHits(hits, course, course.Objects.Count + i, pipeChild, GetPipeBounds(obj), rawBounds: false);
                }
            }

            return new DebugHitCache(hits);
        }

        public IReadOnlyList<DebugObjectHit> GetHits(int tileX, int tileY)
        {
            return _hits.TryGetValue((tileX, tileY), out var hits) ? hits : [];
        }

        private static void AddTileRectHits(
            Dictionary<(int X, int Y), List<DebugObjectHit>> hits,
            CoursePreview course,
            int index,
            CourseObjectPreview obj,
            TileRect rect,
            bool rawBounds)
        {
            var startX = Math.Max(0, rect.X);
            var endX = Math.Min(course.WidthBlocks, rect.X + rect.Width);
            var startY = Math.Max(0, rect.Y);
            var endY = Math.Min(course.HeightBlocks, rect.Y + rect.Height);
            for (var x = startX; x < endX; x++)
            {
                for (var y = startY; y < endY; y++)
                {
                    AddTileHit(hits, (x, y), index, obj, rawBounds);
                }
            }
        }

        private static void AddTileHit(
            Dictionary<(int X, int Y), List<DebugObjectHit>> hits,
            (int X, int Y) tile,
            int index,
            CourseObjectPreview obj,
            bool rawBounds)
        {
            if (!hits.TryGetValue(tile, out var tileHits))
            {
                tileHits = [];
                hits[tile] = tileHits;
            }

            for (var i = 0; i < tileHits.Count; i++)
            {
                var hit = tileHits[i];
                if (hit.Index != index)
                {
                    continue;
                }

                tileHits[i] = hit with
                {
                    Hit = new TileHit(
                        hit.Hit.RawBounds || rawBounds,
                        hit.Hit.RenderedSprite || !rawBounds)
                };
                return;
            }

            tileHits.Add(new DebugObjectHit(index, obj, new TileHit(rawBounds, !rawBounds)));
        }
    }

    private static void DrawFormatSprite(DrawingContext context, CoursePreview course, CourseObjectPreview obj, double courseHeight, Bitmap bitmap)
    {
        var widthBlocks = Math.Max(1, obj.Width);
        var heightBlocks = Math.Max(1, obj.Height);
        if (!obj.IsBlock)
        {
            widthBlocks = Math.Max(widthBlocks, obj.Size);
            heightBlocks = Math.Max(heightBlocks, obj.Size == 2 ? 2 : 1);
        }

        var maxWidth = widthBlocks * Tile;
        var maxHeight = Math.Max(heightBlocks * Tile, Tile);
        var aspect = bitmap.Size.Width <= 0 || bitmap.Size.Height <= 0 ? 1 : bitmap.Size.Width / bitmap.Size.Height;
        var drawHeight = maxHeight;
        var drawWidth = drawHeight * aspect;
        if (drawWidth > maxWidth * 1.8)
        {
            drawWidth = maxWidth * 1.8;
            drawHeight = drawWidth / aspect;
        }

        var x = obj.X * Tile + ((maxWidth - drawWidth) / 2);
        var y = courseHeight - ((obj.Y + heightBlocks) * Tile) + (maxHeight - drawHeight);
        var dest = new Rect(x, y, drawWidth, drawHeight);
        if (dest.Right < 0 || dest.Left > course.WidthBlocks * Tile || dest.Bottom < 0 || dest.Top > courseHeight)
        {
            return;
        }

        context.DrawImage(bitmap, new Rect(0, 0, bitmap.Size.Width, bitmap.Size.Height), dest);
    }

    private static void DrawFallback(DrawingContext context, CourseObjectPreview obj, double courseHeight)
    {
        var objectWidth = Math.Max(1, obj.Width) * Tile;
        var objectHeight = Math.Max(1, obj.Height) * Tile;
        var x = obj.X * Tile;
        var y = courseHeight - ((obj.Y + Math.Max(1, obj.Height)) * Tile);
        if (double.IsNaN(y) || y < -objectHeight || y > courseHeight + objectHeight)
        {
            return;
        }

        var rect = new Rect(x, y, objectWidth, objectHeight);
        context.FillRectangle(new SolidColorBrush(Color.Parse(obj.IsBlock ? "#E8B354" : "#D95763")), rect);
        context.DrawRectangle(new Pen(new SolidColorBrush(Color.Parse("#2C1600")), 1), rect);

        var label = obj.Type.ToString();
        var text = new FormattedText(
            label,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            9,
            Brushes.White);
        context.DrawText(text, new Point(x + 3, y + 2));
    }

    private static void DrawCenteredText(DrawingContext context, string value, Size size)
    {
        var text = new FormattedText(
            value,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            14,
            Brushes.Gray);
        context.DrawText(text, new Point((size.Width - text.Width) / 2, (size.Height - text.Height) / 2));
    }

    private static class SpriteAssets
    {
        private static readonly Dictionary<string, Bitmap?> Cache = [];
        private static readonly HashSet<int> SheetOnlyBlocks = [7, 9, 14, 16, 17, 26, 37, 49, 53, 59, 64];

        public static Bitmap? GetSheet(CoursePreview course, bool block)
        {
            var mode = NormalizeMode(course.Mode);
            var path = block
                ? $"{AssetRoot}/titleset/{mode}-{course.ThemeName}.png"
                : $"{AssetRoot}/monster/{mode}.png";

            if (Cache.TryGetValue(path, out var bitmap))
            {
                return bitmap;
            }

            try
            {
                bitmap = new Bitmap(AssetLoader.Open(new Uri(path)));
                Cache[path] = bitmap;
                return bitmap;
            }
            catch
            {
                Cache[path] = null;
                return null;
            }
        }

        /// <summary>
        /// Single sprites the sheets lack (Stiletto, shellmets, angry Wiggler body, card symbols...),
        /// from custom/ (made by ThePalmetto for smm-course-viewer). Path is relative to custom/.
        /// </summary>
        public static Bitmap? GetCustom(string relativePath)
        {
            var path = $"{AssetRoot}/custom/{relativePath}";
            if (Cache.TryGetValue(path, out var cached))
            {
                return cached;
            }

            Bitmap? bitmap;
            try
            {
                using var stream = AssetLoader.Open(new Uri(path));
                bitmap = new Bitmap(stream);
            }
            catch
            {
                bitmap = null;
            }

            Cache[path] = bitmap;
            return bitmap;
        }

        /// <summary>Folder of the custom sprites for a course style.</summary>
        public static string CustomFolder(string mode) => NormalizeMode(mode) switch
        {
            "M1" => "smb1",
            "M3" => "smb3",
            "MW" => "smw",
            _ => "nsmbu"
        };

        public static int GetSourceTileSize(string mode, bool block)
        {
            var normalized = NormalizeMode(mode);
            if (normalized == "WU")
            {
                return block ? 64 : 128;
            }

            return 16;
        }

        public static string NormalizeMode(string mode)
        {
            return mode is "M1" or "M3" or "MW" or "WU" ? mode : "M1";
        }

        public static bool TryGetFormatSprite(CourseObjectPreview obj, out Bitmap bitmap)
        {
            bitmap = null!;
            if (obj.IsBlock && SheetOnlyBlocks.Contains(obj.Type))
            {
                return false;
            }

            foreach (var fileName in GetFormatCandidates(obj))
            {
                var path = $"{AssetRoot}/format/{fileName}";
                var loaded = LoadBitmap(path);
                if (loaded == null)
                {
                    continue;
                }

                bitmap = loaded;
                return true;
            }

            return false;
        }

        public static Bitmap? GetBackground(CoursePreview course)
        {
            return LoadBitmap($"{AssetRoot}/background/{NormalizeMode(course.Mode)}-{course.ThemeName}.png");
        }

        public static Bitmap? GetFormatBitmap(string fileName)
        {
            return LoadBitmap($"{AssetRoot}/format/{fileName}");
        }

        private static Bitmap? LoadBitmap(string path)
        {
            if (Cache.TryGetValue(path, out var bitmap))
            {
                return bitmap;
            }

            try
            {
                bitmap = new Bitmap(AssetLoader.Open(new Uri(path)));
                Cache[path] = bitmap;
                return bitmap;
            }
            catch
            {
                Cache[path] = null;
                return null;
            }
        }

        private static IEnumerable<string> GetFormatCandidates(CourseObjectPreview obj)
        {
            var subtype = obj.SubType;
            if (obj.Type == 3 && obj.Width > 1)
            {
                yield return "3-1.png";
            }

            if (obj.Type == 12 && subtype == 1)
            {
                yield return "12-1.png";
            }

            if (obj.Type == 13 && subtype == 1)
            {
                yield return "13-1.png";
            }

            if (obj.Type == 23 && ((obj.Flags >> 2) & 1) == 1)
            {
                yield return "23b.png";
            }

            if (obj.Type == 41 && ((obj.Flags & 256) >> 8) == 1)
            {
                yield return "41-x.png";
            }

            if (obj.Type == 55)
            {
                var doorType = (obj.Flags >> 18) & 3;
                yield return $"55-{doorType}.png";
            }

            yield return $"{obj.Type}-{subtype}.png";
            yield return $"{obj.Type}.png";
        }
    }

    private readonly record struct SpriteCell(
        double X,
        double Y,
        int SourceX,
        int SourceY,
        double Opacity = 1,
        string? Custom = null);

    private static class SpriteMap
    {
        private static readonly Dictionary<int, SpriteCell> BlockSingles = new()
        {
            [4] = new(0, 0, 1, 0),
            [5] = new(0, 0, 2, 0),
            [6] = new(0, 0, 6, 0),
            [21] = new(0, 0, 0, 4),
            [22] = new(0, 0, 6, 6),
            [29] = new(0, 0, 3, 0),
            [43] = new(0, 0, 2, 4),
            [59] = new(0, 0, 0, 8),
            [63] = new(0, 0, 8, 7)
        };

        public static IEnumerable<SpriteCell> GetCells(CourseObjectPreview obj)
        {
            return obj.IsBlock ? GetBlockCells(obj) : GetMonsterCells(obj);
        }

        private static IEnumerable<SpriteCell> GetBlockCells(CourseObjectPreview obj)
        {
            if (BlockSingles.TryGetValue(obj.Type, out var single))
            {
                yield return single;
                yield break;
            }

            switch (obj.Type)
            {
                case 7:
                    var offset = (int)Math.Clamp(obj.ExtendedData, 0, GroundStateCount - 1);
                    yield return new SpriteCell(0, 0, (8 + offset) % 16, 11 + ((8 + offset) / 16));
                    foreach (var cell in GroundDecorationCells(obj))
                    {
                        yield return cell;
                    }
                    break;
                case 8:
                    yield return ((obj.Flags & 4) >> 2) == 1 ? new SpriteCell(0, 0, 0, 16) : new SpriteCell(0, 0, 7, 0);
                    break;
                case 9:
                    foreach (var cell in PipeCells(obj))
                    {
                        yield return cell;
                    }
                    break;
                case 14:
                    foreach (var cell in MushroomTerrainCells(obj))
                    {
                        yield return cell;
                    }
                    break;
                case 16:
                    foreach (var cell in BoxTerrainCells(obj))
                    {
                        yield return cell;
                    }
                    break;
                case 17:
                    foreach (var cell in Extend3x4(0, 0, Math.Max(1, obj.Width), 2, new Dictionary<int, SpriteSource>
                             {
                                 [0] = new(0, 3), [1] = new(1, 3), [2] = new(2, 3),
                                 [9] = new(0, 2), [10] = new(1, 2), [11] = new(2, 2)
                             }))
                    {
                        yield return cell;
                    }
                    break;
                case 23:
                    yield return ((obj.Flags >> 2) & 1) == 1 ? new SpriteCell(0, 0, 6, 5) : new SpriteCell(0, 0, 4, 0);
                    break;
                case 26:
                    var (goalWidth, goalHeight) = GetBaseTerrainSize(obj);
                    foreach (var cell in Extend3x4(0, 0, goalWidth, goalHeight, new Dictionary<int, SpriteSource>
                             {
                                 [0] = new(11, 8), [1] = new(12, 8), [2] = new(12, 8),
                                 [3] = new(11, 8), [4] = new(12, 8), [5] = new(12, 8),
                                 [6] = new(11, 8), [7] = new(12, 8), [8] = new(12, 8),
                                 [9] = new(11, 7), [10] = new(12, 7), [11] = new(12, 7)
                             }))
                    {
                        yield return cell;
                    }
                    break;
                case 37:
                    var (startWidth, startHeight) = GetBaseTerrainSize(obj);
                    foreach (var cell in Extend3x4(0, 0, startWidth, startHeight, new Dictionary<int, SpriteSource>
                             {
                                 [0] = new(9, 8), [1] = new(9, 8), [2] = new(10, 8),
                                 [3] = new(9, 8), [4] = new(9, 8), [5] = new(10, 8),
                                 [6] = new(9, 8), [7] = new(9, 8), [8] = new(10, 8),
                                 [9] = new(9, 7), [10] = new(9, 7), [11] = new(10, 7)
                             }))
                    {
                        yield return cell;
                    }
                    break;
                case 49:
                    foreach (var cell in RowCells(Math.Max(1, obj.Width), 0, 15, 15))
                    {
                        yield return cell;
                    }
                    break;
                case 53:
                    foreach (var cell in Extend3x4(0, 0, Math.Max(1, obj.Width), 1, new Dictionary<int, SpriteSource>
                             {
                                 [0] = new(8, 0), [1] = new(9, 0), [2] = new(10, 0),
                                 [9] = new(8, 0), [10] = new(9, 0), [11] = new(10, 0)
                             }))
                    {
                        yield return cell;
                    }
                    break;
                case 64:
                    for (var y = 0; y < Math.Max(1, obj.Height); y++)
                    {
                        yield return new SpriteCell(0, y, y == 0 ? 13 : y == obj.Height - 1 ? 15 : 14, 7);
                    }
                    break;
            }
        }

        private static (int Width, int Height) GetBaseTerrainSize(CourseObjectPreview obj)
        {
            var width = Math.Max(1, Math.Abs(obj.Width));
            var height = Math.Max(1, Math.Abs(obj.Height));
            return (Math.Max(1, width - 3), height);
        }

        private static IEnumerable<SpriteCell> PipeCells(CourseObjectPreview obj)
        {
            var direction = (obj.Flags & 0x60) / 0x20;
            var height = Math.Max(1, obj.Height);
            if (direction == 0)
            {
                foreach (var cell in Extend3x4(0, -1, height, 2, new Dictionary<int, SpriteSource>
                         {
                             [0] = new(12, 1), [1] = new(12, 1), [2] = new(13, 1),
                             [9] = new(12, 0), [10] = new(12, 0), [11] = new(13, 0)
                         }))
                    yield return cell;
            }
            else if (direction == 1)
            {
                foreach (var cell in Extend3x4(-(height - 1), 0, height, 2, new Dictionary<int, SpriteSource>
                         {
                             [0] = new(11, 1), [1] = new(12, 1), [2] = new(12, 1),
                             [9] = new(11, 0), [10] = new(12, 0), [11] = new(12, 0)
                         }))
                    yield return cell;
            }
            else if (direction == 2)
            {
                foreach (var cell in Extend3x4(0, 0, 2, height, new Dictionary<int, SpriteSource>
                         {
                             [0] = new(14, 1), [2] = new(15, 1),
                             [3] = new(14, 1), [5] = new(15, 1),
                             [6] = new(14, 1), [8] = new(15, 1),
                             [9] = new(14, 0), [11] = new(15, 0)
                         }))
                    yield return cell;
            }
            else
            {
                foreach (var cell in Extend3x4(-1, -(height - 1), 2, height, new Dictionary<int, SpriteSource>
                         {
                             [0] = new(14, 2), [2] = new(15, 2),
                             [3] = new(14, 1), [5] = new(15, 1),
                             [6] = new(14, 1), [8] = new(15, 1),
                             [9] = new(14, 1), [11] = new(15, 1)
                         }))
                    yield return cell;
            }
        }

        private static IEnumerable<SpriteCell> GroundDecorationCells(CourseObjectPreview obj)
        {
            return obj.ChildType switch
            {
                1 => Cells(new SpriteCell(0, 2, 1, 1), new SpriteCell(0, 1, 2, 1)),
                2 => Cells(new SpriteCell(0, 3, 3, 1), new SpriteCell(0, 2, 4, 1), new SpriteCell(0, 1, 5, 1)),
                3 => Cells(new SpriteCell(0, 1, 13, 8), new SpriteCell(1, 1, 14, 8), new SpriteCell(2, 1, 15, 8)),
                0 => Cells(new SpriteCell(0, 1, 0, 1)),
                _ => []
            };
        }

        private static IEnumerable<SpriteCell> MushroomTerrainCells(CourseObjectPreview obj)
        {
            var width = Math.Max(1, obj.Width);
            var height = Math.Max(1, obj.Height);
            var color = (int)((obj.Flags >> 18) & 3);
            var headY = color == 1 ? 3 : color == 2 ? 4 : 2;
            var cells = Extend3x4(0, height - 1, width, 1, new Dictionary<int, SpriteSource>
            {
                [9] = new(3, headY), [10] = new(4, headY), [11] = new(5, headY)
            }).ToList();

            if (width % 2 == 0)
            {
                for (var y = 0; y < height - 1; y++)
                {
                    var x = (width / 2) - 1;
                    cells.Add(new SpriteCell(x, y, 6, y == 0 ? 2 : 1));
                    cells.Add(new SpriteCell(x + 1, y, 7, y == 0 ? 2 : 1));
                }
            }
            else
            {
                for (var y = 0; y < height - 1; y++)
                {
                    var x = (width - 1) / 2;
                    cells.Add(new SpriteCell(x, y, 6, y == 0 ? 4 : 3));
                }
            }

            return cells;
        }

        private static IEnumerable<SpriteCell> BoxTerrainCells(CourseObjectPreview obj)
        {
            var type = (int)((obj.Flags >> 18) & 3);
            var left = type switch
            {
                1 => 10,
                2 => 13,
                _ => 7
            };

            return Extend3x4(0, 0, Math.Max(1, obj.Width), Math.Max(1, obj.Height), new Dictionary<int, SpriteSource>
            {
                [0] = new(left, 6), [1] = new(left + 1, 6), [2] = new(left + 2, 6),
                [3] = new(left, 5), [4] = new(left + 1, 5), [5] = new(left + 2, 5),
                [6] = new(left, 4), [7] = new(left + 1, 4), [8] = new(left + 2, 4),
                [9] = new(left, 3), [10] = new(left + 1, 3), [11] = new(left + 2, 3)
            });
        }

        private static IEnumerable<SpriteCell> FillCells(CourseObjectPreview obj, int sourceX, int sourceY)
        {
            return FillCells(Math.Max(1, obj.Width), Math.Max(1, obj.Height), sourceX, sourceY);
        }

        private static IEnumerable<SpriteCell> FillCells(int width, int height, int sourceX, int sourceY)
        {
            for (var x = 0; x < width; x++)
            {
                for (var y = 0; y < height; y++)
                {
                    yield return new SpriteCell(x, y, sourceX + Math.Min(x, 2), sourceY + Math.Min(y, 2));
                }
            }
        }

        private static IEnumerable<SpriteCell> RowCells(int width, double y, int sourceX, int sourceY)
        {
            for (var x = 0; x < width; x++)
            {
                yield return new SpriteCell(x, y, sourceX, sourceY);
            }
        }

        private readonly record struct SpriteSource(int X, int Y);

        private static IEnumerable<SpriteCell> Extend3x4(int x, int y, int width, int height, Dictionary<int, SpriteSource> templates)
        {
            SpriteSource GetTemplate(int index) => templates.GetValueOrDefault(index, new SpriteSource(0, 0));

            for (var h = 0; h < height; h++)
            {
                for (var w = 0; w < width; w++)
                {
                    var templateIndex =
                        h == height - 1 && w == 0 ? 9 :
                        h == height - 1 && w == width - 1 ? 11 :
                        h == height - 1 ? 10 :
                        h == 0 && w == 0 ? 0 :
                        h == 0 && w == width - 1 ? 2 :
                        h == 0 ? 1 :
                        h % 2 == 1 && w == 0 ? 3 :
                        h % 2 == 1 && w == width - 1 ? 5 :
                        h % 2 == 1 ? 4 :
                        w == 0 ? 6 :
                        w == width - 1 ? 8 :
                        7;
                    var source = GetTemplate(templateIndex);
                    yield return new SpriteCell(w + x, h + y, source.X, source.Y);
                }
            }
        }

        private static IEnumerable<SpriteCell> GetMonsterCells(CourseObjectPreview obj)
        {
            switch (obj.Type)
            {
                case 0: return Cells(Extend(1, 2, 1, 1));
                case 1: return Cells(Extend(1, 2, 2, obj.SubType == 1 ? 3 : 1));
                case 2: return Cells(Extend(1, 2, 3, obj.SubType == 1 ? 3 : 1));
                case 3: return obj.Width > 1 ? Cells(Extend(2, 2, 5, 3)) : Cells(Extend(1, 2, 4, 1));
                case 10: return Cells(new SpriteCell(0, 0, 5, obj.SubType == 1 ? 1 : 0));
                case 11: return Cells(Extend(4, 1, 9, obj.SubType == 1 ? 1 : 0, 1));
                case 12: return obj.SubType == 1 ? Cells(Extend(4, 4, 3, 19, 1)) : Cells(Extend(2, 2, 11, 1));
                case 13: return CannonCells(obj);
                case 15: return Cells(new SpriteCell(0, 0, 13, obj.SubType == 1 ? 1 : 0));
                case 18: return Cells(new SpriteCell(0, 0, obj.SubType == 1 ? 4 : 14, obj.SubType == 1 ? 16 : 0));
                case 19: return Cells(new SpriteCell(0, 0, 14, 1));
                case 20: return Cells(new SpriteCell(0, 0, 15, 6));
                case 24: return Cells(new SpriteCell(0, 0, 13, 2), new SpriteCell(1, 0, 14, 2));
                case 25: return Cells(new SpriteCell(0, 0, 2, 4));
                case 27: return Cells(new SpriteCell(0, 0, 0, 0));
                case 28: return Cells(new SpriteCell(0, 0, 4, 4));
                case 30: return Cells(new SpriteCell(0, 0, 8, 2));
                case 31: return Cells(new SpriteCell(0, 0, 8, 3), new SpriteCell(1, 0, 9, 3), new SpriteCell(-1, 0, 9, 2));
                case 33: return Cells(new SpriteCell(0, 0, 15, 1));
                case 34: return Cells(new SpriteCell(0, 0, 15, 2));
                case 35: return Cells(new SpriteCell(0, 0, 15, 3));
                // Skull raft; on a track (flag bit 10) it is a single skull.
                case 36 when IsOnTrack(obj): return Cells(new SpriteCell(-0.5, 0, obj.SubType == 1 ? 11 : 10, 8));
                case 36: return Cells(new SpriteCell(1, 0, obj.SubType == 1 ? 11 : 10, 8), new SpriteCell(0, 0, obj.SubType == 1 ? 11 : 10, 8), new SpriteCell(-1, 0, obj.SubType == 1 ? 11 : 10, 8), new SpriteCell(-2, 0, obj.SubType == 1 ? 11 : 10, 8));
                case 38: return Cells(new SpriteCell(0, 0, 13, 5)).Concat(Extend(3, 2, 14, 4, 1, 1));
                case 39: return Cells(Extend(1, 2, 0, 6));
                case 40: return Cells(new SpriteCell(0, 0, obj.SubType == 1 ? 6 : 5, 4));
                case 41: return BooCells(obj);
                case 42: return obj.SubType == 1 ? Cells(Extend(2, 2, 5, 19)) : Cells(Extend(2, 2, 2, 6));
                case 44: return Cells(new SpriteCell(0, 0, 15, 5));
                case 45: return Cells(new SpriteCell(0, 0, 3, 5));
                case 46: return Cells(Extend(1, 2, 4, 6));
                case 47: return Cells(new SpriteCell(0, 0, obj.SubType == 1 ? 5 : 5, obj.SubType == 1 ? 6 : 5));
                case 48: return Cells(Extend(1, 2, obj.SubType == 1 ? 7 : 6, 6));
                case 50: return Cells(new SpriteCell(0, 0, 15, 4));
                case 51: return Cells(new SpriteCell(0, 0, 15, 0));
                case 52: return WigglerCells(obj);
                // Burner; the shaken variant starts switched off (no flame).
                // The flame comes first so the burner is drawn over its root.
                case 54: return obj.SubType == 1 ? Cells(new SpriteCell(0, 0, 9, 6)) : Cells(Extend(1, 3, 10, 7, 0, 1)).Concat(Cells(new SpriteCell(0, 0, 9, 6)));
                case 55: return Cells(Extend(1, 2, (((obj.Flags >> 18) & 3) == 1) ? 5 : (((obj.Flags >> 18) & 3) == 2) ? 6 : 11, (((obj.Flags >> 18) & 3) is 1 or 2) ? 17 : 6));
                case 56: return Cells(new SpriteCell(0, 0, 8, obj.SubType == 1 ? 7 : 6));
                case 57: return Cells(new SpriteCell(0, 0, obj.SubType == 1 ? 6 : 7, 7));
                case 58: return obj.SubType == 1 ? Cells(Extend(1, 1, 2, 7)) : Cells(Extend(1, 2, 3, 7));
                case 60: return Cells(new SpriteCell(0, 0, 1, 7));
                case 61: return obj.SubType == 1 ? Cells(new SpriteCell(0.3, 0.3, 12, 6), new SpriteCell(0, 0, 11, 7)) : Cells(new SpriteCell(0, 0, 11, 7));
                case 62: return obj.SubType == 1 ? Cells(Extend(2, 2, 4, 9, 1)) : Cells(Extend(3, 3, 2, 10));
                case 66: return obj.SubType == 1 ? Cells(Extend(2, 2, 9, 19)) : Cells(Extend(2, 2, 14, 7));
                case 67: return Cells(Extend(2, 2, 6, 9));
                case 68: return obj.SubType == 1 ? Cells(Extend(3, 3, 12, 19, 1)) : Cells(Extend(3, 3, 9, 10, 1));
                case 69: return Cells(new SpriteCell(0, 0, 14, 5));
                default: return [];
            }
        }

        /// <summary>
        /// Wiggler: head plus four body segments trailing behind it (to the right, or left when it faces right).
        /// The normal one has a flower on its head (in the tile above the head sprite), the angry one is red.
        /// </summary>
        private static IEnumerable<SpriteCell> WigglerCells(CourseObjectPreview obj)
        {
            // Segment offsets from ThePalmetto's smm-course-viewer Wiggler fix; AdjustCell swaps in the
            // angry body sprite and shifts NSMBU Wigglers (whose head already carries the flower).
            var angry = obj.SubType == 1;
            var behind = ShouldFlipHorizontally(obj) ? -1 : 1;
            foreach (var (x, y) in new[] { (0.35, 0.20), (0.33, 0.10), (0.17, 0.05) })
            {
                yield return new SpriteCell(behind * x, y, 9, 4);
            }

            yield return new SpriteCell(0, 0.10, angry ? 9 : 8, 5);
            if (!angry)
            {
                yield return new SpriteCell(0, 1, 8, 4);
            }
        }

        private static IEnumerable<SpriteCell> CannonCells(CourseObjectPreview obj)
        {
            var height = Math.Max(1, obj.Height);
            for (var y = 0; y < height; y++)
            {
                var pos = y == height - 2 ? 1 : y == height - 1 ? 0 : 2;
                yield return obj.SubType == 1
                    ? new SpriteCell(0, y, 11, 2 + pos)
                    : new SpriteCell(0, y, 12, pos);
            }
        }

        private static IEnumerable<SpriteCell> BooCells(CourseObjectPreview obj)
        {
            if (obj.SubType == 1)
            {
                yield return new SpriteCell(-2, -2, 7, 4, 0.3);
                yield return new SpriteCell(-3, 0, 7, 4, 0.3);
                yield return new SpriteCell(-2, 2, 7, 4, 0.3);
                yield return new SpriteCell(0, 3, 7, 4, 0.3);
                yield return new SpriteCell(2, 2, 7, 4, 0.3);
                yield return new SpriteCell(3, 0, 7, 4, 0.3);
                yield return new SpriteCell(2, -2, 7, 4, 0.3);
            }

            yield return ((obj.Flags & 256) >> 8) == 1 ? new SpriteCell(0, 0, 9, 7) : new SpriteCell(0, 0, 7, 4);
        }

        private static IEnumerable<SpriteCell> Extend(int width, int height, int sourceX, int sourceY, double x = 0, double y = 0)
        {
            for (var w = 0; w < width; w++)
            {
                for (var h = 0; h < height; h++)
                {
                    yield return new SpriteCell(-w + x, h + y, sourceX - w, sourceY - h);
                }
            }
        }

        private static IEnumerable<SpriteCell> Cells(params SpriteCell[] cells)
        {
            return cells;
        }

        private static IEnumerable<SpriteCell> Cells(IEnumerable<SpriteCell> cells)
        {
            return cells;
        }
    }
}
