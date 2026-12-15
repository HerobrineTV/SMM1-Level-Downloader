using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>
/// Clickable game style logos and theme icons that filter a course list.
/// Nothing selected in a group means "all" for that group.
/// Reusable: any tab can host it and call <see cref="Matches"/> on its courses.
/// </summary>
public class CourseStyleFilterBar : WrapPanel
{
    private static readonly IBrush SelectedBackground = new SolidColorBrush(Color.FromRgb(255, 216, 106));
    private static readonly IBrush SelectedBorder = new SolidColorBrush(Color.FromRgb(143, 79, 23));
    private static readonly IBrush IdleBackground = new SolidColorBrush(Color.FromRgb(255, 248, 214));
    private static readonly IBrush IdleBorder = new SolidColorBrush(Color.FromRgb(214, 178, 110));

    private readonly HashSet<GameStyle> _gameStyles = [];
    private readonly HashSet<CourseTheme> _themes = [];
    private readonly List<(Button Chip, Func<bool> IsSelected)> _chips = [];
    private readonly Button _clearChip;
    private readonly TextBlock _clearText;

    public event EventHandler? FilterChanged;

    public CourseStyleFilterBar()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;

        foreach (var style in CourseStyleNames.AllGameStyles)
        {
            var badge = new GameStyleBadge { GameStyle = style, Height = 20 };
            AddChip(badge, CourseStyleNames.GameStyleName(style), () => _gameStyles.Contains(style), () => Toggle(_gameStyles, style));
        }

        Children.Add(new Border { Width = 10 });

        foreach (var theme in CourseStyleNames.AllThemes)
        {
            var badge = new CourseThemeBadge { Theme = theme, Width = 20, Height = 20 };
            AddChip(badge, CourseStyleNames.ThemeName(theme), () => _themes.Contains(theme), () => Toggle(_themes, theme));
        }

        _clearText = new TextBlock
        {
            Text = "✕",
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(43, 22, 5)),
            VerticalAlignment = VerticalAlignment.Center
        };
        _clearChip = CreateChip(_clearText);
        _clearChip.Click += (_, _) => Clear();
        Children.Add(_clearChip);
        RefreshChips();
    }

    public IReadOnlySet<GameStyle> SelectedGameStyles => _gameStyles;
    public IReadOnlySet<CourseTheme> SelectedThemes => _themes;
    public bool IsActive => _gameStyles.Count > 0 || _themes.Count > 0;

    /// <summary>Tooltip of the reset chip; set by the host for its UI language.</summary>
    public string ClearToolTip
    {
        get => ToolTip.GetTip(_clearChip) as string ?? "";
        set
        {
            ToolTip.SetTip(_clearChip, value);
            AutomationProperties.SetName(_clearChip, value);
        }
    }

    public bool Matches(CourseStyleInfo info)
    {
        return (_gameStyles.Count == 0 || _gameStyles.Contains(info.GameStyle)) &&
               (_themes.Count == 0 || _themes.Contains(info.Theme));
    }

    public void Clear()
    {
        if (!IsActive)
        {
            return;
        }

        _gameStyles.Clear();
        _themes.Clear();
        RefreshChips();
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Toggle<T>(HashSet<T> set, T value)
    {
        if (!set.Remove(value))
        {
            set.Add(value);
        }

        RefreshChips();
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddChip(Control content, string name, Func<bool> isSelected, Action toggle)
    {
        var chip = CreateChip(content);
        chip.Click += (_, _) => toggle();
        ToolTip.SetTip(chip, name);
        AutomationProperties.SetName(chip, name);
        _chips.Add((chip, isSelected));
        Children.Add(chip);
    }

    private static Button CreateChip(Control content)
    {
        return new Button
        {
            Content = content,
            Padding = new Thickness(4, 3),
            Margin = new Thickness(0, 0, 5, 0),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(2),
            MinHeight = 30,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void RefreshChips()
    {
        foreach (var (chip, isSelected) in _chips)
        {
            var selected = isSelected();
            chip.Background = selected ? SelectedBackground : IdleBackground;
            chip.BorderBrush = selected ? SelectedBorder : IdleBorder;
            chip.Opacity = selected || !IsActive ? 1 : 0.45;
        }

        _clearChip.IsVisible = IsActive;
        _clearChip.BorderBrush = SelectedBorder;
        _clearChip.Background = IdleBackground;
    }
}
