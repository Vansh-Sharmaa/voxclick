using System;

namespace VoxClick.Windows;

public enum WaitConditionKind
{
    Element,
    Text,
    Window,
    WindowChange,
    ScreenChange,
}

/// <summary>Pure parsing and bounds for the event-driven wait_for action.</summary>
public static class WaitForPolicy
{
    public const int DefaultTimeoutMs = 3000;
    public const int MinTimeoutMs = 100;
    public const int MaxTimeoutMs = 8000;

    public static bool TryParseCondition(string? raw, out WaitConditionKind kind)
    {
        var value = (raw ?? string.Empty).Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        switch (value)
        {
            case "":
            case "element":
            case "elements":
            case "appear":
            case "appears":
            case "element_appear":
            case "element_appears":
            case "ui":
            case "control":
            case "uia":
                kind = WaitConditionKind.Element;
                return true;
            case "text":
            case "text_appear":
            case "text_appears":
            case "ocr":
            case "label":
                kind = WaitConditionKind.Text;
                return true;
            case "window":
            case "window_appear":
            case "window_appears":
            case "title":
            case "app":
                kind = WaitConditionKind.Window;
                return true;
            case "window_change":
            case "window_changed":
            case "foreground_change":
            case "foreground_changed":
            case "focus_change":
            case "switch":
                kind = WaitConditionKind.WindowChange;
                return true;
            case "screen_change":
            case "screen_changed":
            case "visual_change":
            case "change":
            case "screen":
            case "diff":
                kind = WaitConditionKind.ScreenChange;
                return true;
            default:
                kind = WaitConditionKind.Element;
                return false;
        }
    }

    public static int NormalizeTimeout(int? timeoutMs)
    {
        if (timeoutMs is not int ms) return DefaultTimeoutMs;
        return Math.Clamp(ms, MinTimeoutMs, MaxTimeoutMs);
    }

    public static bool WindowMatches(string? currentWindow, string? target)
    {
        var title = (currentWindow ?? string.Empty).Trim();
        var wanted = (target ?? string.Empty).Trim();
        if (title.Length == 0 || wanted.Length == 0) return false;
        return UiaMatch.WindowScore(title, wanted) > 0 ||
               title.Contains(wanted, StringComparison.OrdinalIgnoreCase);
    }

    public static bool NeedsTarget(WaitConditionKind kind) => kind is
        WaitConditionKind.Element or WaitConditionKind.Text or WaitConditionKind.Window;
}
