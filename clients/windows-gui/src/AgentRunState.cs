using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VoxClick.Windows;

/// <summary>
/// Structured background state for one agent run: the goal, how it is doing,
/// completed steps, failed attempts and the last visible screen context.
/// Kept pure so the loop, story persistence and tests share one shape.
/// </summary>
public sealed class AgentRunState
{
    public const int MaxCompletedSteps = 16;
    public const int MaxFailedAttempts = 12;
    public const int DefaultPromptChars = 1400;
    public const int MaxSummaryChars = 220;

    public string Goal { get; private set; } = "";
    public string Status { get; private set; } = "running";
    public string VisibleWindow { get; private set; } = "";
    public string VisibleContext { get; private set; } = "";
    public List<string> CompletedSteps { get; } = new();
    public List<string> FailedAttempts { get; } = new();
    public int RepairsUsed { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.UtcNow;

    public void SetGoal(string? goal)
    {
        Goal = OneLine(goal, 240);
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void SetVisible(string? window, string? context)
    {
        VisibleWindow = OneLine(window, 140);
        VisibleContext = OneLine(context, 360);
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void RecordCompleted(string? summary)
    {
        var line = Clean(summary);
        if (line.Length == 0) return;
        CompletedSteps.Add(line);
        Trim(CompletedSteps, MaxCompletedSteps);
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void RecordFailed(string? summary)
    {
        var line = Clean(summary);
        if (line.Length == 0) return;
        FailedAttempts.Add(line);
        Trim(FailedAttempts, MaxFailedAttempts);
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void RecordRepair()
    {
        RepairsUsed++;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void Complete()
    {
        Status = "done";
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void Fail(string? reason)
    {
        Status = "failed";
        if (!string.IsNullOrWhiteSpace(reason)) RecordFailed(reason);
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void Cancel()
    {
        Status = "cancelled";
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Redacted copy suitable for saving in story.json.</summary>
    public CurrentTaskState ToTaskState() => new()
    {
        Goal = ConversationContext.Redact(Goal),
        Status = Status,
        StepsDone = CompletedSteps
            .Select(ConversationContext.Redact)
            .TakeLast(12)
            .ToList(),
        FailedSteps = FailedAttempts
            .Select(ConversationContext.Redact)
            .TakeLast(8)
            .ToList(),
        Window = ConversationContext.Redact(VisibleWindow),
        VisibleLabels = ConversationContext.Redact(VisibleContext),
        UpdatedAt = UpdatedAt,
    };

    /// <summary>
    /// Compact prompt block. Keeps the goal, current screen, recent failed
    /// attempts and recent completed steps within maxChars; older completed
    /// steps are dropped first and replaced by a count in the section label.
    /// </summary>
    public string CompilePrompt(int maxChars = DefaultPromptChars)
    {
        if (maxChars < 120) maxChars = 120;
        var allCompleted = CompletedSteps.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        var allFailed = FailedAttempts.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

        var header = new StringBuilder();
        AppendLine(header, "Goal", Goal, 200);
        var status = Status;
        if (RepairsUsed > 0) status += $" (repairs used: {RepairsUsed})";
        AppendLine(header, "Status", status, 80);
        AppendLine(header, "Visible window", VisibleWindow, 120);
        AppendLine(header, "Visible screen", VisibleContext, 260);

        var sections = new List<string>();
        if (header.Length > 0) sections.Add(header.ToString().TrimEnd());
        if (allFailed.Count > 0)
        {
            var keptFailed = KeepNewestWithin(
                allFailed, maxChars - CurrentLength(sections), perLine: 180, maxCount: 4);
            if (keptFailed.Count > 0)
            {
                var label = keptFailed.Count == allFailed.Count
                    ? $"Failed attempts ({allFailed.Count}):"
                    : $"Failed attempts (showing last {keptFailed.Count} of {allFailed.Count}):";
                sections.Add(label + "\n" + string.Join("\n", keptFailed.Select(l => "- " + l)));
            }
        }
        if (allCompleted.Count > 0)
        {
            var remaining = maxChars - CurrentLength(sections);
            var keptCompleted = KeepNewestWithin(
                allCompleted, remaining, perLine: 180, maxCount: 8);
            if (keptCompleted.Count > 0)
            {
                var label = keptCompleted.Count == allCompleted.Count
                    ? $"Completed steps ({allCompleted.Count}):"
                    : $"Completed steps (showing last {keptCompleted.Count} of {allCompleted.Count}):";
                sections.Add(label + "\n" + string.Join("\n", keptCompleted.Select(l => "- " + l)));
            }
        }

        var block = sections.Count > 0 ? "Background state:\n" + string.Join("\n", sections) : "";
        if (block.Length <= maxChars) return block;
        return block[..(maxChars - 1)] + "…";
    }

    private static int CurrentLength(List<string> sections)
    {
        if (sections.Count == 0) return 0;
        var length = "Background state:\n".Length;
        for (var i = 0; i < sections.Count; i++)
        {
            if (i > 0) length += 1;
            length += sections[i].Length;
        }
        return length;
    }

    private static List<string> KeepNewestWithin(
        List<string> source, int budget, int perLine, int maxCount)
    {
        var kept = new List<string>();
        if (budget <= 0) return kept;
        // Reserve a little room for the section label and bullets.
        var available = Math.Max(0, budget - 40);
        for (var i = source.Count - 1; i >= 0 && kept.Count < maxCount; i--)
        {
            var line = OneLine(source[i], perLine);
            var cost = line.Length + 3;
            if (kept.Count > 0 && cost > available) break;
            if (kept.Count == 0 && cost > available)
            {
                var room = available - 3;
                if (room < 8) break;
                line = OneLine(line, room);
                cost = line.Length + 3;
            }
            kept.Add(line);
            available -= cost;
        }
        kept.Reverse();
        return kept;
    }

    private static void AppendLine(StringBuilder sb, string label, string? value, int max)
    {
        var line = OneLine(value, max);
        if (line.Length == 0) return;
        sb.Append(label).Append(": ").Append(line).Append('\n');
    }

    private static string Clean(string? value)
        => OneLine(value, MaxSummaryChars);

    private static string OneLine(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = value.Trim();
        var sb = new StringBuilder(Math.Min(text.Length, max));
        var lastSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (lastSpace) continue;
                sb.Append(' ');
                lastSpace = true;
            }
            else
            {
                sb.Append(ch);
                lastSpace = false;
            }
            if (sb.Length >= max) break;
        }
        var result = sb.ToString().Trim();
        if (max > 0 && result.Length > max)
        {
            result = max > 1 ? result[..(max - 1)] + "…" : result[..1];
        }
        return result;
    }

    private static void Trim(List<string> list, int max)
    {
        while (list.Count > max) list.RemoveAt(0);
    }
}
