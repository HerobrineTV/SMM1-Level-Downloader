using Avalonia.Interactivity;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia;

/// <summary>Settings switch: start the downloader when the user logs in (minimised).</summary>
public partial class MainWindow
{
    private readonly AutostartService _autostart = new();

    private void LoadAutostartIntoUi()
    {
        AutostartPanel.IsVisible = _autostart.IsSupported;
        if (!_autostart.IsSupported)
        {
            return;
        }

        // the entry may still point to the folder of an older version
        _autostart.RefreshIfEnabled();
        AutostartCheckBox.IsChecked = _autostart.IsEnabled();
    }

    private void AutostartCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        var wanted = AutostartCheckBox.IsChecked == true;
        if (!_autostart.SetEnabled(wanted))
        {
            _isLoadingSettings = true;
            try
            {
                AutostartCheckBox.IsChecked = _autostart.IsEnabled();
            }
            finally
            {
                _isLoadingSettings = false;
            }

            AutostartHint.Text = TC("AutostartFailed");
        }
    }

    private void ApplyAutostartTexts()
    {
        AutostartTitle.Text = TC("AutostartTitle");
        AutostartCheckBox.Content = TC("AutostartCheckBox");
        AutostartHint.Text = TC("AutostartHint");
    }
}
