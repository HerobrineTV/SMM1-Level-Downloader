using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>Loads and caches the game style logos and theme icons from the app assets.</summary>
public static class CourseStyleIcons
{
    private static readonly Dictionary<string, Bitmap?> Cache = new();

    public static Bitmap? GameStyle(GameStyle style)
    {
        var file = style switch
        {
            Models.GameStyle.Smb1 => "M1",
            Models.GameStyle.Smb3 => "M3",
            Models.GameStyle.Smw => "MW",
            Models.GameStyle.Nsmbu => "WU",
            _ => null
        };
        return file == null ? null : Load($"GameStyle/{file}.png");
    }

    public static Bitmap? Theme(CourseTheme theme)
    {
        var file = theme switch
        {
            CourseTheme.Overworld => "overworld",
            CourseTheme.Underground => "underground",
            CourseTheme.Castle => "castle",
            CourseTheme.Airship => "airship",
            CourseTheme.Water => "water",
            CourseTheme.GhostHouse => "ghostHouse",
            _ => null
        };
        return file == null ? null : Load($"Theme/{file}.png");
    }

    private static Bitmap? Load(string relativePath)
    {
        if (Cache.TryGetValue(relativePath, out var cached))
        {
            return cached;
        }

        Bitmap? bitmap = null;
        try
        {
            var assembly = typeof(CourseStyleIcons).Assembly.GetName().Name;
            using var stream = AssetLoader.Open(new Uri($"avares://{assembly}/Assets/CourseStyles/{relativePath}"));
            bitmap = new Bitmap(stream);
        }
        catch
        {
            bitmap = null;
        }

        Cache[relativePath] = bitmap;
        return bitmap;
    }
}

/// <summary>Game style logo (SMB1, SMB3, SMW, NSMBU). Hidden when the style is unknown.</summary>
public class GameStyleBadge : Image
{
    public static readonly StyledProperty<GameStyle> GameStyleProperty =
        AvaloniaProperty.Register<GameStyleBadge, GameStyle>(nameof(GameStyle));

    static GameStyleBadge()
    {
        GameStyleProperty.Changed.AddClassHandler<GameStyleBadge>((badge, _) => badge.Refresh());
        StretchProperty.OverrideDefaultValue<GameStyleBadge>(Stretch.Uniform);
    }

    public GameStyleBadge()
    {
        Height = 22;
        VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        Refresh();
    }

    public GameStyle GameStyle
    {
        get => GetValue(GameStyleProperty);
        set => SetValue(GameStyleProperty, value);
    }

    private void Refresh()
    {
        Source = CourseStyleIcons.GameStyle(GameStyle);
        IsVisible = Source != null;
        ToolTip.SetTip(this, CourseStyleNames.GameStyleName(GameStyle));
    }
}

/// <summary>Course theme icon (ground, underground, castle, airship, water, ghost house).</summary>
public class CourseThemeBadge : Image
{
    public static readonly StyledProperty<CourseTheme> ThemeProperty =
        AvaloniaProperty.Register<CourseThemeBadge, CourseTheme>(nameof(Theme));

    static CourseThemeBadge()
    {
        ThemeProperty.Changed.AddClassHandler<CourseThemeBadge>((badge, _) => badge.Refresh());
        StretchProperty.OverrideDefaultValue<CourseThemeBadge>(Stretch.Uniform);
    }

    public CourseThemeBadge()
    {
        Width = 22;
        Height = 22;
        VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        Refresh();
    }

    public CourseTheme Theme
    {
        get => GetValue(ThemeProperty);
        set => SetValue(ThemeProperty, value);
    }

    private void Refresh()
    {
        Source = CourseStyleIcons.Theme(Theme);
        IsVisible = Source != null;
        ToolTip.SetTip(this, CourseStyleNames.ThemeName(Theme));
    }
}

/// <summary>
/// Game style logo plus theme icon side by side, sized by <see cref="IconSize"/>.
/// Drop it into any course row or card: Saved Courses, Download, CEMU.
/// </summary>
public class CourseStyleBadges : StackPanel
{
    public static readonly StyledProperty<CourseStyleInfo> StyleInfoProperty =
        AvaloniaProperty.Register<CourseStyleBadges, CourseStyleInfo>(nameof(StyleInfo));

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<CourseStyleBadges, double>(nameof(IconSize), 22);

    private readonly GameStyleBadge _gameStyle = new();
    private readonly CourseThemeBadge _theme = new();

    static CourseStyleBadges()
    {
        StyleInfoProperty.Changed.AddClassHandler<CourseStyleBadges>((badges, _) => badges.Refresh());
        IconSizeProperty.Changed.AddClassHandler<CourseStyleBadges>((badges, _) => badges.Refresh());
    }

    public CourseStyleBadges()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 5;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_gameStyle);
        Children.Add(_theme);
        Refresh();
    }

    public CourseStyleInfo StyleInfo
    {
        get => GetValue(StyleInfoProperty);
        set => SetValue(StyleInfoProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    private void Refresh()
    {
        _gameStyle.GameStyle = StyleInfo.GameStyle;
        _theme.Theme = StyleInfo.Theme;
        _gameStyle.Height = IconSize;
        _theme.Width = IconSize;
        _theme.Height = IconSize;
        IsVisible = StyleInfo.IsKnown;
    }
}
