using System;
using System.Collections.Generic;
using System.Linq;

namespace VoxClick.Windows;

/// <summary>One typed action in a voice plan (local route or streamed model plan).</summary>
public sealed class PlanStep
{
    public string Id { get; init; } = "";
    public string Action { get; init; } = "";
    public string Target { get; init; } = "";
    public string Text { get; init; } = "";
    public string Key { get; init; } = "";
    public string Direction { get; init; } = "";
    public string Command { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Arguments { get; init; } = "";
    public int? Element { get; init; }
    public int? X { get; init; }
    public int? Y { get; init; }
    public string Reply { get; init; } = "";
    public string FallbackText { get; init; } = "";
    public IReadOnlyList<string> DependsOn { get; init; } = Array.Empty<string>();
    public string Source { get; init; } = "local";
    public int Order { get; init; }
    public bool AllowModelFallback { get; init; }
    public DestinationIntent Destination { get; init; } = DestinationIntent.Any;

    public string Fingerprint
    {
        get
        {
            var action = (Action ?? string.Empty).Trim().ToLowerInvariant();
            var target = Normalize(Target);
            var text = Normalize(Text);
            var key = Normalize(Key);
            var direction = Normalize(Direction);
            var command = Normalize(Command);
            var operation = Normalize(Operation);
            var arguments = Normalize(Arguments);
            return $"{action}|{target}|{text}|{key}|{direction}|{command}|{operation}|{arguments}|{Element}|{X}|{Y}|{Destination}";
        }
    }

    internal static string Normalize(string? value)
    {
        var raw = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (raw.Length == 0) return string.Empty;
        var chars = new List<char>(raw.Length);
        var lastSpace = false;
        foreach (var ch in raw)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastSpace) chars.Add(' ');
                lastSpace = true;
            }
            else
            {
                chars.Add(ch);
                lastSpace = false;
            }
        }
        return new string(chars.ToArray()).Trim();
    }
}

/// <summary>A complete or partial action plan for one utterance revision.</summary>
public sealed class ActionPlan
{
    public string UtteranceId { get; init; } = "";
    public int Revision { get; init; }
    public IReadOnlyList<PlanStep> Steps { get; init; } = Array.Empty<PlanStep>();
    public bool Speculative { get; init; }
    public string Reply { get; init; } = "";
}

public static class ActionPlanPolicy
{
    /// <summary>Actions that change focus/focus-dependent input and must respect spoken order.</summary>
    public static bool IsInteraction(string? action)
    {
        var a = (action ?? string.Empty).Trim().ToLowerInvariant();
        return a is not ("open" or "navigate" or "search" or "say" or "done" or "stop" or "show_numbers" or "hide_numbers" or "clear_region" or "read_screen");
    }

    /// <summary>Only launches/navigations may run from a still-growing speculative plan.</summary>
    public static bool CanRunSpeculatively(string? action)
    {
        var a = (action ?? string.Empty).Trim().ToLowerInvariant();
        return a is "open" or "navigate" or "search";
    }

    /// <summary>
    /// Opens/navigations are independent and may run in parallel; keyboard/mouse
    /// interactions depend on every earlier step in the same plan.
    /// </summary>
    public static IReadOnlyList<string> DependenciesFor(IReadOnlyList<PlanStep> previous, PlanStep current)
    {
        if (!IsInteraction(current.Action) || previous.Count == 0) return Array.Empty<string>();
        return previous.Select(s => s.Id).Where(id => id.Length > 0).ToArray();
    }
}

public static class ActionPlanCompiler
{
    public static ActionPlan FromDecisions(
        string utteranceId,
        int revision,
        IEnumerable<RouteDecision> decisions,
        bool speculative = false,
        bool allowModelFallback = false,
        string? originalText = null)
    {
        var steps = new List<PlanStep>();
        var index = 0;
        foreach (var decision in decisions ?? Enumerable.Empty<RouteDecision>())
        {
            if (decision == null) continue;
            var draft = new PlanStep
            {
                Id = "s" + (index + 1),
                Action = (decision.Intent ?? string.Empty).Trim().ToLowerInvariant(),
                Target = decision.Target ?? string.Empty,
                Text = originalText ?? string.Empty,
                Source = "local",
                Order = index,
                AllowModelFallback = allowModelFallback && index == 0,
                Destination = decision.Destination,
            };
            var deps = ActionPlanPolicy.DependenciesFor(steps, draft);
            steps.Add(new PlanStep
            {
                Id = draft.Id,
                Action = draft.Action,
                Target = draft.Target,
                FallbackText = draft.Text,
                DependsOn = deps,
                Source = draft.Source,
                Order = draft.Order,
                AllowModelFallback = draft.AllowModelFallback,
                Destination = draft.Destination,
            });
            index++;
        }

        return new ActionPlan
        {
            UtteranceId = utteranceId ?? string.Empty,
            Revision = revision,
            Steps = steps,
            Speculative = speculative,
        };
    }

    public static ActionPlan SingleStep(
        string utteranceId,
        int revision,
        PlanStep step,
        bool speculative = false,
        string reply = "")
    {
        return new ActionPlan
        {
            UtteranceId = utteranceId ?? string.Empty,
            Revision = revision,
            Steps = new[] { step },
            Speculative = speculative,
            Reply = reply ?? string.Empty,
        };
    }

    public static PlanStep TaskStep(string id, string text, int order = 0, bool allowModelFallback = true) => new()
    {
        Id = id,
        Action = "task",
        Target = text ?? string.Empty,
        Text = text ?? string.Empty,
        Source = "local",
        Order = order,
        AllowModelFallback = allowModelFallback,
    };
}
