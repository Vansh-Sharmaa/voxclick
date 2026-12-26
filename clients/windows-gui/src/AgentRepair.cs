using System;

namespace VoxClick.Windows;

/// <summary>One bounded auto-repair decision for the streaming agent loop.</summary>
public readonly record struct AgentRepairDecision(bool ShouldRepair, string Hint)
{
    public static AgentRepairDecision None => new(false, string.Empty);
}

/// <summary>
/// Pure repair rules for the vision agent loop and failed plan steps. The
/// loop may retry a bad model reply, an unresolved click, or a repeated action
/// only a small bounded number of times; every retry carries an explicit hint
/// so the next model call corrects course instead of repeating the mistake.
/// </summary>
public static class AgentRepairPolicy
{
    public const int MaxRepairs = 2;
    public const int MaxStuckRepairs = 1;

    public static AgentRepairDecision UnreadableReply(int repairsUsed, int maxRepairs = MaxRepairs)
    {
        if (repairsUsed >= maxRepairs) return AgentRepairDecision.None;
        return new AgentRepairDecision(
            true,
            "Your previous reply was not valid JSON. Reply with exactly one JSON object matching the schema " +
            "{\"transcript\": string, \"reply\": short status, \"action\": object} and perform only the next action.");
    }

    public static AgentRepairDecision UnresolvedClick(
        string? target,
        int repairsUsed,
        int maxRepairs = MaxRepairs)
    {
        if (repairsUsed >= maxRepairs) return AgentRepairDecision.None;
        var label = string.IsNullOrWhiteSpace(target) ? "the requested target" : $"'{target.Trim()}'";
        return new AgentRepairDecision(
            true,
            $"The click target {label} was not found on screen. Choose a visible element id from the current " +
            "element list, use x/y coordinates from the screenshot, or choose a different action.");
    }

    public static AgentRepairDecision FailedAction(
        string? actionType,
        string? detail,
        int repairsUsed,
        int maxRepairs = MaxRepairs)
    {
        if (repairsUsed >= maxRepairs) return AgentRepairDecision.None;
        var action = string.IsNullOrWhiteSpace(actionType) ? "previous" : actionType.Trim().ToLowerInvariant();
        var why = string.IsNullOrWhiteSpace(detail) ? "failed" : detail.Trim();
        if (why.Length > 160) why = why[..160] + "…";
        return new AgentRepairDecision(
            true,
            $"The previous {action} action failed ({why}). Do not repeat the same action; choose a corrected " +
            "element, target, or action, or reply with action.type='done' if the goal cannot be completed.");
    }

    public static AgentRepairDecision StuckAction(
        string? actionType,
        int sameSignatureRepeats,
        int repairsUsed,
        int maxRepairs = MaxRepairs)
    {
        if (sameSignatureRepeats > MaxStuckRepairs || repairsUsed >= maxRepairs)
        {
            return AgentRepairDecision.None;
        }
        var action = string.IsNullOrWhiteSpace(actionType) ? "previous" : actionType.Trim().ToLowerInvariant();
        return new AgentRepairDecision(
            true,
            $"The previous {action} action was repeated but the screen did not change. Do not repeat it; " +
            "pick a different visible element, use new coordinates, or reply with action.type='done'.");
    }

    public static AgentRepairDecision NoVisibleChange(
        string? actionType,
        int repairsUsed,
        int maxRepairs = MaxRepairs)
    {
        if (repairsUsed >= maxRepairs) return AgentRepairDecision.None;
        var action = string.IsNullOrWhiteSpace(actionType) ? "previous" : actionType.Trim().ToLowerInvariant();
        return new AgentRepairDecision(
            true,
            $"The previous {action} action ran but the screen and window did not change. Re-read the current " +
            "element list and screenshot, then choose a different visible element, target, or action; do not " +
            "repeat the same action unchanged.");
    }

    public static AgentRepairDecision BrowserFallback(
        string? operation,
        string? detail,
        int repairsUsed,
        int maxRepairs = MaxRepairs)
    {
        if (repairsUsed >= maxRepairs) return AgentRepairDecision.None;
        var op = string.IsNullOrWhiteSpace(operation) ? "browser" : operation.Trim().ToLowerInvariant();
        var why = string.IsNullOrWhiteSpace(detail) ? "DOM path unavailable" : detail.Trim();
        if (why.Length > 120) why = why[..120] + "…";
        return new AgentRepairDecision(
            true,
            $"The browser DOM {op} action failed ({why}). Fall back to normal GUI actions (click, type, scroll, " +
            "key) on the visible browser window, or use browser operation='snapshot' again after the page changes.");
    }

    public static AgentRepairDecision IntegrationFallback(
        string? tool,
        string? detail,
        int repairsUsed,
        int maxRepairs = MaxRepairs)
    {
        if (repairsUsed >= maxRepairs) return AgentRepairDecision.None;
        var name = string.IsNullOrWhiteSpace(tool) ? "integration" : tool.Trim();
        var why = string.IsNullOrWhiteSpace(detail) ? "tool failed" : detail.Trim();
        if (why.Length > 120) why = why[..120] + "…";
        return new AgentRepairDecision(
            true,
            $"The integration tool '{name}' failed ({why}). Do not repeat the same call; fix the arguments, " +
            "choose another configured tool, or fall back to GUI actions on the visible app/browser.");
    }

    public static bool IsFailureOutput(string? actionLine, string? output)
    {
        if (!string.IsNullOrEmpty(actionLine) &&
            actionLine.Contains("FAILED", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.IsNullOrEmpty(output)) return false;
        var o = output.TrimStart().ToLowerInvariant();
        return o.StartsWith("could not") || o.StartsWith("failed") || o.StartsWith("no ") ||
               o.StartsWith("unknown ") || o.Contains("no installed app") ||
               o.StartsWith("browser navigation failed");
    }

    /// <summary>
    /// Rebuilds a verb-first goal for a failed model step so the vision agent
    /// can repair "click send" instead of receiving a bare "send".
    /// </summary>
    public static string GoalForFailedStep(PlanStep? step)
    {
        if (step == null) return string.Empty;
        if (!string.IsNullOrWhiteSpace(step.FallbackText)) return step.FallbackText.Trim();

        var action = (step.Action ?? string.Empty).Trim().ToLowerInvariant();
        var target = FirstNonEmpty(step.Target, step.Text);
        var payload = FirstNonEmpty(step.Text, step.Target);
        var key = FirstNonEmpty(step.Key, step.Target);
        var direction = FirstNonEmpty(step.Direction, step.Target, step.Text);

        return action switch
        {
            "click" => Join("click", target),
            "focus" => Join("focus", target),
            "open" => Join("open", target),
            "navigate" => Join("open", target),
            "type" => Join("type", payload),
            "key" or "press" => Join("press", key),
            "scroll" => Join("scroll", direction),
            "say" => payload,
            "task" => FirstNonEmpty(step.Target, step.Text),
            "powershell" or "shell" => Join("run", step.Command),
            _ => target,
        };
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return string.Empty;
    }

    private static string Join(string verb, string value)
        => value.Length == 0 ? verb : verb + " " + value;
}
