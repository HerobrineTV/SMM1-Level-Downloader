using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Settings page: category buttons show one group of panels, the search box looks through all of
/// them (every category) and shows the panels whose texts match. Panels name their category in Tag.
/// </summary>
public partial class MainWindow
{
    private static readonly string[] SettingsCategories = ["general", "downloads", "wiiu", "support", "advanced"];
    private string _settingsCategory = "general";
    private readonly Dictionary<string, Button> _settingsCategoryButtons = new();

    private void InitializeSettingsCategories()
    {
        foreach (var category in SettingsCategories)
        {
            var button = new Button { Tag = category, Classes = { "dsFilterButton" } };
            button.Click += (_, _) => ShowSettingsCategory(category);
            _settingsCategoryButtons[category] = button;
            SettingsCategoryBar.Children.Add(button);
        }

        ApplySettingsSearchTexts();
    }

    /// <summary>Opens one category, e.g. from the contribution badge.</summary>
    private void ShowSettingsCategory(string category)
    {
        _settingsCategory = category;
        SettingsSearchBox.Text = "";
        ApplySettingsFilter();
        if (category == "support") RefreshDatabaseProgress();
    }

    private DateTime _databaseProgressLoaded = DateTime.MinValue;

    /// <summary>The overall database progress in the support category, loaded at most once a minute.</summary>
    private void RefreshDatabaseProgress()
    {
        if (DateTime.UtcNow - _databaseProgressLoaded < TimeSpan.FromMinutes(1)) return;
        _databaseProgressLoaded = DateTime.UtcNow;
        DatabaseProgressBar.IsVisible = true;
        _ = ShowDatabaseProgressAsync(DatabaseProgressText, DatabaseProgressBar);
    }

    private IEnumerable<Border> SettingsSections() =>
        SettingsPanels.Children.OfType<Border>().Where(panel => panel.Tag is string);

    /// <summary>Panels a feature hides on this system stay hidden whatever is selected.</summary>
    private bool SettingsSectionAvailable(Border panel) =>
        panel != AutostartPanel || _autostart.IsSupported;

    private void ApplySettingsFilter()
    {
        if (_settingsCategoryButtons.Count == 0)
        {
            return;
        }

        var query = (SettingsSearchBox.Text ?? "").Trim();
        var searching = query.Length > 0;
        var hits = SettingsCategories.ToDictionary(c => c, _ => 0);
        foreach (var panel in SettingsSections())
        {
            var category = (string)panel.Tag!;
            bool show;
            if (!SettingsSectionAvailable(panel))
            {
                show = false;
            }
            else if (searching)
            {
                show = SectionMatches(panel, query);
                if (show)
                {
                    hits[category]++;
                }
            }
            else
            {
                show = category == _settingsCategory;
            }

            panel.IsVisible = show;
        }

        foreach (var (category, button) in _settingsCategoryButtons)
        {
            var label = SettingsCategoryLabel(category);
            button.Content = searching ? $"{label} ({hits[category]})" : label;
            button.Classes.Set("open", !searching && category == _settingsCategory);
            button.Opacity = searching && hits[category] == 0 ? 0.5 : 1;
        }

        SettingsNoResultText.IsVisible = searching && hits.Values.All(n => n == 0);
    }

    /// <summary>All words of the query must appear somewhere in the panel (titles, options, hints, buttons).</summary>
    private static bool SectionMatches(Control panel, string query) => TextsMatch(SectionTexts(panel), query);

    internal static bool TextsMatch(IEnumerable<string> texts, string query)
    {
        var text = string.Join("\n", texts);
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => text.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    }

    private static IEnumerable<string> SectionTexts(Control panel)
    {
        foreach (var node in panel.GetLogicalDescendants().Prepend(panel))
        {
            switch (node)
            {
                case TextBlock block when !string.IsNullOrWhiteSpace(block.Text):
                    yield return block.Text!;
                    break;
                case TextBox box when !string.IsNullOrWhiteSpace(box.Watermark):
                    yield return box.Watermark!;
                    break;
                case ContentControl content when content.Content is string label:
                    yield return label;
                    break;
            }
        }
    }

    private void SettingsSearchBox_OnTextChanged(object? sender, TextChangedEventArgs e) => ApplySettingsFilter();

    private void SettingsSearchBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(SettingsSearchBox.Text))
        {
            SettingsSearchBox.Text = "";
            e.Handled = true;
        }
    }

    private void ApplySettingsSearchTexts()
    {
        SettingsSearchBox.Watermark = TS("Search");
        SettingsNoResultText.Text = TS("NoResult");
        ApplySettingsFilter();
    }

    private string SettingsCategoryLabel(string category) => TS("Category." + category);

    private string TS(string key)
    {
        var de = string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
        return de && SettingsSearchGermanText.TryGetValue(key, out var text) ? text : SettingsSearchEnglishText[key];
    }

    private static readonly Dictionary<string, string> SettingsSearchEnglishText = new()
    {
        ["Search"] = "Search all settings",
        ["NoResult"] = "No setting matches the search.",
        ["Category.general"] = "General",
        ["Category.downloads"] = "Downloads & thumbnails",
        ["Category.wiiu"] = "Wii U & backup",
        ["Category.support"] = "Support the project",
        ["Category.advanced"] = "Advanced",
    };

    private static readonly Dictionary<string, string> SettingsSearchGermanText = new()
    {
        ["Search"] = "Alle Einstellungen durchsuchen",
        ["NoResult"] = "Keine Einstellung passt zur Suche.",
        ["Category.general"] = "Allgemein",
        ["Category.downloads"] = "Downloads & Thumbnails",
        ["Category.wiiu"] = "Wii U & Backup",
        ["Category.support"] = "Projekt unterstützen",
        ["Category.advanced"] = "Erweitert",
    };
}
