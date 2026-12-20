using System;
using System.Linq;

namespace VoxClick.Windows;

/// <summary>
/// Pure text rules for the native UI Automation speed layer: turning a spoken
/// control name ("the Save button") into the name a control exposes, and
/// ranking a UIA candidate. Kept free of COM so it can be unit-tested.
/// </summary>
public static class UiaMatch
{
    // Trailing nouns people say after a control's name. Longest first so
    // "radio button" is stripped before "button".
    private static readonly string[] TrailingNouns =
    {
        "radio button", "check box", "checkbox", "menu item", "text box", "textbox",
        "drop down", "dropdown", "toggle", "button", "link", "menu", "tab", "option",
        "item", "icon", "entry", "field"
    };

    /// <summary>
    /// "the Save button" -> "Save"; "Close" -> "Close". Only articles and a
    /// trailing control-type noun are removed, never meaningful words.
    /// </summary>
    public static string NormalizeLabel(string? raw)
    {
        var s = (raw ?? string.Empty).Trim().Trim('"', '\'').Trim();
        if (s.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
        {
            s = s.Substring(4).Trim().Trim('"', '\'').Trim();
        }

        foreach (var noun in TrailingNouns.OrderByDescending(n => n.Length))
        {
            var suffix = " " + noun;
            if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && s.Length > suffix.Length)
            {
                s = s.Substring(0, s.Length - suffix.Length).Trim();
                break;
            }
        }

        return s.Trim('"', '\'').Trim();
    }

    // UIA ControlTypePropertyId values that make sense to click.
    public static bool IsClickable(int controlType) => controlType is
        50000 or // Button
        50005 or // Hyperlink
        50011 or // MenuItem
        50019 or // TabItem
        50002 or // CheckBox
        50013 or // RadioButton
        50007 or // ListItem
        50024 or // TreeItem
        50031 or // SplitButton
        50003 or // ComboBox
        50004;   // Edit

    /// <summary>Higher is better; 0 means not a match. Offscreen controls never match.</summary>
    public static int Score(string? name, string label, int controlType, bool offscreen)
    {
        if (offscreen) return 0;
        var n = (name ?? string.Empty).Trim();
        var l = (label ?? string.Empty).Trim();
        if (n.Length == 0 || l.Length == 0) return 0;

        int score;
        if (n.Equals(l, StringComparison.OrdinalIgnoreCase)) score = 100;
        else if (n.Equals(l + "...", StringComparison.OrdinalIgnoreCase) ||
                 n.Equals(l + "…", StringComparison.OrdinalIgnoreCase)) score = 95;
        else if (n.StartsWith(l, StringComparison.OrdinalIgnoreCase)) score = 70;
        else if (n.Contains(l, StringComparison.OrdinalIgnoreCase)) score = 50;
        else if (n.Length >= 2 && l.Contains(n, StringComparison.OrdinalIgnoreCase)) score = 30;
        else return 0;

        if (IsClickable(controlType)) score += 20;
        return score;
    }

    /// <summary>"the Notepad window" -> "Notepad".</summary>
    public static string NormalizeWindowLabel(string? raw)
    {
        var s = (raw ?? string.Empty).Trim().Trim('"', '\'').Trim();
        if (s.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
        {
            s = s.Substring(4).Trim();
        }

        foreach (var noun in new[] { " window", " app" })
        {
            if (s.EndsWith(noun, StringComparison.OrdinalIgnoreCase) && s.Length > noun.Length)
            {
                s = s.Substring(0, s.Length - noun.Length).Trim();
                break;
            }
        }

        return s;
    }

    /// <summary>How well an open window's title matches what the user said; 0 means no match.</summary>
    public static int WindowScore(string? title, string wanted)
    {
        var t = (title ?? string.Empty).Trim();
        var w = (wanted ?? string.Empty).Trim();
        if (t.Length == 0 || w.Length == 0) return 0;

        if (t.Equals(w, StringComparison.OrdinalIgnoreCase)) return 100;
        if (t.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return 80;
        if (t.Contains(w, StringComparison.OrdinalIgnoreCase)) return 60;
        if (t.Length >= 3 && w.Contains(t, StringComparison.OrdinalIgnoreCase)) return 40;
        return 0;
    }

    /// <summary>Name spellings worth asking UIA for, best first.</summary>
    public static string[] NameVariants(string label)
    {
        var clean = NormalizeLabel(label);
        if (clean.Length == 0) return Array.Empty<string>();

        var capitalized = char.ToUpperInvariant(clean[0]) + clean.Substring(1);
        return new[]
        {
            clean,
            capitalized,
            clean + "...",
            capitalized + "...",
            clean + "…",
            capitalized + "…"
        }.Distinct(StringComparer.Ordinal).ToArray();
    }
}
