using System;
using Microsoft.UI.Xaml.Media;

namespace VoxClick.Windows.UI;

public readonly record struct StepVisual(AppIconKind Icon, string AccentHex);

/// <summary>Maps an app name or command verb to a brand-ish glyph and accent.</summary>
public static class StepVisuals
{
    public static StepVisual For(string? app, string? verb, string? worker = null)
    {
        var name = (app ?? "").Trim().ToLowerInvariant();
        var v = (verb ?? "").Trim().ToLowerInvariant();
        var w = (worker ?? "").Trim().ToLowerInvariant();

        if (Has(name, "gmail") || Has(name, "mail") || Has(name, "outlook") || v == "mail" || w == "mail")
            return new StepVisual(AppIconKind.Send, "#EA4335");
        if (Has(name, "youtube") || Has(name, "video") || Has(name, "spotify"))
            return new StepVisual(AppIconKind.Play, "#FF0033");
        if (Has(name, "calendar") || v == "calendar" || w == "calendar")
            return new StepVisual(AppIconKind.History, "#4F7CFF");
        if (Has(name, "chrome") || Has(name, "brave") || Has(name, "edge") || Has(name, "firefox") ||
            Has(name, "http") || v == "browser" || w == "browser")
            return new StepVisual(AppIconKind.Globe, "#4F8DFF");
        if (Has(name, "search") || v == "research" || w == "research")
            return new StepVisual(AppIconKind.Search, "#8B5CF6");
        if (Has(name, "folder") || Has(name, "explorer") || Has(name, "finder"))
            return new StepVisual(AppIconKind.Folder, "#F59E0B");
        if (Has(name, "note") || Has(name, "word") || Has(name, "docs"))
            return new StepVisual(AppIconKind.Command, "#64748B");
        if (v is "say" or "answer" or "el_answer" || w == "reporter")
            return new StepVisual(AppIconKind.Speaker, "#10B981");
        if (v == "inspect" || w == "verifier")
            return new StepVisual(AppIconKind.Eye, "#0EA5E9");
        if (v is "click" or "double" or "drag" or "scroll" or "press" or "type" or "hold" or "release")
            return new StepVisual(AppIconKind.Pointer, "#F97316");
        if (v is "task" or "plan")
            return new StepVisual(AppIconKind.Mark, "#A855F7");
        return new StepVisual(AppIconKind.Command, "#8A8A93");
    }

    public static SolidColorBrush BrushFor(string? hex) =>
        new(ThemePalette.ParseHex(string.IsNullOrWhiteSpace(hex) ? "#8A8A93" : hex));

    public static string AppLabel(string? app)
    {
        var value = (app ?? "").Trim();
        return value.Length <= 18 ? value : value[..17] + "…";
    }

    public static string Duration(double? ms)
    {
        if (!ms.HasValue || ms.Value <= 0) return "";
        var value = ms.Value;
        return value < 1000 ? $"{value:F0}ms" : $"{value / 1000.0:F1}s";
    }

    private static bool Has(string value, string part) =>
        value.Contains(part, StringComparison.OrdinalIgnoreCase);
}
