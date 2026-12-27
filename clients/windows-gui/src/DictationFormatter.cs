using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

/// <summary>
/// Deterministic zero-latency dictation formatting (Exact / Clean / Polished),
/// personal dictionary replacement, snippet expansion, and spoken undo detection.
/// </summary>
public static partial class DictationFormatter
{
    public static bool IsScratchThat(string? text)
    {
        var norm = (text ?? string.Empty).Trim().TrimEnd('.', '!', '?', ',', ';').ToLowerInvariant();
        return norm is "scratch that" or "undo that" or "delete that";
    }

    public static string Format(
        string? text,
        string style,
        IReadOnlyDictionary<string, string>? dictionary = null,
        IReadOnlyDictionary<string, string>? snippets = null)
    {
        var raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0) return string.Empty;

        // 1. Snippet expansion (if the spoken phrase matches a saved snippet trigger)
        if (snippets != null && snippets.Count > 0)
        {
            var trigger = raw.TrimEnd('.', '!', '?', ',', ';');
            if (snippets.TryGetValue(trigger, out var expanded) && !string.IsNullOrWhiteSpace(expanded))
            {
                return expanded.Trim();
            }
        }

        if (string.Equals(style, "Exact", StringComparison.OrdinalIgnoreCase))
        {
            return ApplyDictionary(raw, dictionary);
        }

        // 2. Clean mode: remove common filler words and normalize punctuation/capitalization.
        var cleaned = FillerRegex().Replace(raw, " ");
        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();
        if (cleaned.Length == 0) return string.Empty;

        cleaned = ApplyDictionary(cleaned, dictionary);

        // 3. Polished mode: fix standalone "i" & common missing apostrophes.
        if (string.Equals(style, "Polished", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = StandaloneIRegex().Replace(cleaned, "I");
            cleaned = PolishContractions(cleaned);
        }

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

    private static string ApplyDictionary(string input, IReadOnlyDictionary<string, string>? dictionary)
    {
        if (dictionary == null || dictionary.Count == 0) return input;
        var result = input;
        foreach (var kv in dictionary)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
            var pattern = $@"\b{Regex.Escape(kv.Key.Trim())}\b";
            result = Regex.Replace(result, pattern, kv.Value, RegexOptions.IgnoreCase);
        }
        return result;
    }

    private static string PolishContractions(string text)
    {
        text = Regex.Replace(text, @"\bim\b", "I'm", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bive\b", "I've", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bill\b", "I'll", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bdont\b", "don't", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bcant\b", "can't", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bwont\b", "won't", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bdidnt\b", "didn't", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bisnt\b", "isn't", RegexOptions.IgnoreCase);
        return text;
    }

    [GeneratedRegex(@"\b(?:um+|uh+|er+|ah+|you know|i mean)\b[,\s]*", RegexOptions.IgnoreCase)]
    private static partial Regex FillerRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\bi\b")]
    private static partial Regex StandaloneIRegex();
}
