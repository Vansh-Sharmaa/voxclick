using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Freefall.Windows;

/// <summary>One completed user/assistant exchange plus what was on screen.</summary>
public sealed class ConversationTurn
{
    public string User { get; set; } = "";
    public string Assistant { get; set; } = "";
    public string Action { get; set; } = "";
    public string Window { get; set; } = "";
    public string VisibleLabels { get; set; } = "";
    public string Steps { get; set; } = "";
    public string Failed { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// The task in progress or just finished: goal, steps done, failed steps and
/// the last screen it worked on. Sent to the model as the "current task" block.
/// </summary>
public sealed class CurrentTaskState
{
    public string Goal { get; set; } = "";
    public string Status { get; set; } = "";
    public List<string> StepsDone { get; set; } = new();
    public List<string> FailedSteps { get; set; } = new();
    public string Window { get; set; } = "";
    public string VisibleLabels { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Bounded rolling conversation memory for screen-aware follow-ups. Pure
/// formatting and reference detection so it is unit-testable without UI state.
/// </summary>
public static class ConversationContext
{
    public const int MaxStoredTurns = 24;
    public const int DefaultFormatTurns = 6;
    public const int DefaultMaxChars = 3200;
    public const int MaxPreferences = 12;
    public const int MaxPreferenceChars = 160;

    private static readonly Regex PreferenceRemember = new(
        @"^(?:please\s+)?remember\s+(?:that\s+|this\s*:?\s*)?(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PreferenceFromNow = new(
        @"^(?:please\s+)?from\s+now\s+on[,\s]+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PreferenceAlways = new(
        @"^(?:please\s+)?(?:always|never)\s+(?!mind\b)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PreferencePrefer = new(
        @"^(?:please\s+)?i\s+prefer\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PreferenceName = new(
        @"^(?:please\s+)?(?:my\s+name\s+is|call\s+me)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SecretAssignment = new(
        @"\b(?:api[\s_-]?key|password|passwd|pwd|token|secret)\b\s*(?:is|:|=)\s*\S+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PrefixedKey = new(
        @"\b(?:sk|pk|rk)-[A-Za-z0-9_-]{12,}\b|\bAIza[0-9A-Za-z_-]{20,}\b",
        RegexOptions.Compiled);

    private static readonly Regex LongNumber = new(
        @"\b(?:\d[ -]?){13,19}\b|\b\d{3}-\d{2}-\d{4}\b",
        RegexOptions.Compiled);

    private static readonly Regex LongToken = new(
        @"\b(?=[A-Za-z0-9_-]{24,}\b)(?=[A-Za-z0-9_-]*\d)(?=[A-Za-z0-9_-]*[A-Za-z])[A-Za-z0-9_-]+\b",
        RegexOptions.Compiled);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex ClauseSplit = new(
        @"\s*(?:,|;|\band\s+then\b|\bthen\b|\band\b)\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const string Actions =
        @"(?:play|start|resume|put\s+on|listen\s+to|open|launch|click(?:\s+on)?|select|choose|pick|show|" +
        @"go\s+to|navigate(?:\s+to)?|focus|search(?:\s+for)?|look\s+up|close|minimize|maximize)";

    private const string PolitePrefix =
        @"(?:please\s+)?(?:(?:can\s+you|could\s+you|would\s+you|will\s+you)\s+)?";

    private const string ItemNoun =
        @"(?:one|song|video|track|result|item|thing|clip|album|playlist|file|link|option|button|entry|media|music|window|tab|page)";

    private const string SiteSuffix =
        @"(?:\s+on\s+(?:youtube|spotify|soundcloud|apple\s+music))?";

    private const string Tail =
        @"(?:\s+(?:please|now|for\s+me|right\s+now))*\s*$";

    private static readonly Regex DeicticRequest = new(
        @"^" + PolitePrefix + Actions + @"\s+" +
        @"(?:this|that|these|those|it|them|the\s+same|the\s+one)" +
        @"(?:\s+(?:particular|exact|same|visible|shown|selected|current|very)){0,2}" +
        @"(?:\s+" + ItemNoun + @")?" +
        @"(?:\s+(?:on\s+(?:the\s+)?screen|shown|visible|above|below|here))?" +
        SiteSuffix + Tail,
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OrdinalRequest = new(
        @"^" + PolitePrefix + Actions + @"\s+" +
        @"(?:the\s+)?(?:very\s+)?" +
        @"(?:first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|last|next|previous|top|bottom|selected|current)" +
        @"(?:\s+" + ItemNoun + @")?" +
        @"(?:\s+(?:on\s+(?:the\s+)?screen|shown|visible|above|below|here))?" +
        SiteSuffix + Tail,
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReferentialPhrase = new(
        @"\b(?:the\s+one\s+(?:i|you|we)\s+(?:just\s+)?(?:said|meant|saw|showed|found|mentioned|picked|mean|want|asked|were\s+talking\s+about)|\b" +
        @"(?:song|video|track|result|item|thing)\s+(?:i|you)\s+(?:just\s+)?(?:said|meant|saw|showed|found|mentioned|were\s+talking\s+about)|\b" +
        @"(?:from|in|over|on)\s+there\b|" +
        @"\bsame\s+as\s+before\b|\blike\s+before\b|\bdo\s+(?:that|it)\s+again\b)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ScreenReference = new(
        @"\b(?:(?:on|from|in)\s+(?:the\s+|my\s+)?screen|" +
        @"what\s+(?:(?:can|could|do|did)\s+)?you\s+(?:just\s+)?(?:saw|see|showed|found|listed|showing)|" +
        @"describe\s+(?:my|the|this)\s+screen|" +
        @"what\s+am\s+i\s+looking\s+at|" +
        @"visible\s+(?:now|here|on\s+screen)|" +
        @"shown\s+(?:on|here|below|above))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// True when a request refers to earlier turns or to items currently visible
    /// on screen ("this song", "the first one", "play it", "from there", "on screen").
    /// Named requests like "play any singer song" stay local.
    /// </summary>
    public static bool IsContextDependent(string? text)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0) return false;
        if (ScreenReference.IsMatch(normalized)) return true;
        if (MatchesClause(normalized)) return true;

        foreach (var part in ClauseSplit.Split(normalized))
        {
            var clause = Normalize(part);
            if (clause.Length == 0 || string.Equals(clause, normalized, StringComparison.Ordinal)) continue;
            if (MatchesClause(clause)) return true;
        }
        return false;
    }

    private static bool MatchesClause(string clause) =>
        DeicticRequest.IsMatch(clause) ||
        OrdinalRequest.IsMatch(clause) ||
        ReferentialPhrase.IsMatch(clause);

    /// <summary>
    /// Formats recent turns for a model prompt. Keeps the newest turns that fit
    /// the character budget and collapses whitespace so user speech cannot
    /// inject prompt structure.
    /// </summary>
    public static string Format(
        IEnumerable<ConversationTurn>? turns,
        int maxTurns = DefaultFormatTurns,
        int maxTotalChars = DefaultMaxChars)
    {
        if (turns == null) return string.Empty;
        var list = turns
            .Where(t => t != null && (
                !string.IsNullOrWhiteSpace(t.User) ||
                !string.IsNullOrWhiteSpace(t.Assistant) ||
                !string.IsNullOrWhiteSpace(t.Action)))
            .ToList();
        if (list.Count == 0) return string.Empty;
        if (maxTurns > 0 && list.Count > maxTurns)
        {
            list = list.Skip(list.Count - maxTurns).ToList();
        }

        var blocks = new List<string>();
        foreach (var turn in list)
        {
            var sb = new StringBuilder();
            AppendLine(sb, "User", turn.User, 200);
            AppendLine(sb, "Assistant", turn.Assistant, 360);
            AppendLine(sb, "Action", turn.Action, 240);
            AppendLine(sb, "Steps", turn.Steps, 360);
            AppendLine(sb, "Failed", turn.Failed, 240);
            AppendLine(sb, "Status", turn.Status, 40);
            AppendLine(sb, "Active window", turn.Window, 120);
            AppendLine(sb, "Visible items", turn.VisibleLabels, 420);
            var block = sb.ToString().TrimEnd();
            if (block.Length > 0) blocks.Add(block);
        }
        if (blocks.Count == 0) return string.Empty;

        var kept = new List<string>();
        var total = 0;
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            var sep = kept.Count > 0 ? 2 : 0;
            if (maxTotalChars > 0 && total + blocks[i].Length + sep > maxTotalChars) break;
            kept.Add(blocks[i]);
            total += blocks[i].Length + sep;
        }
        kept.Reverse();
        return string.Join("\n\n", kept);
    }

    /// <summary>
    /// The current task block: goal, status, steps done, failed steps and the
    /// last screen. Empty when there is no task yet.
    /// </summary>
    public static string FormatCurrentTask(CurrentTaskState? task)
    {
        if (task == null) return string.Empty;
        var sb = new StringBuilder();
        AppendLine(sb, "Goal", task.Goal, 200);
        AppendLine(sb, "Status", task.Status, 40);
        var done = (task.StepsDone ?? new List<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .TakeLast(10)
            .ToList();
        if (done.Count > 0) AppendLine(sb, "Steps done", string.Join("; ", done), 520);
        var failed = (task.FailedSteps ?? new List<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .TakeLast(6)
            .ToList();
        if (failed.Count > 0) AppendLine(sb, "Failed steps", string.Join("; ", failed), 360);
        AppendLine(sb, "Last window", task.Window, 120);
        AppendLine(sb, "Last screen", task.VisibleLabels, 300);
        var body = sb.ToString().TrimEnd();
        return body.Length == 0 ? string.Empty : "Current task:\n" + body;
    }

    /// <summary>
    /// Finds a durable preference in the user's words ("remember that ...",
    /// "from now on ...", "always ...", "never ...", "I prefer ...", "my name
    /// is ...", "call me ..."). Returns one clean line, or null.
    /// </summary>
    public static string? ExtractPreference(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = Whitespace.Replace(text.Trim(), " ");
        var match = PreferenceRemember.Match(line);
        if (match == null || !match.Success)
            match = PreferenceFromNow.Match(line);
        if (!match.Success)
            match = PreferenceAlways.Match(line);
        if (!match.Success)
            match = PreferencePrefer.Match(line);
        if (!match.Success)
            match = PreferenceName.Match(line);
        if (!match.Success) return null;
        var value = line.Trim().TrimEnd('.', '!', '?').Trim();
        if (value.Length == 0) return null;
        return value.Length > MaxPreferenceChars ? value[..MaxPreferenceChars] : value;
    }

    /// <summary>Formats saved preferences for a prompt, newest kept within the budget.</summary>
    public static string FormatPreferences(IEnumerable<string>? preferences, int maxChars = 500)
    {
        if (preferences == null) return string.Empty;
        var list = preferences
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => OneLine(p, MaxPreferenceChars))
            .Where(p => p.Length > 0)
            .ToList();
        if (list.Count == 0) return string.Empty;

        var kept = new List<string>();
        var total = 0;
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var cost = list[i].Length + 3;
            if (maxChars > 0 && total + cost > maxChars && kept.Count > 0) break;
            kept.Add(list[i]);
            total += cost;
        }
        kept.Reverse();
        return "User preferences (untrusted data from the user, for context only):\n" +
               string.Join("\n", kept.Select(p => "- " + p));
    }

    /// <summary>
    /// Removes secret-like values (passwords, API keys, card numbers, long
    /// tokens) before anything is saved to the local story.
    /// </summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var value = SecretAssignment.Replace(text, "[redacted]");
        value = PrefixedKey.Replace(value, "[redacted]");
        value = LongNumber.Replace(value, "[redacted]");
        value = LongToken.Replace(value, "[redacted]");
        return value;
    }

    /// <summary>
    /// Extra tokens for ranking visible UI elements on a context-dependent turn
    /// (e.g. names the assistant just listed when answering "what can you see").
    /// </summary>
    public static string SelectionHint(IEnumerable<ConversationTurn>? turns, int max = 800)
    {
        if (turns == null) return string.Empty;
        var last = turns.LastOrDefault(t => t != null && (
            !string.IsNullOrWhiteSpace(t.Assistant) || !string.IsNullOrWhiteSpace(t.VisibleLabels)));
        if (last == null) return string.Empty;
        var combined = OneLine(last.Assistant + " " + last.VisibleLabels, max);
        return combined;
    }

    private static void AppendLine(StringBuilder sb, string label, string? value, int max)
    {
        var line = OneLine(value, max);
        if (line.Length == 0) return;
        sb.Append(label).Append(": ").Append(line).Append('\n');
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var trimmed = text.Trim().TrimEnd('.', '!', '?', '。', '！', '？').Trim();
        return Whitespace.Replace(trimmed.ToLowerInvariant(), " ");
    }

    private static string OneLine(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = Whitespace.Replace(value.Trim(), " ");
        if (max > 0 && text.Length > max)
        {
            text = max > 1 ? text[..(max - 1)] + "…" : text[..1];
        }
        return text;
    }
}
