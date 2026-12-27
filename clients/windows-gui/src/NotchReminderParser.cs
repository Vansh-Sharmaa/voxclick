using System;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

public readonly record struct ParsedReminder(DateTimeOffset DueAt, string Title);

/// <summary>
/// Parses natural-language voice reminders such as
/// "remind me in 10 minutes to stretch" or "remind me at 6:30 pm to call Mom".
/// </summary>
public static partial class NotchReminderParser
{
    public static bool TryParse(string? input, DateTimeOffset now, out ParsedReminder reminder)
    {
        reminder = default;
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0) return false;

        // "remind me in <N> <unit> [to <title>]"
        var rel = RelativeRegex().Match(text);
        if (rel.Success && int.TryParse(rel.Groups[1].Value, out var amount) && amount > 0)
        {
            var unit = rel.Groups[2].Value.ToLowerInvariant();
            var span = unit.StartsWith('h')
                ? TimeSpan.FromHours(amount)
                : (unit.StartsWith('m') ? TimeSpan.FromMinutes(amount) : TimeSpan.FromSeconds(amount));
            var title = CleanTitle(rel.Groups[3].Value);
            reminder = new ParsedReminder(now.Add(span), title.Length > 0 ? title : "Reminder");
            return true;
        }

        // "remind me at <H>[:<MM>] [am|pm] [to <title>]"
        var abs = AbsoluteRegex().Match(text);
        if (abs.Success && int.TryParse(abs.Groups[1].Value, out var hour) && hour is >= 1 and <= 23)
        {
            var minute = abs.Groups[2].Success && int.TryParse(abs.Groups[2].Value, out var m) ? Math.Clamp(m, 0, 59) : 0;
            var ampm = abs.Groups[3].Value.ToLowerInvariant();
            if (ampm == "pm" && hour < 12) hour += 12;
            else if (ampm == "am" && hour == 12) hour = 0;

            var due = new DateTimeOffset(now.Year, now.Month, now.Day, hour, minute, 0, now.Offset);
            if (due <= now) due = due.AddDays(1);
            var title = CleanTitle(abs.Groups[4].Value);
            reminder = new ParsedReminder(due, title.Length > 0 ? title : "Reminder");
            return true;
        }

        return false;
    }

    private static string CleanTitle(string raw)
    {
        var t = (raw ?? string.Empty).Trim().TrimEnd('.', '!', '?');
        if (t.StartsWith("to ", StringComparison.OrdinalIgnoreCase)) t = t[3..].Trim();
        return t;
    }

    [GeneratedRegex(@"remind\s+me\s+in\s+(\d+)\s*(seconds?|secs?|minutes?|mins?|hours?|hrs?)\b(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex RelativeRegex();

    [GeneratedRegex(@"remind\s+me\s+at\s+(\d{1,2})(?::(\d{2}))?\s*(am|pm)?\b(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex AbsoluteRegex();
}
