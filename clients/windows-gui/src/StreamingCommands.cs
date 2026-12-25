using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

public enum VoiceSignalKind
{
    /// <summary>A concrete command that should execute now (local or final remainder).</summary>
    Command,
    /// <summary>A still-growing non-local remainder: plan speculatively, do not commit.</summary>
    Speculative,
    /// <summary>The final remainder of the utterance for the model/planner.</summary>
    FinalTask,
}

/// <summary>One signal emitted by the live voice session in spoken order.</summary>
public sealed class VoicePlanSignal
{
    public string UtteranceId { get; init; } = "";
    public VoiceSignalKind Kind { get; init; }
    public string Text { get; init; } = "";
    public int Revision { get; init; }
    public bool IsFinal { get; init; }
}

/// <summary>One actionable piece of a spoken phrase ("open notepad", "click send", ...).</summary>
public sealed class VoiceSegment
{
    public string Text { get; init; } = "";
    /// <summary>True when the segment is a simple local command that can run without a model.</summary>
    public bool Local { get; init; }
    public string Intent { get; init; } = "";
    public string Target { get; init; } = "";
}

/// <summary>
/// Pure text logic for the live (streaming) voice session. Speech arrives as a
/// growing hypothesis while the user is still talking and as a final result
/// when the recognizer closes the phrase; this class decides which complete
/// local commands can be executed right now and which trailing text should be
/// handed to the vision/engine pipeline as a whole.
/// </summary>
public static class StreamingCommandExtractor
{
    private static readonly Regex SeparatorPattern = new(
        @"\s*(?:,\s*|;\s*|\s+and\s+then\s+|\s+and\s+|\s+then\s+|\s+after\s+that\s+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NormalizePattern = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    private static readonly Regex OpenHypothesisPattern = new(
        @"^(?:open|launch|start)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Returns a complete "open &lt;target&gt;" command from a still-growing
    /// hypothesis when the target already resolves strongly to an indexed app
    /// ("open brave" → Brave Browser), so the app launches immediately without
    /// waiting for the rest of the sentence. Returns null when the hypothesis
    /// has a separator (closed-chunk logic handles those), when the target is
    /// too short to be reliable, or when no app matches well.
    /// </summary>
    public static string? ReadyAppOpen(string? hypothesis, Func<string, int> appMatchScore)
    {
        var trimmed = (hypothesis ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;

        var chunks = SplitWithPositions(trimmed, out var endsWithSeparator);
        if (endsWithSeparator || chunks.Count != 1) return null;

        var match = OpenHypothesisPattern.Match(trimmed);
        if (!match.Success) return null;

        var target = match.Groups[1].Value.Trim();
        if (target.Length < 3) return null;
        return appMatchScore(target) >= 80 ? trimmed : null;
    }

    private static readonly HashSet<string> SafeEarlyPressKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "media_play_pause", "media_next", "media_prev", "media_stop",
        "volume_mute", "volume_up", "volume_down",
        "win+up", "win+down", "win+left", "win+right", "win+d", "win+tab",
        "alt+tab", "ctrl+t", "f5", "f11",
    };

    /// <summary>
    /// Returns a single complete, safe local command from an open hypothesis
    /// ("scroll down", "mute", "next track"). Callers still require it to be
    /// stable across partial snapshots before firing. Risky or greedy intents
    /// (click, type, arbitrary keys, personal phrases, app/file opens) stay on
    /// the final transcript so a growing phrase cannot trigger the wrong action.
    /// </summary>
    public static string? ReadyLocalCommand(
        string? hypothesis,
        IReadOnlyList<string> executed,
        Func<string, RouteDecision> route)
    {
        var trimmed = (hypothesis ?? string.Empty).Trim().TrimEnd('.', '!', '?', '。', '？', '！');
        if (trimmed.Length == 0) return null;
        if (trimmed.StartsWith("type ", StringComparison.OrdinalIgnoreCase)) return null;

        var chunks = SplitWithPositions(trimmed, out var endsWithSeparator);
        if (endsWithSeparator || chunks.Count != 1) return null;
        if (executed != null && executed.Any(e => SameSpokenText(e, trimmed))) return null;

        var decision = route(trimmed);
        return IsSafeEarlyLocal(decision) ? trimmed : null;
    }

    /// <summary>True for local intents that are safe to run from a partial.</summary>
    public static bool IsSafeEarlyLocal(RouteDecision? decision)
    {
        if (decision == null || decision.Kind != RouteKind.Local) return false;
        if (decision.Intent == "scroll" || decision.Intent == "stop") return true;
        return decision.Intent == "press" && SafeEarlyPressKeys.Contains(decision.Target ?? "");
    }

    private static List<(string Text, int Start)> SplitWithPositions(string text, out bool endsWithSeparator)
    {
        // The trailing space lets "open notepad and" match the " and " separator
        // so the completed chunk before the conjunction is recognized as closed.
        var work = text + " ";
        var chunks = new List<(string, int)>();
        var pos = 0;
        var lastSepEnd = -1;
        foreach (Match m in SeparatorPattern.Matches(work))
        {
            var raw = work.Substring(pos, m.Index - pos);
            var trimmed = raw.Trim();
            if (trimmed.Length > 0)
            {
                var leading = raw.Length - raw.TrimStart().Length;
                chunks.Add((trimmed, pos + leading));
            }
            pos = m.Index + m.Length;
            lastSepEnd = pos;
        }

        var tailRaw = work.Substring(pos);
        var tail = tailRaw.Trim();
        if (tail.Length > 0)
        {
            var leading = tailRaw.Length - tailRaw.TrimStart().Length;
            chunks.Add((tail, pos + leading));
        }

        endsWithSeparator = chunks.Count > 0 && lastSepEnd == work.Length;
        return chunks;
    }

    /// <summary>
    /// Splits a final phrase into executable segments. Leading simple local
    /// commands become separate segments; the first non-local piece (and
    /// everything after it) stays together as one task for the model.
    /// </summary>
    public static List<VoiceSegment> SplitSegments(string? text, Func<string, RouteDecision> route)
    {
        var segments = new List<VoiceSegment>();
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0) return segments;

        // "type ..." payloads can legitimately contain "and" ("type salt and
        // pepper"): only split after a type chunk when the next chunk is an
        // unambiguous local command ("type hello and click send").
        if (trimmed.StartsWith("type ", StringComparison.OrdinalIgnoreCase))
        {
            var probe = SplitWithPositions(trimmed, out _);
            var nextIsLocalCommand = probe.Count >= 2 &&
                                     route(probe[1].Text) is { Kind: RouteKind.Local, Intent: not "type" };
            if (!nextIsLocalCommand)
            {
                var whole = route(trimmed);
                segments.Add(new VoiceSegment
                {
                    Text = trimmed,
                    Local = whole.Kind == RouteKind.Local,
                    Intent = whole.Intent,
                    Target = whole.Target,
                });
                return segments;
            }
        }

        var chunks = SplitWithPositions(trimmed, out _);
        if (chunks.Count == 0) return segments;

        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i].Text;
            var decision = route(chunk);

            if (decision.Kind == RouteKind.Local && decision.Intent != "type")
            {
                segments.Add(new VoiceSegment
                {
                    Text = chunk,
                    Local = true,
                    Intent = decision.Intent,
                    Target = decision.Target,
                });
                continue;
            }

            if (decision.Kind == RouteKind.Local && decision.Intent == "type")
            {
                if (i == chunks.Count - 1)
                {
                    segments.Add(new VoiceSegment
                    {
                        Text = chunk,
                        Local = true,
                        Intent = decision.Intent,
                        Target = decision.Target,
                    });
                    break;
                }

                var next = route(chunks[i + 1].Text);
                if (next.Kind == RouteKind.Local && next.Intent != "type")
                {
                    segments.Add(new VoiceSegment
                    {
                        Text = chunk,
                        Local = true,
                        Intent = decision.Intent,
                        Target = decision.Target,
                    });
                    continue;
                }
            }

            // First non-local chunk: keep the rest of the phrase intact so the
            // model sees the original wording.
            var remainder = trimmed.Substring(chunks[i].Start).Trim();
            segments.Add(new VoiceSegment
            {
                Text = remainder,
                Local = false,
                Intent = decision.Intent,
                Target = decision.Target,
            });
            break;
        }

        return segments;
    }

    /// <summary>
    /// Returns complete local commands that can fire from a partial
    /// hypothesis while the user is still speaking. Only chunks that are
    /// followed by a separator (or the end of a phrase that ended on one) are
    /// considered closed; the still-growing last chunk never fires early, so
    /// "open note" cannot launch the wrong app before "open notepad" is done.
    /// </summary>
    public static List<string> CommandsFromHypothesis(
        string? hypothesis,
        IReadOnlyList<string> executed,
        Func<string, RouteDecision> route)
    {
        var commands = new List<string>();
        var trimmed = (hypothesis ?? string.Empty).Trim();
        if (trimmed.Length == 0) return commands;
        if (trimmed.StartsWith("type ", StringComparison.OrdinalIgnoreCase)) return commands;

        var chunks = SplitWithPositions(trimmed, out var endsWithSeparator);
        var closedCount = endsWithSeparator ? chunks.Count : chunks.Count - 1;
        if (closedCount <= 0) return commands;

        var skip = Math.Min(executed.Count, closedCount);
        for (var i = skip; i < closedCount; i++)
        {
            var chunk = chunks[i].Text;
            var decision = route(chunk);
            if (decision.Kind != RouteKind.Local || decision.Intent == "type")
            {
                // Non-local text stays with the final result; don't jump ahead.
                break;
            }
            commands.Add(chunk);
        }

        return commands;
    }

    /// <summary>Minimum length before a growing non-local remainder is worth a speculative plan call.</summary>
    public const int MinSpeculativeChars = 8;

    /// <summary>
    /// Returns the still-growing tail after the leading local commands (the
    /// first non-local chunk and everything after it), so a speculative model
    /// call can start before the final transcript arrives. Returns null when
    /// the remainder is empty, too short, or entirely local.
    /// </summary>
    public static string? RemainingTaskFromHypothesis(
        string? hypothesis,
        IReadOnlyList<string> executed,
        Func<string, RouteDecision> route)
    {
        var trimmed = (hypothesis ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;

        var chunks = SplitWithPositions(trimmed, out _);
        if (chunks.Count == 0) return null;

        var start = 0;
        while (start < chunks.Count && start < executed.Count &&
               SameSpokenText(chunks[start].Text, executed[start]))
        {
            start++;
        }
        if (start < executed.Count)
        {
            start = Math.Min(executed.Count, chunks.Count);
        }

        for (var i = start; i < chunks.Count; i++)
        {
            var chunk = chunks[i].Text;
            var decision = route(chunk);
            // Local chunks (opens/search/play/type) are executed directly;
            // the first non-local chunk starts the remainder that needs a plan.
            if (decision.Kind == RouteKind.Local) continue;

            var remainder = trimmed.Substring(chunks[i].Start).Trim();
            return remainder.Length >= MinSpeculativeChars ? remainder : null;
        }

        return null;
    }

    /// <summary>
    /// Segments from the final recognizer result, dropping leading commands
    /// that were already fired from hypotheses.
    /// </summary>
    public static List<VoiceSegment> SegmentsFromFinal(
        string? finalText,
        IReadOnlyList<string> executed,
        Func<string, RouteDecision> route)
    {
        var segments = SplitSegments(finalText, route);
        if (segments.Count == 0 || executed.Count == 0) return segments;

        var skip = 0;
        while (skip < segments.Count && skip < executed.Count &&
               SameSpokenText(segments[skip].Text, executed[skip]))
        {
            skip++;
        }
        // Hypotheses come from the same utterance; if wording shifted slightly
        // the count still tells us how many leading segments already ran.
        if (skip < executed.Count && skip < segments.Count)
        {
            skip = Math.Min(executed.Count, segments.Count);
        }

        return skip == 0 ? segments : segments.GetRange(skip, segments.Count - skip);
    }

    private static bool SameSpokenText(string a, string b)
    {
        var na = NormalizePattern.Replace((a ?? string.Empty).ToLowerInvariant(), "");
        var nb = NormalizePattern.Replace((b ?? string.Empty).ToLowerInvariant(), "");
        if (na.Length == 0 || nb.Length == 0) return false;
        return na == nb || na.Contains(nb, StringComparison.Ordinal) || nb.Contains(na, StringComparison.Ordinal);
    }
}
