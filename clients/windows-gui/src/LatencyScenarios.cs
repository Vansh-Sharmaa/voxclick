using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

public sealed class ScenarioStepEvent
{
    public string StepId { get; init; } = "";
    public string Action { get; init; } = "";
    public string Target { get; init; } = "";
    public string Phase { get; init; } = "";
    public double AtMs { get; init; }
}

public sealed class LatencyScenarioResult
{
    public string Name { get; init; } = "";
    public ActionPlan Plan { get; init; } = new();
    public double ElapsedMs { get; init; }
    public int MaxConcurrency { get; init; }
    public int FallbackCount { get; init; }
    public IReadOnlyList<ScenarioStepEvent> Events { get; init; } = Array.Empty<ScenarioStepEvent>();
}

/// <summary>
/// CI-like latency harness scenarios with mock executors. Replays the real
/// router/compiler/scheduler so serialization regressions (independent opens
/// becoming sequential, missing dependencies, unbounded browser fallback) are
/// caught without launching real apps or a browser.
/// </summary>
public static class LatencyScenarios
{
    public const string SingleOpen = "single-open";
    public const string OpenType = "open-type";
    public const string OpenAppSitePlay = "open-app-site-play";
    public const string UnknownMultistep = "unknown-multistep";
    public const string BrowserFallback = "browser-fallback";

    public static readonly string[] All =
    {
        SingleOpen,
        OpenType,
        OpenAppSitePlay,
        UnknownMultistep,
        BrowserFallback,
    };

    private static RouteDecision Route(string text) => CommandRouter.Route(text, hasGeminiKey: true);

    public static ActionPlan BuildPlan(string scenario, string? utteranceId = null)
    {
        var id = string.IsNullOrWhiteSpace(utteranceId) ? "scenario:" + scenario : utteranceId!;
        switch (scenario)
        {
            case SingleOpen:
                return ActionPlanCompiler.FromDecisions(id, 0, new[] { Route("open brave") });
            case OpenType:
                return ActionPlanCompiler.FromDecisions(id, 0, new[]
                {
                    Route("open notepad"),
                    Route("type hello"),
                });
            case OpenAppSitePlay:
                return ActionPlanCompiler.FromDecisions(id, 0, new[]
                {
                    Route("open brave"),
                    Route("open youtube"),
                    Route("play any singer song"),
                });
            case UnknownMultistep:
                return ActionPlanCompiler.SingleStep(
                    id,
                    0,
                    ActionPlanCompiler.TaskStep(
                        "s1",
                        "find the cheapest flight to paris and email me the details"));
            case BrowserFallback:
                return ActionPlanCompiler.FromDecisions(id, 0, new[] { Route("open youtube") });
            default:
                throw new ArgumentException("unknown scenario: " + scenario, nameof(scenario));
        }
    }

    public static async Task<LatencyScenarioResult> RunAsync(
        string scenario,
        Func<PlanStep, CancellationToken, Task>? executor = null,
        bool allowParallel = true,
        CancellationToken token = default)
    {
        var plan = BuildPlan(scenario);
        var events = new ConcurrentQueue<ScenarioStepEvent>();
        var fallbackCount = 0;
        var concurrency = 0;
        var maxConcurrency = 0;
        var clock = Stopwatch.StartNew();

        void Record(PlanStep step, string phase)
        {
            events.Enqueue(new ScenarioStepEvent
            {
                StepId = step.Id,
                Action = step.Action,
                Target = step.Target,
                Phase = phase,
                AtMs = clock.Elapsed.TotalMilliseconds,
            });
        }

        async Task DefaultExecuteAsync(PlanStep step, CancellationToken ct)
        {
            var action = (step.Action ?? string.Empty).Trim().ToLowerInvariant();
            var isWeb = action == "open" && CommandRouter.TryCommonSiteUrl(step.Target, out _);
            if (isWeb)
            {
                if (scenario == BrowserFallback)
                {
                    Record(step, "browser-attempt");
                    await Task.Delay(12, ct).ConfigureAwait(false);
                    Interlocked.Increment(ref fallbackCount);
                    Record(step, "uia-fallback");
                    await Task.Delay(22, ct).ConfigureAwait(false);
                    return;
                }
                Record(step, "browser-navigate");
                await Task.Delay(15, ct).ConfigureAwait(false);
                return;
            }

            switch (action)
            {
                case "task":
                    Record(step, "model-fallback");
                    await Task.Delay(60, ct).ConfigureAwait(false);
                    return;
                case "open":
                case "focus":
                    await Task.Delay(38, ct).ConfigureAwait(false);
                    return;
                case "type":
                case "click":
                case "key":
                case "press":
                case "scroll":
                    await Task.Delay(10, ct).ConfigureAwait(false);
                    return;
                default:
                    return;
            }
        }

        using var scheduler = new ActionScheduler(async (step, ct) =>
        {
            var now = Interlocked.Increment(ref concurrency);
            int observed;
            do
            {
                observed = Volatile.Read(ref maxConcurrency);
                if (now <= observed) break;
            } while (Interlocked.CompareExchange(ref maxConcurrency, now, observed) != observed);

            Record(step, "step_start");
            try
            {
                if (executor != null) await executor(step, ct).ConfigureAwait(false);
                else await DefaultExecuteAsync(step, ct).ConfigureAwait(false);
            }
            finally
            {
                Record(step, "step_done");
                Interlocked.Decrement(ref concurrency);
            }
        }, allowParallel);

        await scheduler.SubmitAsync(plan, token).ConfigureAwait(false);
        clock.Stop();
        return new LatencyScenarioResult
        {
            Name = scenario,
            Plan = plan,
            ElapsedMs = clock.Elapsed.TotalMilliseconds,
            MaxConcurrency = Volatile.Read(ref maxConcurrency),
            FallbackCount = Volatile.Read(ref fallbackCount),
            Events = events.ToArray(),
        };
    }
}
