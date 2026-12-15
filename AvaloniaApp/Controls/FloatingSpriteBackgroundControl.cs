using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>
/// Sky, hills and ground blocks behind the window, with a few floating sprites.
/// The static scenery is drawn once by a full-size layer; every sprite is its own small child visual
/// moved with a RenderTransform, so an animation tick only redraws the sprites' small areas
/// instead of the whole window (which made the overlay animation and tab switches stutter).
/// </summary>
public sealed class FloatingSpriteBackgroundControl : Panel
{
    private const string AssetRoot = "avares://SMMDownloader.Avalonia/Assets/CourseViewer";
    private const int SpriteCount = 18;
    private readonly DispatcherTimer _timer;
    private readonly Random _random = new(1337);
    private readonly List<FloatingSprite> _sprites = [];
    private readonly Bitmap? _monsterSheet;

    public FloatingSpriteBackgroundControl()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _monsterSheet = LoadBitmap($"{AssetRoot}/monster/M1.png");
        Children.Add(new SceneryLayer());
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(42) };
        _timer.Tick += (_, _) => AdvanceSprites();
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        EnsureSprites(finalSize);
        return size;
    }

    /// <summary>
    /// Full-window background: the light or dark artwork (Assets/Backgrounds) scaled to fill,
    /// or a drawn sky with hills and blocks when the image is missing. Redrawn only on resize or theme change.
    /// </summary>
    private sealed class SceneryLayer : Control
    {
        private static readonly Bitmap? LightImage = LoadBitmap("avares://SMMDownloader.Avalonia/Assets/Backgrounds/app-light.jpg");
        private static readonly Bitmap? DarkImage = LoadBitmap("avares://SMMDownloader.Avalonia/Assets/Backgrounds/app-dark.jpg");

        public SceneryLayer()
        {
            IsHitTestVisible = false;
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            var isDark = ActualThemeVariant == ThemeVariant.Dark;
            var image = isDark ? DarkImage : LightImage;
            if (image != null && bounds.Width > 0 && bounds.Height > 0)
            {
                // UniformToFill, anchored at the bottom so the ground stays visible.
                var source = image.Size;
                var scale = Math.Max(bounds.Width / source.Width, bounds.Height / source.Height);
                var cropW = bounds.Width / scale;
                var cropH = bounds.Height / scale;
                var sourceRect = new Rect((source.Width - cropW) / 2, source.Height - cropH, cropW, cropH);
                context.DrawImage(image, sourceRect, bounds);
                return;
            }

            context.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = isDark
                    ? [new GradientStop(Color.Parse("#0E1220"), 0), new GradientStop(Color.Parse("#1B2238"), 0.6), new GradientStop(Color.Parse("#2A2433"), 1)]
                    : [new GradientStop(Color.Parse("#64C8FF"), 0), new GradientStop(Color.Parse("#BFEFFF"), 0.52), new GradientStop(Color.Parse("#F2D06B"), 1)]
            }, bounds);

            DrawHills(context, bounds);
            DrawBlocks(context, bounds);
        }
    }
    private void EnsureSprites(Size size)
    {
        if (_sprites.Count > 0 || _monsterSheet == null || size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        var choices = new[]
        {
            new PixelPoint(1, 1),
            new PixelPoint(2, 1),
            new PixelPoint(3, 1),
            new PixelPoint(7, 4),
            new PixelPoint(8, 6),
            new PixelPoint(11, 7),
            new PixelPoint(15, 3)
        };

        for (var i = 0; i < SpriteCount; i++)
        {
            var choice = choices[_random.Next(choices.Length)];
            var spriteSize = 22 + _random.NextDouble() * 24;
            var transform = new TranslateTransform();
            var image = new Image
            {
                Source = new CroppedBitmap(_monsterSheet, new PixelRect(choice.X * 16, choice.Y * 16, 16, 16)),
                Width = spriteSize,
                Height = spriteSize,
                Opacity = 0.2,
                IsHitTestVisible = false,
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
                RenderTransformOrigin = RelativePoint.TopLeft,
                RenderTransform = transform
            };
            var sprite = new FloatingSprite(
                image,
                transform,
                _random.NextDouble() * Math.Max(1, size.Width),
                _random.NextDouble() * Math.Max(1, size.Height * 0.72),
                0.25 + _random.NextDouble() * 0.55,
                0.2 + _random.NextDouble() * 0.5);
            sprite.Apply();
            _sprites.Add(sprite);
            Children.Add(image);
        }
    }

    private void AdvanceSprites()
    {
        var width = Bounds.Width;
        if (width <= 0)
        {
            return;
        }

        foreach (var sprite in _sprites)
        {
            sprite.X += sprite.Speed;
            sprite.Phase += 0.035;
            sprite.Y += Math.Sin(sprite.Phase) * 0.15;
            if (sprite.X > width + 48)
            {
                sprite.X = -64;
                sprite.Y = _random.NextDouble() * Math.Max(1, Bounds.Height * 0.7);
            }

            sprite.Apply();
        }
    }

    private static void DrawHills(DrawingContext context, Rect bounds)
    {
        using (context.PushOpacity(0.22))
        {
            var hill = new SolidColorBrush(Color.Parse("#4EB85C"));
            DrawEllipse(context, hill, new Rect(-90, bounds.Height - 170, 330, 210));
            DrawEllipse(context, hill, new Rect(bounds.Width - 230, bounds.Height - 145, 360, 200));
            DrawEllipse(context, new SolidColorBrush(Color.Parse("#80D477")), new Rect(bounds.Width * 0.36, bounds.Height - 120, 240, 150));
        }
    }

    private static void DrawEllipse(DrawingContext context, IBrush brush, Rect rect)
    {
        context.DrawEllipse(brush, null, rect.Center, rect.Width / 2, rect.Height / 2);
    }

    private static void DrawBlocks(DrawingContext context, Rect bounds)
    {
        var block = new SolidColorBrush(Color.Parse("#D98A35"));
        var stroke = new Pen(new SolidColorBrush(Color.Parse("#8C4A17")), 1.2);
        var y = bounds.Height - 34;
        for (double x = -8; x < bounds.Width + 32; x += 32)
        {
            var rect = new Rect(x, y, 32, 32);
            context.FillRectangle(block, rect);
            context.DrawRectangle(stroke, rect);
        }
    }

    private static Bitmap? LoadBitmap(string path)
    {
        try
        {
            return new Bitmap(AssetLoader.Open(new Uri(path)));
        }
        catch
        {
            return null;
        }
    }

    private sealed class FloatingSprite(Image image, TranslateTransform transform, double x, double y, double speed, double phase)
    {
        public Image Image { get; } = image;
        public double X { get; set; } = x;
        public double Y { get; set; } = y;
        public double Speed { get; } = speed;
        public double Phase { get; set; } = phase;

        public void Apply()
        {
            transform.X = X;
            transform.Y = Y;
        }
    }
}
