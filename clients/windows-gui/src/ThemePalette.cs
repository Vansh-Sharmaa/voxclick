using System;
using System.Collections.Generic;

namespace Freefall.Windows.UI;

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

public enum AppTheme
{
    Light,
    Dark,
}

/// <summary>Hex palette for one theme. Kept free of XAML types so it is testable.</summary>
public sealed class ThemeColors
{
    public bool IsDark { get; init; }
    public string Canvas { get; init; } = "";
    public string Surface { get; init; } = "";
    public string SurfaceRaised { get; init; } = "";
    public string SurfaceHover { get; init; } = "";
    public string SurfaceSunken { get; init; } = "";
    public string TextPrimary { get; init; } = "";
    public string TextSecondary { get; init; } = "";
    public string TextMuted { get; init; } = "";
    public string BorderSubtle { get; init; } = "";
    public string BorderStrong { get; init; } = "";
    public string Accent { get; init; } = "";
    public string AccentHover { get; init; } = "";
    public string AccentPressed { get; init; } = "";
    public string AccentText { get; init; } = "";
    public string FocusRing { get; init; } = "";
    public string Scrim { get; init; } = "";
    public string HudSurface { get; init; } = "";
    public string HudBorder { get; init; } = "";
}

/// <summary>
/// The single source of truth for the monochrome VoxClick palette. The hex
/// values mirror Themes/ThemeTokens.xaml; UiKit reads this palette directly so
/// programmatic surfaces resolve the same colors as XAML ThemeResource lookups.
/// </summary>
public static class ThemePalette
{
    public static readonly ThemeColors Dark = new()
    {
        IsDark = true,
        Canvas = "#09090B",
        Surface = "#111113",
        SurfaceRaised = "#1A1A1D",
        SurfaceHover = "#242428",
        SurfaceSunken = "#0C0C0E",
        TextPrimary = "#FAFAFA",
        TextSecondary = "#B4B4BC",
        TextMuted = "#8A8A93",
        BorderSubtle = "#26262A",
        BorderStrong = "#3A3A40",
        Accent = "#FAFAFA",
        AccentHover = "#E4E4E7",
        AccentPressed = "#D4D4D8",
        AccentText = "#09090B",
        FocusRing = "#FFFFFF",
        Scrim = "#8C000000",
        HudSurface = "#161619",
        HudBorder = "#2C2C31",
    };

    public static readonly ThemeColors Light = new()
    {
        IsDark = false,
        Canvas = "#FFFFFF",
        Surface = "#FAFAFA",
        SurfaceRaised = "#F4F4F5",
        SurfaceHover = "#EAEAEE",
        SurfaceSunken = "#E4E4E7",
        TextPrimary = "#09090B",
        TextSecondary = "#52525B",
        TextMuted = "#71717A",
        BorderSubtle = "#E4E4E7",
        BorderStrong = "#D4D4D8",
        Accent = "#09090B",
        AccentHover = "#26262A",
        AccentPressed = "#3F3F46",
        AccentText = "#FAFAFA",
        FocusRing = "#09090B",
        Scrim = "#3D000000",
        HudSurface = "#FFFFFF",
        HudBorder = "#D4D4D8",
    };

    private static readonly Dictionary<string, Func<ThemeColors, string>> TokenMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AppCanvasColor"] = c => c.Canvas,
        ["AppCanvasBrush"] = c => c.Canvas,
        ["AppSurfaceColor"] = c => c.Surface,
        ["AppSurfaceBrush"] = c => c.Surface,
        ["AppSurfaceRaisedColor"] = c => c.SurfaceRaised,
        ["AppSurfaceRaisedBrush"] = c => c.SurfaceRaised,
        ["AppSurfaceHoverColor"] = c => c.SurfaceHover,
        ["AppSurfaceHoverBrush"] = c => c.SurfaceHover,
        ["AppSurfaceSunkenColor"] = c => c.SurfaceSunken,
        ["AppSurfaceSunkenBrush"] = c => c.SurfaceSunken,
        ["AppTextPrimaryColor"] = c => c.TextPrimary,
        ["AppTextPrimaryBrush"] = c => c.TextPrimary,
        ["AppTextSecondaryColor"] = c => c.TextSecondary,
        ["AppTextSecondaryBrush"] = c => c.TextSecondary,
        ["AppTextMutedColor"] = c => c.TextMuted,
        ["AppTextMutedBrush"] = c => c.TextMuted,
        ["AppBorderSubtleColor"] = c => c.BorderSubtle,
        ["AppBorderSubtleBrush"] = c => c.BorderSubtle,
        ["AppBorderStrongColor"] = c => c.BorderStrong,
        ["AppBorderStrongBrush"] = c => c.BorderStrong,
        ["AppAccentColor"] = c => c.Accent,
        ["AppAccentBrush"] = c => c.Accent,
        ["AppAccentHoverColor"] = c => c.AccentHover,
        ["AppAccentHoverBrush"] = c => c.AccentHover,
        ["AppAccentPressedColor"] = c => c.AccentPressed,
        ["AppAccentPressedBrush"] = c => c.AccentPressed,
        ["AppAccentTextColor"] = c => c.AccentText,
        ["AppAccentTextBrush"] = c => c.AccentText,
        ["AppFocusRingColor"] = c => c.FocusRing,
        ["AppFocusRingBrush"] = c => c.FocusRing,
        ["AppScrimColor"] = c => c.Scrim,
        ["AppScrimBrush"] = c => c.Scrim,
        ["AppHudSurfaceColor"] = c => c.HudSurface,
        ["AppHudSurfaceBrush"] = c => c.HudSurface,
        ["AppHudBorderColor"] = c => c.HudBorder,
        ["AppHudBorderBrush"] = c => c.HudBorder,

        // Legacy aliases kept so old call sites resolve to the monochrome system.
        ["SurfaceBrush"] = c => c.Surface,
        ["SurfaceElevatedBrush"] = c => c.SurfaceRaised,
        ["SurfaceOverlayBrush"] = c => c.SurfaceHover,
        ["TextPrimaryBrush"] = c => c.TextPrimary,
        ["TextSecondaryBrush"] = c => c.TextSecondary,
        ["TextMutedBrush"] = c => c.TextMuted,
        ["BorderBrush"] = c => c.BorderSubtle,
        ["BorderFocusBrush"] = c => c.FocusRing,
        ["FreefallPrimaryBrush"] = c => c.Accent,
        ["FreefallPrimaryLightBrush"] = c => c.AccentHover,
        ["FreefallPrimaryDarkBrush"] = c => c.AccentPressed,
    };

    public static ThemeColors For(AppTheme theme) => theme == AppTheme.Dark ? Dark : Light;

    public static bool TryGetHex(ThemeColors colors, string key, out string hex)
    {
        if (colors != null && TokenMap.TryGetValue(key, out var getter))
        {
            hex = getter(colors);
            return true;
        }

        hex = "";
        return false;
    }

    public static string HexFor(AppTheme theme, string key)
    {
        return TryGetHex(For(theme), key, out var hex) ? hex : For(theme).TextPrimary;
    }

    public static global::Windows.UI.Color ColorFor(ThemeColors colors, string key)
    {
        if (colors != null && TryGetHex(colors, key, out var hex))
        {
            return ParseHex(hex);
        }

        return ParseHex((colors ?? Dark).TextPrimary);
    }

    public static global::Windows.UI.Color ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return global::Windows.UI.Color.FromArgb(255, 0, 0, 0);
        }

        var value = hex.Trim().TrimStart('#');
        if (value.Length == 6)
        {
            var rgb = Convert.ToUInt32(value, 16);
            return global::Windows.UI.Color.FromArgb(
                255,
                (byte)((rgb >> 16) & 0xFF),
                (byte)((rgb >> 8) & 0xFF),
                (byte)(rgb & 0xFF));
        }

        if (value.Length == 8)
        {
            var argb = Convert.ToUInt32(value, 16);
            return global::Windows.UI.Color.FromArgb(
                (byte)((argb >> 24) & 0xFF),
                (byte)((argb >> 16) & 0xFF),
                (byte)((argb >> 8) & 0xFF),
                (byte)(argb & 0xFF));
        }

        return global::Windows.UI.Color.FromArgb(255, 0, 0, 0);
    }

    /// <summary>WCAG relative luminance of an RGB hex color; alpha is ignored.</summary>
    public static double RelativeLuminance(string hex)
    {
        var color = ParseHex(hex);
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    public static double ContrastRatio(string first, string second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        var lighter = Math.Max(a, b);
        var darker = Math.Min(a, b);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double Channel(byte value)
    {
        var s = value / 255.0;
        return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}
