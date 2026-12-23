using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VoxClick.Windows;

/// <summary>
/// Yes/no answers to an approval dialog. Only short, unambiguous replies are
/// accepted so a sentence like "yes but wait, what is this?" stays a new task.
/// </summary>
internal static class ConfirmPhrase
{
    private static readonly HashSet<string> Yes = new(StringComparer.OrdinalIgnoreCase)
    {
        "yes", "yeah", "yep", "yup", "sure", "ok", "okay", "allow", "approve", "approved",
        "confirm", "confirmed", "haan", "han", "ji", "ji haan", "bilkul", "si", "sí", "oui",
        "yes please", "yes do it", "yes sure", "go ahead", "go for it", "do it", "approve it",
        "allow it", "sure thing", "of course", "please do", "ok do it", "okay do it",
        "yes go ahead", "yes go for it", "yes allow", "yes approve",
    };

    private static readonly HashSet<string> No = new(StringComparer.OrdinalIgnoreCase)
    {
        "no", "nope", "nah", "nahi", "nahin", "cancel", "cancelled", "canceled", "deny",
        "denied", "reject", "rejected", "mat karo", "non", "nein", "don't", "dont",
        "do not", "no thanks", "no thank you", "cancel it", "reject it", "deny it",
        "never mind", "nevermind", "do not do it", "don't do it", "dont do it",
        "stop it", "no way",
    };

    public static bool TryParse(string? text, out bool accept)
    {
        accept = false;
        var norm = Normalize(text);
        if (norm.Length == 0) return false;
        if (Yes.Contains(norm))
        {
            accept = true;
            return true;
        }
        if (No.Contains(norm))
        {
            return true;
        }
        if (norm.StartsWith("please ", StringComparison.Ordinal))
        {
            return TryParse(norm["please ".Length..], out accept);
        }
        return false;
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch == '\'' ? ch : ' ');
        }
        var words = builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = string.Join(' ', words);
        return result.Length > 48 || words.Length > 5 ? string.Empty : result;
    }
}
