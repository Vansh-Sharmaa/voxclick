using System;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

/// <summary>
/// Deterministic zero-latency dictation formatting (Exact / Clean) and spoken
/// undo detection ("scratch that" / "undo that").
/// </summary>
public static partial class DictationFormatter
{
    public static bool IsScratchThat(string? text)
    {
        var norm = (text ?? string.Empty).Trim().TrimEnd('.', '!', '?', ',', ';').ToLowerInvariant();
        return norm is "scratch that" or "undo that" or "delete that";
    }

    public static string Format(string? text, string style)
    {
        var raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0) return string.Empty;
        if (string.Equals(style, "Exact", StringComparison.OrdinalIgnoreCase)) return raw;

        // Clean mode: remove common filler words and normalize punctuation/capitalization.
        var cleaned = FillerRegex().Replace(raw, " ");
        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();
        if (cleaned.Length == 0) return string.Empty;

        if (char.IsLower(cleaned[0]))
        {
            cleaned = char.ToUpper(cleaned[0]) + cleaned[1..];
        }
        if (cleaned[^1] is not ('.' or '!' or '?' or ',' or ';'))
        {
            cleaned += ".";
        }
        return cleaned;
    }

    [GeneratedRegex(@"\b(?:um+|uh+|er+|ah+|you know|i mean)\b[,\s]*", RegexOptions.IgnoreCase)]
    private static partial Regex FillerRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();
}
