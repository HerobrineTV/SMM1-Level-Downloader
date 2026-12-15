using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>
/// Builds small modal dialogs in the app design system (light and dark mode come from the app theme).
/// Layout: optional title, a body, then the buttons right-aligned. The last button is the primary one.
/// </summary>
public static class DsDialog
{
    public static Window Create(string title, double width, IEnumerable<Control> body, params Button[] buttons)
    {
        var content = new StackPanel { Spacing = 14 };

        if (!string.IsNullOrWhiteSpace(title))
        {
            var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            heading.Classes.Add("dsHeading");
            content.Children.Add(heading);
        }

        foreach (var control in body)
        {
            content.Children.Add(control);
        }

        if (buttons.Length > 0)
        {
            for (var i = 0; i < buttons.Length; i++)
            {
                buttons[i].MinWidth = 96;
                if (i == buttons.Length - 1)
                {
                    buttons[i].Classes.Add("dsPrimary");
                }
            }

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
                Margin = new Thickness(0, 6, 0, 0)
            };
            row.Children.AddRange(buttons);
            content.Children.Add(row);
        }

        var dialog = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Padding = new Thickness(24, 20),
                Child = content
            }
        };
        dialog.Classes.Add("ds");
        return dialog;
    }

    /// <summary>A wrapping body text in the dialog's text color.</summary>
    public static TextBlock Text(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("dsBody");
        return block;
    }
}
