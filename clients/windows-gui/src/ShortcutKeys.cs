using System;
using System.Linq;
using Windows.System;

namespace Freefall.Windows;

/// <summary>
/// Turns a key press into the "Ctrl+Shift+Space" form that CompanionSettings
/// stores and SystemTrayManager.VirtualKey/Modifiers parse back.
/// </summary>
public static class ShortcutKeys
{
    public static bool IsModifier(VirtualKey key)
    {
        var code = (int)key;
        return code is 16 or 17 or 18 or 91 or 92 or 160 or 161 or 162 or 163 or 164 or 165;
    }

    public static string ModifierString(bool ctrl, bool alt, bool shift, bool win)
    {
        var parts = new System.Collections.Generic.List<string>(4);
        if (ctrl) parts.Add("Ctrl");
        if (shift) parts.Add("Shift");
        if (alt) parts.Add("Alt");
        if (win) parts.Add("Win");
        return string.Join("+", parts);
    }

    /// <summary>
    /// The key name SystemTrayManager.VirtualKey understands, or "" when the
    /// key cannot be a global hotkey.
    /// </summary>
    public static string KeyName(VirtualKey key)
    {
        var code = (int)key;
        if (code >= (int)VirtualKey.A && code <= (int)VirtualKey.Z) return ((char)code).ToString();
        if (code >= (int)VirtualKey.Number0 && code <= (int)VirtualKey.Number9) return ((char)code).ToString();
        if (code >= (int)VirtualKey.F1 && code <= (int)VirtualKey.F24)
        {
            return "F" + (code - (int)VirtualKey.F1 + 1);
        }

        return key switch
        {
            VirtualKey.Space => "Space",
            VirtualKey.Enter => "Enter",
            VirtualKey.Escape => "Escape",
            VirtualKey.Tab => "Tab",
            VirtualKey.Back => "Backspace",
            VirtualKey.Delete => "Delete",
            _ => ""
        };
    }

    /// <summary>
    /// Builds a shortcut from a key and the held modifiers. Returns null when
    /// the key is unsupported or no modifier is held (a bare key would swallow
    /// normal typing system-wide).
    /// </summary>
    public static Shortcut? FromKey(VirtualKey key, bool ctrl, bool alt, bool shift, bool win)
    {
        var name = KeyName(key);
        var mods = ModifierString(ctrl, alt, shift, win);
        if (name.Length == 0 || mods.Length == 0)
        {
            return null;
        }

        return new Shortcut { Key = name, Modifiers = mods, KeyCode = (uint)key };
    }

    /// <summary>True when two shortcuts mean the same key combination.</summary>
    public static bool Same(Shortcut? a, Shortcut? b)
    {
        if (a is null || b is null)
        {
            return false;
        }

        if (!string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return NormalizeModifiers(a.Modifiers).SequenceEqual(NormalizeModifiers(b.Modifiers));
    }

    private static string[] NormalizeModifiers(string modifiers)
    {
        return modifiers
            .Split('+', ',', ' ')
            .Select(p => p.Trim().ToLowerInvariant())
            .Select(p => p switch
            {
                "control" => "ctrl",
                "option" => "alt",
                "meta" or "super" => "win",
                _ => p
            })
            .Where(p => p.Length > 0)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
    }
}
