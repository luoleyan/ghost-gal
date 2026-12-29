using System.Windows;
using System.Windows.Media;
using GhostGal.Core.Theming;
using GhostGal.Platform.Win32;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.SolidColorBrush;

namespace GhostGal.App.Theming;

/// <summary>
/// Manages system-synced Dark/Light Fluent theme tokens and Windows accent color adaptation.
/// Zero background timers: updates only on startup, explicit user toggle, or OS UserPreferenceChanged.
/// </summary>
public sealed class ThemeManager : IDisposable
{
    public static ThemeManager Instance { get; } = new();

    private AppThemeMode _mode = AppThemeMode.System;
    private ResolvedTheme _resolved = ResolvedTheme.Dark;
    private bool _initialized;
    private bool _disposed;

    public AppThemeMode Mode => _mode;
    public ResolvedTheme CurrentResolvedTheme => _resolved;

    public event Action<ResolvedTheme>? ThemeChanged;

    private ThemeManager()
    {
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        ApplyCurrentTheme();
    }

    public void SetMode(AppThemeMode mode)
    {
        _mode = mode;
        ApplyCurrentTheme();
    }

    public AppThemeMode CycleMode()
    {
        SetMode(ThemeResolver.CycleNext(_mode));
        return _mode;
    }

    public string ModeDisplayLabel => _mode switch
    {
        AppThemeMode.Dark => "深色",
        AppThemeMode.Light => "浅色",
        _ => _resolved == ResolvedTheme.Light ? "跟随系统 · 浅" : "跟随系统 · 深",
    };

    public void ApplyToResourceDictionary(ResourceDictionary target, bool micaBackdropEnabled = false)
    {
        bool isDark = _resolved == ResolvedTheme.Dark;
        RgbColor accentRgb = SystemThemeInterop.GetReadableSystemAccent(_resolved);
        RgbColor secondaryRgb = ThemeAccentMath.DeriveSecondaryAuroraAccent(accentRgb, _resolved);
        MediaColor accent = MediaColor.FromRgb(accentRgb.R, accentRgb.G, accentRgb.B);
        MediaColor secondaryAccent = MediaColor.FromRgb(secondaryRgb.R, secondaryRgb.G, secondaryRgb.B);
        MediaColor accentHover = isDark
            ? MediaColor.FromRgb((byte)Math.Min(255, accentRgb.R + 18), (byte)Math.Min(255, accentRgb.G + 18), (byte)Math.Min(255, accentRgb.B + 18))
            : MediaColor.FromRgb((byte)Math.Max(0, accentRgb.R - 16), (byte)Math.Max(0, accentRgb.G - 16), (byte)Math.Max(0, accentRgb.B - 16));
        MediaColor accentSubtle = MediaColor.FromArgb(isDark ? (byte)0x2E : (byte)0x1E, accentRgb.R, accentRgb.G, accentRgb.B);
        MediaColor accentBorder = MediaColor.FromArgb(isDark ? (byte)0x88 : (byte)0x70, accentRgb.R, accentRgb.G, accentRgb.B);

        if (isDark)
        {
            SetBrush(target, "WindowBaseBrush", micaBackdropEnabled ? MediaColor.FromArgb(0xB8, 0x0B, 0x11, 0x20) : MediaColor.FromRgb(0x0B, 0x11, 0x20));
            SetBrush(target, "SurfaceCardBrush", MediaColor.FromArgb(0xCC, 0x14, 0x1E, 0x32));
            SetBrush(target, "SurfaceCardHoverBrush", MediaColor.FromArgb(0xE0, 0x1C, 0x2A, 0x44));
            SetBrush(target, "SurfaceCardSelectedBrush", MediaColor.FromArgb(0xEC, 0x1A, 0x2F, 0x4E));
            SetBrush(target, "SurfaceSubtleBrush", MediaColor.FromArgb(0xB8, 0x1E, 0x29, 0x3B));
            SetBrush(target, "SurfaceSubtleHoverBrush", MediaColor.FromArgb(0xE0, 0x28, 0x36, 0x4D));
            SetBrush(target, "ChromeBarBrush", MediaColor.FromArgb(0xEE, 0x11, 0x18, 0x27));
            SetBrush(target, "ChromeButtonBrush", MediaColor.FromArgb(0xCC, 0x1E, 0x29, 0x3B));
            SetBrush(target, "ChromeButtonHoverBrush", MediaColor.FromArgb(0xF0, 0x2B, 0x3B, 0x54));
            SetBrush(target, "BorderSubtleBrush", MediaColor.FromArgb(0x55, 0x94, 0xA3, 0xB8));
            SetBrush(target, "BorderStrongBrush", MediaColor.FromArgb(0x88, 0x64, 0x74, 0x8B));
            SetBrush(target, "TextPrimaryBrush", MediaColor.FromRgb(0xF8, 0xFA, 0xFC));
            SetBrush(target, "TextSecondaryBrush", MediaColor.FromRgb(0xCB, 0xD5, 0xE1));
            SetBrush(target, "TextMutedBrush", MediaColor.FromRgb(0x94, 0xA3, 0xB8));

            SetBrush(target, "SuccessBgBrush", MediaColor.FromArgb(0x2B, 0x10, 0xB9, 0x81));
            SetBrush(target, "SuccessFgBrush", MediaColor.FromRgb(0x6E, 0xE7, 0xB7));
            SetBrush(target, "SuccessDotBrush", MediaColor.FromRgb(0x34, 0xD3, 0x99));

            SetBrush(target, "WarningBgBrush", MediaColor.FromArgb(0xD8, 0x42, 0x20, 0x06));
            SetBrush(target, "WarningBorderBrush", MediaColor.FromArgb(0xB8, 0xF5, 0x9E, 0x0B));
            SetBrush(target, "WarningFgBrush", MediaColor.FromRgb(0xFE, 0xF3, 0xC7));
            SetBrush(target, "WarningSubtleTextBrush", MediaColor.FromRgb(0xFD, 0xE6, 0x8A));

            SetBrush(target, "DangerBgBrush", MediaColor.FromArgb(0x36, 0xF4, 0x3F, 0x5E));
            SetBrush(target, "DangerHoverBgBrush", MediaColor.FromArgb(0x54, 0xF4, 0x3F, 0x5E));
            SetBrush(target, "DangerBorderBrush", MediaColor.FromArgb(0x88, 0xFB, 0x71, 0x85));
            SetBrush(target, "DangerFgBrush", MediaColor.FromRgb(0xFD, 0xA4, 0xAF));

            SetBrush(target, "BackdropDotBrush", MediaColor.FromArgb(0x28, 0x94, 0xA3, 0xB8));
            SetBrush(target, "GlassTopHighlightBrush", MediaColor.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetBrush(target, "CardHoverBorderBrush", MediaColor.FromArgb(0x96, accentRgb.R, accentRgb.G, accentRgb.B));

            target["AmbientGlowPrimaryColor"] = MediaColor.FromArgb(0x3A, accentRgb.R, accentRgb.G, accentRgb.B);
            target["AmbientGlowSecondaryColor"] = MediaColor.FromArgb(0x2E, secondaryRgb.R, secondaryRgb.G, secondaryRgb.B);
            target["SpotlightGlowColor"] = MediaColor.FromArgb(0x22, accentRgb.R, accentRgb.G, accentRgb.B);
        }
        else
        {
            SetBrush(target, "WindowBaseBrush", micaBackdropEnabled ? MediaColor.FromArgb(0xA6, 0xF8, 0xFA, 0xFC) : MediaColor.FromRgb(0xF3, 0xF6, 0xFB));
            SetBrush(target, "SurfaceCardBrush", MediaColor.FromArgb(0xDE, 0xFF, 0xFF, 0xFF));
            SetBrush(target, "SurfaceCardHoverBrush", MediaColor.FromArgb(0xF5, 0xF8, 0xFA, 0xFC));
            SetBrush(target, "SurfaceCardSelectedBrush", MediaColor.FromArgb(0xFF, 0xEB, 0xF5, 0xFF));
            SetBrush(target, "SurfaceSubtleBrush", MediaColor.FromArgb(0xCC, 0xE9, 0xEF, 0xF7));
            SetBrush(target, "SurfaceSubtleHoverBrush", MediaColor.FromArgb(0xF2, 0xDE, 0xE7, 0xF3));
            SetBrush(target, "ChromeBarBrush", MediaColor.FromArgb(0xF2, 0xF1, 0xF5, 0xF9));
            SetBrush(target, "ChromeButtonBrush", MediaColor.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
            SetBrush(target, "ChromeButtonHoverBrush", MediaColor.FromArgb(0xFF, 0xE2, 0xE8, 0xF0));
            SetBrush(target, "BorderSubtleBrush", MediaColor.FromArgb(0x66, 0x94, 0xA3, 0xB8));
            SetBrush(target, "BorderStrongBrush", MediaColor.FromArgb(0x99, 0x64, 0x74, 0x8B));
            SetBrush(target, "TextPrimaryBrush", MediaColor.FromRgb(0x0F, 0x17, 0x2A));
            SetBrush(target, "TextSecondaryBrush", MediaColor.FromRgb(0x33, 0x41, 0x55));
            SetBrush(target, "TextMutedBrush", MediaColor.FromRgb(0x64, 0x74, 0x8B));

            SetBrush(target, "SuccessBgBrush", MediaColor.FromArgb(0x24, 0x05, 0x96, 0x69));
            SetBrush(target, "SuccessFgBrush", MediaColor.FromRgb(0x04, 0x78, 0x57));
            SetBrush(target, "SuccessDotBrush", MediaColor.FromRgb(0x10, 0xB9, 0x81));

            SetBrush(target, "WarningBgBrush", MediaColor.FromArgb(0xF2, 0xFF, 0xFB, 0xEB));
            SetBrush(target, "WarningBorderBrush", MediaColor.FromArgb(0xCC, 0xD9, 0x77, 0x06));
            SetBrush(target, "WarningFgBrush", MediaColor.FromRgb(0x92, 0x40, 0x0E));
            SetBrush(target, "WarningSubtleTextBrush", MediaColor.FromRgb(0xB4, 0x53, 0x09));

            SetBrush(target, "DangerBgBrush", MediaColor.FromArgb(0x22, 0xE1, 0x1D, 0x48));
            SetBrush(target, "DangerHoverBgBrush", MediaColor.FromArgb(0x38, 0xE1, 0x1D, 0x48));
            SetBrush(target, "DangerBorderBrush", MediaColor.FromArgb(0x88, 0xE1, 0x1D, 0x48));
            SetBrush(target, "DangerFgBrush", MediaColor.FromRgb(0xBE, 0x12, 0x3C));

            SetBrush(target, "BackdropDotBrush", MediaColor.FromArgb(0x30, 0x64, 0x74, 0x8B));
            SetBrush(target, "GlassTopHighlightBrush", MediaColor.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
            SetBrush(target, "CardHoverBorderBrush", MediaColor.FromArgb(0x88, accentRgb.R, accentRgb.G, accentRgb.B));

            target["AmbientGlowPrimaryColor"] = MediaColor.FromArgb(0x26, accentRgb.R, accentRgb.G, accentRgb.B);
            target["AmbientGlowSecondaryColor"] = MediaColor.FromArgb(0x20, secondaryRgb.R, secondaryRgb.G, secondaryRgb.B);
            target["SpotlightGlowColor"] = MediaColor.FromArgb(0x18, accentRgb.R, accentRgb.G, accentRgb.B);
        }

        SetBrush(target, "AccentBrush", accent);
        SetBrush(target, "AccentHoverBrush", accentHover);
        SetBrush(target, "AccentSubtleBrush", accentSubtle);
        SetBrush(target, "AccentBorderBrush", accentBorder);
        SetBrush(target, "AccentForegroundBrush", MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
        SetBrush(target, "SecondaryAccentBrush", secondaryAccent);
        target["AccentColor"] = accent;
        target["SecondaryAccentColor"] = secondaryAccent;
    }

    public void ApplyCurrentTheme()
    {
        bool systemLight = SystemThemeInterop.IsSystemLightTheme();
        _resolved = ThemeResolver.Resolve(_mode, systemLight);

        var appResources = System.Windows.Application.Current?.Resources;
        if (appResources is not null)
        {
            ApplyToResourceDictionary(appResources, micaBackdropEnabled: false);
        }

        ThemeChanged?.Invoke(_resolved);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp is not null && !disp.HasShutdownStarted)
            {
                disp.BeginInvoke(ApplyCurrentTheme);
            }
        }
    }

    private static void SetBrush(ResourceDictionary dict, string key, MediaColor color)
    {
        var brush = new MediaBrush(color);
        brush.Freeze();
        dict[key] = brush;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_initialized)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }
}
