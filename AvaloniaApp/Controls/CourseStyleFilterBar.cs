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
/// Chips are Buttons with the classes "dsChip" and "selected", so the design system styles them.
/// </summary>
public class CourseStyleFilterBar : WrapPanel
{
    private readonly HashSet<GameStyle> _gameStyles = [];
    private readonly HashSet<CourseTheme> _themes = [];
    private readonly List<(Button Chip, Func<bool> IsSelected)> _chips = [];
    private readonly Button _clearChip;
    private readonly Border _separator;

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

        _separator = new Border
        {
            Width = 1,
            Height = 22,
            Margin = new Thickness(4, 0, 10, 6),
            Background = new SolidColorBrush(Color.FromArgb(50, 16, 24, 40)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Children.Add(_separator);

        foreach (var theme in CourseStyleNames.AllThemes)
        {
            var badge = new CourseThemeBadge { Theme = theme, Width = 20, Height = 20 };
            AddChip(badge, CourseStyleNames.ThemeName(theme), () => _themes.Contains(theme), () => Toggle(_themes, theme));
        }

        _clearChip = CreateChip(new TextBlock
        {
            Text = "✕",
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        _clearChip.Classes.Add("dsGhost");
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

    /// <summary>Themes in a row of their own below the game styles, for narrow places.</summary>
    public bool IsStacked
    {
        get => _separator.Height == 0;
        set
        {
            // An empty element as wide as the panel fills a line, so the themes start on the next one.
            _separator.Width = value ? 300 : 1;
            _separator.Height = value ? 0 : 22;
            _separator.Margin = value ? default : new Thickness(4, 0, 10, 6);
        }
    }

    public bool Matches(CourseStyleInfo info)
    {
        return (_gameStyles.Count == 0 || _gameStyles.Contains(info.GameStyle)) &&
               (_themes.Count == 0 || _themes.Contains(info.Theme));
    }

    /// <summary>Selects the given styles and themes without raising <see cref="FilterChanged"/>.</summary>
    public void SetSelection(IEnumerable<GameStyle> gameStyles, IEnumerable<CourseTheme> themes)
    {
        _gameStyles.Clear();
        _gameStyles.UnionWith(gameStyles.Where(style => style != GameStyle.Unknown));
        _themes.Clear();
        _themes.UnionWith(themes.Where(theme => theme != CourseTheme.Unknown));
        RefreshChips();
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
            Classes = { "dsChip" },
            Margin = new Thickness(0, 0, 6, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void RefreshChips()
    {
        foreach (var (chip, isSelected) in _chips)
        {
            var selected = isSelected();
            chip.Classes.Set("selected", selected);
            chip.Opacity = selected || !IsActive ? 1 : 0.5;
        }

        _clearChip.IsVisible = IsActive;
    }
}
