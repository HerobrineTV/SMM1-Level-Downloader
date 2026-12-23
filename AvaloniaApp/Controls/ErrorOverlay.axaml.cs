using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>Popup with a readable message, a hint and the technical details of an error.</summary>
public partial class ErrorOverlay : UserControl
{
    private string _copyText = "";

    public ErrorOverlay()
    {
        InitializeComponent();
    }

    public event EventHandler? OpenLogRequested;

    public bool IsOpen => IsVisible;

    /// <summary>Texts in the current app language.</summary>
    public void SetTexts(string title, string detailsTitle, string copy, string openLog, string close)
    {
        TitleText.Text = title;
        DetailsTitle.Text = detailsTitle;
        CopyButton.Content = copy;
        OpenLogButton.Content = openLog;
        CloseButton.Content = close;
        ToolTip.SetTip(CloseIconButton, close);
        AutomationProperties.SetName(CloseIconButton, close);
    }

    /// <param name="copyText">What the copy button puts on the clipboard.</param>
    public void Open(string subject, string message, string? hint, string details, string copyText)
    {
        SubjectText.Text = subject;
        MessageText.Text = message;
        HintText.Text = hint;
        HintText.IsVisible = !string.IsNullOrEmpty(hint);
        DetailsText.Text = details;
        _copyText = copyText;
        IsVisible = true;
        Focus();
    }

    public void Close() => IsVisible = false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsOpen)
        {
            Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private async void CopyButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(_copyText);
        }
    }

    private void OpenLogButton_OnClick(object? sender, RoutedEventArgs e)
    {
        Close();
        OpenLogRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void Scrim_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Close();
        e.Handled = true;
    }
}
