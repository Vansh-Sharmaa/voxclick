using System;
using System.Collections.Generic;

namespace VoxClick.Windows;

public enum AgentVerificationStatus
{
    Succeeded,
    Failed,
    NoOp,
}

/// <summary>Outcome of checking one executed action against the screen and its output.</summary>
public readonly record struct AgentVerification(AgentVerificationStatus Status, string Reason)
{
    public bool Succeeded => Status == AgentVerificationStatus.Succeeded;
    public bool Failed => Status == AgentVerificationStatus.Failed;
    public bool NoOp => Status == AgentVerificationStatus.NoOp;
}

/// <summary>
/// Pure verifier for one agent action. It separates a hard failure from a
/// no-op (the action ran but neither the screen nor foreground window changed)
/// so the loop can either repair or stop with a clear failure.
/// </summary>
public static class AgentVerifier
{
    public static AgentVerification Verify(
        string? actionType,
        string? actionLine,
        string? output,
        bool visualChanged)
    {
        var type = (actionType ?? string.Empty).Trim().ToLowerInvariant();
        if (AgentRepairPolicy.IsFailureOutput(actionLine, output))
        {
            var reason = FirstNonEmpty(output, actionLine, type + " failed");
            return new AgentVerification(AgentVerificationStatus.Failed, Bound(reason));
        }

        if (type == "wait_for")
        {
            return new AgentVerification(
                AgentVerificationStatus.Succeeded,
                visualChanged ? "condition met and screen changed" : "condition met");
        }

        if (visualChanged || OutputConfirmsSuccess(type, output) || !IsNoOpSensitive(type))
        {
            return new AgentVerification(
                AgentVerificationStatus.Succeeded,
                visualChanged ? "screen or window changed" : "action completed");
        }

        return new AgentVerification(
            AgentVerificationStatus.NoOp,
            Bound($"no visible change after {type}"));
    }

    public static bool IsNoOpSensitive(string? actionType) => (actionType ?? string.Empty)
        .Trim().ToLowerInvariant() is "click" or "double_click" or "right_click" or "drag"
            or "uia" or "window" or "type" or "open" or "focus";

    public static bool OutputConfirmsSuccess(string? actionType, string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        var value = output.TrimStart().ToLowerInvariant();
        return value.StartsWith("opened ", StringComparison.Ordinal) ||
               value.StartsWith("focused ", StringComparison.Ordinal) ||
               value.StartsWith("clicked ", StringComparison.Ordinal) ||
               value.StartsWith("typed into ", StringComparison.Ordinal) ||
               value.StartsWith("scrolled ", StringComparison.Ordinal) ||
               value.StartsWith("minimized ", StringComparison.Ordinal) ||
               value.StartsWith("maximized ", StringComparison.Ordinal) ||
               value.StartsWith("restored ", StringComparison.Ordinal) ||
               value.StartsWith("moved ", StringComparison.Ordinal) ||
               value.StartsWith("resized ", StringComparison.Ordinal);
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return "action failed";
    }

    private static string Bound(string value)
        => value.Length > 160 ? value[..160] + "…" : value;
}

public readonly record struct AgentStuckAssessment(bool IsStuck, int RepeatCount, string Signature)
{
    public static AgentStuckAssessment None => new(false, 0, string.Empty);
}

/// <summary>
/// Bounded window of recent (action signature, screen hash) pairs. Repeating
/// the same action on an unchanged screen counts as stuck even when another
/// action happened in between, so A -> B -> A loops are caught too.
/// </summary>
public sealed class AgentStuckDetector
{
    public const int DefaultWindow = 6;

    private readonly int _window;
    private readonly List<(string Signature, string ScreenHash)> _history = new();

    public AgentStuckDetector(int window = DefaultWindow)
    {
        _window = Math.Clamp(window, 2, 24);
    }

    public int HistoryCount => _history.Count;

    public void Reset() => _history.Clear();

    public AgentStuckAssessment Record(string? signature, string? screenHash)
    {
        var sig = (signature ?? string.Empty).Trim();
        var hash = (screenHash ?? string.Empty).Trim();
        if (sig.Length == 0)
        {
            _history.Clear();
            return AgentStuckAssessment.None;
        }

        var repeats = 0;
        foreach (var entry in _history)
        {
            if (string.Equals(entry.Signature, sig, StringComparison.Ordinal) &&
                string.Equals(entry.ScreenHash, hash, StringComparison.Ordinal))
            {
                repeats++;
            }
        }
        _history.Add((sig, hash));
        while (_history.Count > _window) _history.RemoveAt(0);
        return new AgentStuckAssessment(repeats > 0, repeats, sig);
    }
}
