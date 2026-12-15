using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Styling;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Light / dark mode for everything built on the design system.
/// Mode "system" follows the Windows setting and reacts when it changes.
/// The whole application (every window, dialog and popup) gets the resolved variant, and so do the
/// registered <see cref="ThemeVariantScope"/>s.
/// </summary>
public sealed class AppThemeService
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    private readonly List<ThemeVariantScope> _scopes = [];
    private string _mode = System;
    private bool _listening;

    public ThemeVariant CurrentVariant { get; private set; } = ThemeVariant.Light;

    public event EventHandler? VariantChanged;

    public static string Normalize(string? mode)
    {
        return mode?.Trim().ToLowerInvariant() switch
        {
            Light => Light,
            Dark => Dark,
            _ => System
        };
    }

    public void Register(ThemeVariantScope scope)
    {
        if (!_scopes.Contains(scope))
        {
            _scopes.Add(scope);
        }

        scope.RequestedThemeVariant = CurrentVariant;
    }

    public void SetMode(string? mode)
    {
        _mode = Normalize(mode);
        EnsureListening();
        Apply();
    }

    private void EnsureListening()
    {
        if (_listening || Application.Current?.PlatformSettings is not { } platform)
        {
            return;
        }

        platform.ColorValuesChanged += (_, _) =>
        {
            if (_mode == System)
            {
                Apply();
            }
        };
        _listening = true;
    }

    private void Apply()
    {
        var variant = _mode switch
        {
            Light => ThemeVariant.Light,
            Dark => ThemeVariant.Dark,
            _ => IsSystemDark() ? ThemeVariant.Dark : ThemeVariant.Light
        };

        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = variant;
        }

        foreach (var scope in _scopes)
        {
            scope.RequestedThemeVariant = variant;
        }

        if (variant == CurrentVariant)
        {
            return;
        }

        CurrentVariant = variant;
        VariantChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsSystemDark()
    {
        try
        {
            return Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;
        }
        catch
        {
            return false;
        }
    }
}
