using System;
using System.Globalization;
using System.Text;

namespace VoxClick.Windows;

public enum HudState
{
    Listening,
    Thinking,
    Acting,
    Done,
    NeedsPermission,
    Error,
    Answer,
}

public readonly record struct HudStateSpec(
    string Label,
    string Hint,
    bool ShowWaveform,
    int LingerMs);

/// <summary>
/// Pure presentation rules for the top-center voice HUD: geometry constants,
/// state copy, emoji stripping and height estimation. Kept free of XAML types
/// so the HUD behavior can be unit-tested without creating a window.
/// </summary>
public static class HudPresentation
{
    public const int WindowWidthDip = 560;
    public const int CapsuleMaxWidthDip = 520;
    public const int CapsuleMinWidthDip = 360;
    public const int MinHeightDip = 84;
    public const int MaxHeightDip = 330;
    public const int TopOffsetDip = 12;

    public const int DoneLingerMs = 1600;
    public const int ErrorLingerMs = 6000;

    public static HudStateSpec Spec(HudState state) => state switch
    {
        HudState.Listening => new(Loc.Get("voice.listening"), Loc.Get("voice.release"), true, 0),
        HudState.Thinking => new(Loc.Get("voice.thinking"), "", false, 0),
        HudState.Acting => new(Loc.Get("voice.acting"), Loc.Get("voice.stopHint"), false, 0),
        HudState.Done => new(Loc.Get("common.done"), "", false, DoneLingerMs),
        HudState.NeedsPermission => new(Loc.Get("commandbox.permissionNeeded"), "", false, 0),
        HudState.Error => new(Loc.Get("common.error"), "", false, ErrorLingerMs),
        HudState.Answer => new(Loc.Get("voice.answer"), "", false, 0),
        _ => new(Loc.Get("voice.title"), "", false, 0),
    };

    public static int LingerMs(HudState state) => Spec(state).LingerMs;

    /// <summary>Removes emoji and symbol prefixes such as "⚡", "⚠" and "💬" from status headers.</summary>
    public static string SanitizeHeader(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return string.Empty;
        var builder = new StringBuilder(header.Length);
        foreach (var c in header)
        {
            if (char.IsSurrogate(c)) continue;
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.OtherSymbol or UnicodeCategory.Format or UnicodeCategory.ModifierSymbol)
            {
                continue;
            }
            builder.Append(c);
        }

        return string.Join(' ', builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    public static HudState InferState(string? header, string? message)
    {
        var raw = header ?? string.Empty;
        var clean = SanitizeHeader(raw);
        var msg = (message ?? string.Empty).Trim();

        if (raw.Contains("💬", StringComparison.Ordinal) || clean.Contains("Answer", StringComparison.OrdinalIgnoreCase))
        {
            return HudState.Answer;
        }

        if (clean.Contains("Confirm", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("approval", StringComparison.OrdinalIgnoreCase))
        {
            return HudState.NeedsPermission;
        }

        if (clean.Contains("Dry run", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("Guide mode", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return HudState.Answer;
        }

        if (clean.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("Stuck", StringComparison.OrdinalIgnoreCase) ||
            IsErrorText(msg))
        {
            return HudState.Error;
        }

        if (raw.Contains("🎤", StringComparison.Ordinal) || clean.Contains("Listening", StringComparison.OrdinalIgnoreCase) ||
            msg.StartsWith("Listening", StringComparison.OrdinalIgnoreCase))
        {
            return HudState.Listening;
        }

        if (clean.Contains("Thinking", StringComparison.OrdinalIgnoreCase) ||
            msg.StartsWith("Thinking", StringComparison.OrdinalIgnoreCase))
        {
            return HudState.Thinking;
        }

        if (IsDoneText(msg))
        {
            return HudState.Done;
        }

        return HudState.Acting;
    }

    public static string ResolveLabel(HudState state, string? header)
    {
        var clean = SanitizeHeader(header);
        if (clean.Length == 0) return Spec(state).Label;
        if (clean.Equals("VoxClick", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("Error", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("Done", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("Confirm", StringComparison.OrdinalIgnoreCase))
        {
            return Spec(state).Label;
        }

        return clean;
    }

    public static bool IsDoneText(string? message)
    {
        var text = (message ?? string.Empty).Trim();
        if (text.Length == 0) return false;
        return text.StartsWith("Opened ", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Focused ", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Clicked ", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Scrolled ", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Pressed ", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Typed ", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Done", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Finished", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsErrorText(string? message)
    {
        var text = (message ?? string.Empty).Trim();
        if (text.Length == 0) return false;
        return text.StartsWith("Could not", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("No ", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Command error", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("AI Error", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Microphone", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Didn't", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("The model", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("The same action", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("disconnected", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Estimated window height for a HUD state with optional body text.</summary>
    public static int EstimateHeightDip(HudState state, string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return MinHeightDip;
        var normalized = body!.Replace("\r\n", "\n").Replace('\r', '\n');
        var charsPerLine = state == HudState.Answer ? 48 : 52;
        var lines = 0;
        foreach (var line in normalized.Split('\n'))
        {
            var length = Math.Max(1, line.Length);
            lines += Math.Max(1, (int)Math.Ceiling(length / (double)charsPerLine));
        }

        var maxLines = state == HudState.Answer ? 12 : 6;
        lines = Math.Min(lines, maxLines);
        var height = 70 + lines * 20;
        return Math.Clamp(height, MinHeightDip, MaxHeightDip);
    }
}
