using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Styling;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Light / dark mode for everything built on the design system.
/// Mode "system" follows the Windows setting and reacts when it changes.
/// Registered <see cref="ThemeVariantScope"/>s get the resolved variant; to switch the whole app
/// later, register nothing and set <see cref="Application.RequestedThemeVariant"/> in <see cref="Apply"/>.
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
