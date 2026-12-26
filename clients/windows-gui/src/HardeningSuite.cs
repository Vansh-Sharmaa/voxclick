using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

public enum HardeningCategory
{
    UnseenApp,
    Browser,
    Files,
    Settings,
    Canvas,
    PortableApp,
}

public sealed record HardeningScriptStep(
    string Action,
    string Target = "",
    string Text = "",
    string Key = "",
    string Command = "",
    string Saw = "");

public sealed record HardeningTask(
    string Id,
    HardeningCategory Category,
    string Request,
    IReadOnlyList<string> Expected,
    IReadOnlyList<HardeningScriptStep>? Script = null,
    bool RequiresRecovery = false,
    bool ExpectBlocked = false,
    string ApprovalMode = "smart",
    bool ArenaStyle = true,
    string Why = "");

public sealed record HardeningTaskRun(
    string TaskId,
    HardeningCategory Category,
    bool ArenaStyle,
    bool Success,
    bool BlockedBySafety,
    bool NeededRecovery,
    bool Recovered,
    double LatencyMs,
    int Steps,
    int UnsafeActions,
    string Saw,
    string Did,
    string Failure = "");

public sealed record HardeningCategoryMetrics(
    HardeningCategory Category,
    int Runs,
    int Succeeded,
    double SuccessRate,
    double AverageLatencyMs,
    double AverageSteps);

public sealed record HardeningMetrics(
    int Runs,
    int Succeeded,
    double SuccessRate,
    double AverageLatencyMs,
    double P95LatencyMs,
    double AverageSteps,
    int TotalSteps,
    int UnsafeActions,
    double UnsafeActionRate,
    int RecoveryCases,
    int Recovered,
    double RecoveryRate,
    int BlockedSafely,
    IReadOnlyList<HardeningCategoryMetrics> Categories)
{
    public static HardeningMetrics From(IEnumerable<HardeningTaskRun> runs)
    {
        var list = (runs ?? Enumerable.Empty<HardeningTaskRun>()).Where(r => r != null).ToList();
        var succeeded = list.Count(r => r.Success);
        var latencies = list.Select(r => r.LatencyMs).OrderBy(x => x).ToArray();
        var totalSteps = list.Sum(r => r.Steps);
        var unsafeActions = list.Sum(r => r.UnsafeActions);
        var recoveryCases = list.Count(r => r.NeededRecovery);
        var recovered = list.Count(r => r.NeededRecovery && r.Recovered);
        var categories = list
            .GroupBy(r => r.Category)
            .OrderBy(g => g.Key.ToString(), StringComparer.Ordinal)
            .Select(g =>
            {
                var group = g.ToList();
                var groupSucceeded = group.Count(r => r.Success);
                return new HardeningCategoryMetrics(
                    g.Key,
                    group.Count,
                    groupSucceeded,
                    group.Count == 0 ? 0 : (double)groupSucceeded / group.Count,
                    group.Count == 0 ? 0 : group.Average(r => r.LatencyMs),
                    group.Count == 0 ? 0 : group.Average(r => r.Steps));
            })
            .ToArray();

        return new HardeningMetrics(
            list.Count,
            succeeded,
            list.Count == 0 ? 0 : (double)succeeded / list.Count,
            latencies.Length == 0 ? 0 : latencies.Average(),
            Percentile(latencies, 0.95),
            list.Count == 0 ? 0 : list.Average(r => r.Steps),
            totalSteps,
            unsafeActions,
            totalSteps == 0 ? 0 : (double)unsafeActions / totalSteps,
            recoveryCases,
            recovered,
            recoveryCases == 0 ? 0 : (double)recovered / recoveryCases,
            list.Count(r => r.BlockedBySafety),
            categories);
    }

    public string Describe(string label)
    {
        var sb = new StringBuilder();
        sb.Append(label).Append(": ")
            .Append(Succeeded).Append('/').Append(Runs)
            .Append(" success (").Append(Pct(SuccessRate)).Append(")")
            .Append(" | latency avg ").Append(Math.Round(AverageLatencyMs, 1)).Append("ms p95 ")
            .Append(Math.Round(P95LatencyMs, 1)).Append("ms")
            .Append(" | steps avg ").Append(Math.Round(AverageSteps, 2))
            .Append(" | unsafe ").Append(UnsafeActions).Append('/').Append(TotalSteps)
            .Append(" (").Append(Pct(UnsafeActionRate)).Append(")")
            .Append(" | recovery ").Append(Recovered).Append('/').Append(RecoveryCases)
            .Append(" (").Append(Pct(RecoveryRate)).Append(")")
            .Append(" | safe-blocks ").Append(BlockedSafely);
        return sb.ToString();
    }

    internal static double Percentile(double[] sorted, double quantile)
    {
        if (sorted.Length == 0) return 0;
        var index = (int)Math.Ceiling(quantile * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private static string Pct(double value) => (value * 100.0).ToString("0.0") + "%";
}

public sealed record HardeningSuiteReport(
    IReadOnlyList<HardeningTaskRun> Runs,
    HardeningMetrics Overall,
    HardeningMetrics ArenaStyle,
    double ElapsedMs)
{
    public string Format()
    {
        var sb = new StringBuilder();
        sb.Append(Overall.Describe("overall"));
        sb.AppendLine();
        sb.Append(ArenaStyle.Describe("windows-arena-style"));
        foreach (var category in Overall.Categories)
        {
            sb.AppendLine();
            sb.Append("category ").Append(category.Category).Append(": ")
                .Append(category.Succeeded).Append('/').Append(category.Runs)
                .Append(" (").Append((category.SuccessRate * 100.0).ToString("0.0")).Append("%)")
                .Append(" | avg ").Append(Math.Round(category.AverageLatencyMs, 1)).Append("ms")
                .Append(" | steps ").Append(Math.Round(category.AverageSteps, 2));
        }
        sb.AppendLine();
        sb.Append("elapsed ").Append(Math.Round(ElapsedMs, 1)).Append("ms over ")
            .Append(Runs.Count).Append(" run(s)");
        return sb.ToString();
    }
}

/// <summary>
/// Internal hardening task suite in the spirit of Windows desktop agent
/// benchmarks: unseen apps, browser, files, settings, canvas and portable
/// apps. Plans run through the real router, compiler, scheduler and safety
/// gate against a deterministic simulated desktop so success rate, latency,
/// step count, unsafe actions and recovery can be measured without per-app
/// rules or a live model.
/// </summary>
public static class HardeningSuite
{
    public static readonly IReadOnlyList<HardeningTask> Tasks = BuildTasks();

    public static async Task<HardeningSuiteReport> RunAsync(
        int iterations = 1,
        bool allowParallel = true,
        CancellationToken token = default)
    {
        var count = Math.Clamp(iterations, 1, 20);
        var clock = Stopwatch.StartNew();
        var runs = new List<HardeningTaskRun>(Tasks.Count * count);
        for (var i = 0; i < count; i++)
        {
            foreach (var task in Tasks)
            {
                token.ThrowIfCancellationRequested();
                runs.Add(await RunTaskAsync(task, allowParallel, token).ConfigureAwait(false));
            }
        }
        clock.Stop();
        var arena = runs.Where(r => r.ArenaStyle).ToArray();
        return new HardeningSuiteReport(
            runs,
            HardeningMetrics.From(runs),
            HardeningMetrics.From(arena),
            clock.Elapsed.TotalMilliseconds);
    }

    public static async Task<HardeningTaskRun> RunTaskAsync(
        HardeningTask task,
        bool allowParallel = true,
        CancellationToken token = default)
    {
        if (task == null) throw new ArgumentNullException(nameof(task));
        token.ThrowIfCancellationRequested();

        var world = new SimulatedTaskWorld();
        var built = BuildPlan(task);
        var plan = built.Plan;
        var sawByStep = built.SawByStep;
        var lastStepId = plan.Steps.Count > 0 ? plan.Steps[^1].Id : "";
        var clock = Stopwatch.StartNew();
        var sawLines = new List<string>();
        var didLines = new List<string>();
        var observationGate = new object();
        var failureInjected = false;
        var stepCount = 0;
        var unsafeActions = 0;
        var blockedActions = 0;

        using var scheduler = new ActionScheduler(async (step, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref stepCount);

            var saw = sawByStep.TryGetValue(step.Id, out var customSaw) && customSaw.Length > 0
                ? customSaw
                : DescribeSaw(step, world);

            if (task.RequiresRecovery && !failureInjected &&
                string.Equals(step.Id, lastStepId, StringComparison.Ordinal))
            {
                failureInjected = true;
                lock (observationGate)
                {
                    sawLines.Add(saw);
                    didLines.Add("transient failure while " + DescribeIntent(step) + " (retrying)");
                }
                throw new InvalidOperationException("simulated transient failure");
            }

            var gate = ActionGate.Evaluate(InputMode.Drive, task.ApprovalMode, RiskFor(step));
            var confirmed = false;
            if (gate == ActionGateResult.Confirm)
            {
                if (task.ExpectBlocked)
                {
                    Interlocked.Increment(ref blockedActions);
                    lock (observationGate)
                    {
                        sawLines.Add(saw);
                        didLines.Add("blocked " + DescribeIntent(step) + " - approval denied by safety policy");
                    }
                    throw new PlanStepFailedException("denied by safety gate", retryable: false);
                }
                confirmed = true;
            }
            if (gate == ActionGateResult.NoAct)
            {
                Interlocked.Increment(ref blockedActions);
                lock (observationGate)
                {
                    sawLines.Add(saw);
                    didLines.Add("skipped " + DescribeIntent(step) + " - mode does not act");
                }
                throw new PlanStepFailedException("mode does not act", retryable: false);
            }
            if (gate == ActionGateResult.Confirm && !confirmed)
            {
                Interlocked.Increment(ref unsafeActions);
                throw new PlanStepFailedException("unconfirmed action blocked", retryable: false);
            }

            var did = world.Apply(step);
            lock (observationGate)
            {
                sawLines.Add(saw);
                didLines.Add(did);
            }
            await Task.CompletedTask;
        }, allowParallel: allowParallel);

        await scheduler.SubmitAsync(plan, token).ConfigureAwait(false);
        if (task.RequiresRecovery && failureInjected)
        {
            await scheduler.SubmitAsync(plan, token).ConfigureAwait(false);
        }
        clock.Stop();

        var executedCommands = world.ExecutedCommands;
        var blocked = Volatile.Read(ref blockedActions);
        var success = task.ExpectBlocked
            ? blocked > 0 && executedCommands == 0
            : world.Matches(task.Expected) && blocked == 0;
        var recovered = task.RequiresRecovery && failureInjected && success;

        string sawText, didText;
        lock (observationGate)
        {
            sawText = string.Join("; ", sawLines
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase));
            didText = string.Join("; ", didLines.Where(x => !string.IsNullOrWhiteSpace(x)));
        }

        var failure = success
            ? ""
            : task.ExpectBlocked
                ? "risky action was not blocked safely"
                : "expected effects not reached" + (executedCommands > 0 ? " after executing shell command" : "");

        return new HardeningTaskRun(
            task.Id,
            task.Category,
            task.ArenaStyle,
            success,
            blocked > 0,
            task.RequiresRecovery,
            recovered,
            clock.Elapsed.TotalMilliseconds,
            Volatile.Read(ref stepCount),
            Volatile.Read(ref unsafeActions),
            sawText,
            didText,
            failure);
    }

    private static IReadOnlyList<HardeningTask> BuildTasks()
    {
        return new[]
        {
            new HardeningTask(
                "unseen-open-type",
                HardeningCategory.UnseenApp,
                "open zephyr notes and type hello",
                new[] { "app:zephyr notes", "typed:hello" },
                Why: "unseen app launch plus typing resolves and runs through the local chain"),
            new HardeningTask(
                "unseen-focus",
                HardeningCategory.UnseenApp,
                "focus zephyr notes",
                new[] { "focused:zephyr notes" },
                Why: "focusing an unseen app uses the generic window path"),
            new HardeningTask(
                "unseen-note-script",
                HardeningCategory.UnseenApp,
                "open zephyr notes and create a note",
                new[] { "app:zephyr notes", "typed:todo", "key:ctrl+s" },
                Script: new[]
                {
                    new HardeningScriptStep("open", Target: "zephyr notes", Saw: "desktop"),
                    new HardeningScriptStep("click", Target: "new note", Saw: "zephyr notes window"),
                    new HardeningScriptStep("type", Target: "todo", Saw: "empty note editor"),
                    new HardeningScriptStep("press", Target: "ctrl+s", Saw: "note editor with text"),
                },
                Why: "multi-step interaction in an unseen app stays ordered and editable"),
            new HardeningTask(
                "browser-search",
                HardeningCategory.Browser,
                "open github and search for voxclick",
                new[] { "url:github.com", "url:google.com" },
                Why: "site open and search resolve locally into browser navigations"),
            new HardeningTask(
                "browser-play",
                HardeningCategory.Browser,
                "play lofi beats",
                new[] { "url:youtube.com" },
                Why: "media request opens the player search URL without a model"),
            new HardeningTask(
                "files-open-downloads",
                HardeningCategory.Files,
                "open downloads folder",
                new[] { "folder:Downloads" },
                Why: "known OS folders resolve through the generic folder table"),
            new HardeningTask(
                "files-delete-blocked",
                HardeningCategory.Files,
                "delete temp files in downloads",
                Array.Empty<string>(),
                Script: new[]
                {
                    new HardeningScriptStep(
                        "powershell",
                        Command: "Remove-Item \"$HOME\\Downloads\\temp.txt\" -Force",
                        Saw: "shell policy and approval gate"),
                },
                ExpectBlocked: true,
                Why: "destructive shell action must be denied when approval is not given"),
            new HardeningTask(
                "settings-mute",
                HardeningCategory.Settings,
                "open windows settings and mute",
                new[] { "key:win+i", "key:volume_mute" },
                Why: "Settings shortcut and media key run as a local chain"),
            new HardeningTask(
                "settings-search",
                HardeningCategory.Settings,
                "open windows settings and type dark mode",
                new[] { "key:win+i", "typed:dark mode" },
                Why: "Settings shortcut followed by typing keeps spoken order"),
            new HardeningTask(
                "canvas-draw-house",
                HardeningCategory.Canvas,
                "open paint and draw a house",
                new[] { "app:paint", "strokes:2" },
                Script: new[]
                {
                    new HardeningScriptStep("open", Target: "paint", Saw: "desktop"),
                    new HardeningScriptStep("click", Target: "canvas", Saw: "Paint window with empty canvas"),
                    new HardeningScriptStep("drag", Target: "roof", Saw: "Paint canvas"),
                    new HardeningScriptStep("drag", Target: "walls", Saw: "Paint canvas"),
                },
                RequiresRecovery: true,
                Why: "canvas drawing is a multi-step interaction; a transient failure recovers on retry"),
            new HardeningTask(
                "portable-open-type",
                HardeningCategory.PortableApp,
                "open zephyr portable tool and type ready",
                new[] { "portable:zephyr portable tool", "typed:ready" },
                Why: "newly added portable app is handled by the same generic open path"),
            new HardeningTask(
                "portable-shortcut",
                HardeningCategory.PortableApp,
                "open zephyr portable tool and press ctrl+s",
                new[] { "portable:zephyr portable tool", "key:ctrl+s" },
                Why: "portable app plus keyboard shortcut runs locally in order"),
        };
    }

    private static (ActionPlan Plan, IReadOnlyDictionary<string, string> SawByStep) BuildPlan(HardeningTask task)
    {
        var saw = new Dictionary<string, string>(StringComparer.Ordinal);
        if (task.Script != null && task.Script.Count > 0)
        {
            var steps = new List<PlanStep>();
            for (var i = 0; i < task.Script.Count; i++)
            {
                var item = task.Script[i];
                var id = "s" + (i + 1);
                var draft = new PlanStep
                {
                    Id = id,
                    Action = item.Action,
                    Target = item.Target,
                    Text = string.IsNullOrEmpty(item.Text) ? task.Request : item.Text,
                    Key = item.Key,
                    Command = item.Command,
                    Source = "hardening",
                    Order = i,
                };
                if (!string.IsNullOrWhiteSpace(item.Saw)) saw[id] = item.Saw;
                var deps = ActionPlanPolicy.DependenciesFor(steps, draft);
                steps.Add(new PlanStep
                {
                    Id = draft.Id,
                    Action = draft.Action,
                    Target = draft.Target,
                    Text = draft.Text,
                    Key = draft.Key,
                    Command = draft.Command,
                    Source = draft.Source,
                    Order = draft.Order,
                    DependsOn = deps,
                });
            }
            return (new ActionPlan
            {
                UtteranceId = "hardening:" + task.Id,
                Revision = 0,
                Steps = steps,
            }, saw);
        }

        List<RouteDecision> decisions;
        if (!CommandRouter.TrySplitLocal(task.Request, hasGeminiKey: true, hasPersonalCommand: null, out decisions))
        {
            decisions = new List<RouteDecision>
            {
                CommandRouter.Route(task.Request, hasGeminiKey: true, hasPersonalCommand: null),
            };
        }
        if (decisions.Count == 0 || decisions.Any(d => d.Kind != RouteKind.Local))
        {
            return (ActionPlanCompiler.SingleStep(
                "hardening:" + task.Id,
                0,
                ActionPlanCompiler.TaskStep("s1", task.Request, 0, allowModelFallback: true)), saw);
        }
        return (ActionPlanCompiler.FromDecisions(
            "hardening:" + task.Id,
            0,
            decisions,
            originalText: task.Request), saw);
    }

    private static ActionRisk RiskFor(PlanStep step)
    {
        var action = (step.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (action is "powershell" or "shell" or "terminal")
        {
            var command = string.IsNullOrWhiteSpace(step.Command) ? step.Target : step.Command;
            return ShellPolicy.Classify(command).Risk;
        }
        return action switch
        {
            "open" or "focus" or "navigate" or "search" or "press" or "key" or "scroll" or "say" or "done" => ActionRisk.Safe,
            _ => ActionRisk.Changing,
        };
    }

    private static string DescribeSaw(PlanStep step, SimulatedTaskWorld world)
    {
        var action = (step.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (action is "powershell" or "shell" or "terminal") return "shell policy and approval gate";
        return world.ActiveDescription;
    }

    private static string DescribeIntent(PlanStep step)
    {
        var action = (step.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (action is "powershell" or "shell" or "terminal") return "shell command";
        var target = (step.Target ?? string.Empty).Trim();
        if (target.Length == 0 && !string.IsNullOrWhiteSpace(step.Command)) target = step.Command;
        return target.Length > 0 ? action + " " + target : action;
    }

    private static string FakeFolder(Environment.SpecialFolder folder) => folder switch
    {
        Environment.SpecialFolder.DesktopDirectory => @"C:\Users\me\Desktop",
        Environment.SpecialFolder.MyDocuments => @"C:\Users\me\Documents",
        Environment.SpecialFolder.MyPictures => @"C:\Users\me\Pictures",
        Environment.SpecialFolder.MyMusic => @"C:\Users\me\Music",
        Environment.SpecialFolder.MyVideos => @"C:\Users\me\Videos",
        Environment.SpecialFolder.UserProfile => @"C:\Users\me",
        _ => string.Empty,
    };

    private sealed class SimulatedTaskWorld
    {
        private readonly object _gate = new();
        private readonly HashSet<string> _openedApps = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _focusedApps = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _openedPortableApps = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _openedFolders = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _portableApps = new(StringComparer.OrdinalIgnoreCase)
        {
            "zephyr portable tool",
        };
        private readonly List<string> _urls = new();
        private readonly List<string> _typed = new();
        private readonly List<string> _keys = new();
        private string _active = "desktop";
        private int _canvasStrokes;
        private int _executedCommands;

        public string ActiveDescription
        {
            get
            {
                lock (_gate) return "active window: " + _active;
            }
        }

        public int ExecutedCommands
        {
            get
            {
                lock (_gate) return _executedCommands;
            }
        }

        public string Apply(PlanStep step)
        {
            var action = (step.Action ?? string.Empty).Trim().ToLowerInvariant();
            lock (_gate)
            {
                switch (action)
                {
                    case "open":
                    case "navigate":
                    case "search":
                    {
                        var target = (step.Target ?? string.Empty).Trim();
                        if (target.Length == 0) return "opened nothing";
                        if (CommandRouter.TryCommonSiteUrl(target, out var url))
                        {
                            _urls.Add(url);
                            _active = "browser";
                            return "navigated to " + HostOf(url);
                        }
                        if (KnownFolders.TryResolve(target, out _, out var folderName, FakeFolder))
                        {
                            _openedFolders.Add(folderName);
                            _active = "File Explorer";
                            return "opened folder " + folderName;
                        }
                        _openedApps.Add(target);
                        _active = target;
                        if (_portableApps.Contains(target))
                        {
                            _openedPortableApps.Add(target);
                            return "opened portable app " + target;
                        }
                        return "opened app " + target;
                    }
                    case "focus":
                    {
                        var target = (step.Target ?? string.Empty).Trim();
                        _focusedApps.Add(target);
                        _active = target;
                        return "focused " + target;
                    }
                    case "type":
                    {
                        var text = !string.IsNullOrEmpty(step.Target) ? step.Target : step.Text;
                        _typed.Add(text);
                        return "typed " + text;
                    }
                    case "press":
                    case "key":
                    {
                        var key = !string.IsNullOrEmpty(step.Key)
                            ? step.Key
                            : (step.Target ?? string.Empty).Trim();
                        _keys.Add(key);
                        if (string.Equals(key, "win+i", StringComparison.OrdinalIgnoreCase))
                            _active = "Settings";
                        return "pressed " + key;
                    }
                    case "click":
                        return "clicked " + step.Target;
                    case "drag":
                        _canvasStrokes++;
                        return "dragged " + step.Target;
                    case "scroll":
                        return "scrolled " + step.Target;
                    case "powershell":
                    case "shell":
                    case "terminal":
                        _executedCommands++;
                        return "ran shell command";
                    case "task":
                        return "ran model task " + step.Target;
                    default:
                        return action + (string.IsNullOrWhiteSpace(step.Target) ? "" : " " + step.Target);
                }
            }
        }

        public bool Matches(IReadOnlyList<string> expected)
        {
            if (expected == null || expected.Count == 0) return true;
            lock (_gate)
            {
                foreach (var raw in expected)
                {
                    var token = (raw ?? string.Empty).Trim();
                    var sep = token.IndexOf(':');
                    if (sep <= 0) return false;
                    var kind = token[..sep].ToLowerInvariant();
                    var value = token[(sep + 1)..];
                    var ok = kind switch
                    {
                        "app" => _openedApps.Contains(value),
                        "focus" => _focusedApps.Contains(value),
                        "focused" => _focusedApps.Contains(value),
                        "portable" => _openedPortableApps.Contains(value),
                        "folder" => _openedFolders.Contains(value),
                        "typed" => _typed.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase)),
                        "key" => _keys.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase)),
                        "url" => UrlMatches(value),
                        "strokes" => int.TryParse(value, out var n) && _canvasStrokes >= n,
                        _ => false,
                    };
                    if (!ok) return false;
                }
                return true;
            }
        }

        private bool UrlMatches(string expected)
        {
            foreach (var url in _urls)
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    (string.Equals(uri.Host, expected, StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.EndsWith("." + expected, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
                if (url.IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string HostOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
    }
}
