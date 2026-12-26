using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

public sealed record ScenarioLatencyBudget(double P50Ms, double P95Ms);

public sealed record ScenarioLatencyStats(
    string Scenario,
    int Runs,
    double P50Ms,
    double P95Ms,
    double MinMs,
    double MaxMs,
    int MaxConcurrency,
    int Fallbacks,
    double BudgetP50Ms,
    double BudgetP95Ms)
{
    public bool MeetsBudget => P50Ms <= BudgetP50Ms && P95Ms <= BudgetP95Ms;
}

public sealed record LatencyBenchmarkReport(
    int Iterations,
    IReadOnlyList<ScenarioLatencyStats> Scenarios)
{
    public bool MeetsBudget => Scenarios.All(s => s.MeetsBudget);
    public double WorstP50Ms => Scenarios.Count == 0 ? 0 : Scenarios.Max(s => s.P50Ms);
    public double WorstP95Ms => Scenarios.Count == 0 ? 0 : Scenarios.Max(s => s.P95Ms);

    public string Format()
    {
        var sb = new StringBuilder();
        sb.Append("scenario | runs | p50 ms | p95 ms | min ms | max ms | max parallel | fallbacks | budget p50/p95 | status");
        foreach (var s in Scenarios)
        {
            sb.AppendLine();
            sb.Append(s.Scenario).Append(" | ")
                .Append(s.Runs).Append(" | ")
                .Append(Math.Round(s.P50Ms, 1)).Append(" | ")
                .Append(Math.Round(s.P95Ms, 1)).Append(" | ")
                .Append(Math.Round(s.MinMs, 1)).Append(" | ")
                .Append(Math.Round(s.MaxMs, 1)).Append(" | ")
                .Append(s.MaxConcurrency).Append(" | ")
                .Append(s.Fallbacks).Append(" | ")
                .Append(s.BudgetP50Ms).Append('/').Append(s.BudgetP95Ms).Append(" | ")
                .Append(s.MeetsBudget ? "pass" : "FAIL");
        }
        sb.AppendLine();
        sb.Append("meets budget: ").Append(MeetsBudget ? "yes" : "no");
        return sb.ToString();
    }
}

/// <summary>
/// Reproducible local latency benchmark over the real router, compiler and
/// scheduler scenarios with mock executors. Reports p50/p95 per scenario and
/// enforces explicit budgets so regressions fail a test instead of waiting
/// for a user to notice the app feels slower.
/// </summary>
public static class LatencyBenchmarks
{
    public static readonly IReadOnlyDictionary<string, ScenarioLatencyBudget> Budgets =
        new Dictionary<string, ScenarioLatencyBudget>(StringComparer.Ordinal)
        {
            [LatencyScenarios.SingleOpen] = new(500, 1000),
            [LatencyScenarios.OpenType] = new(500, 1000),
            [LatencyScenarios.OpenAppSitePlay] = new(500, 1000),
            [LatencyScenarios.UnknownMultistep] = new(500, 1000),
            [LatencyScenarios.BrowserFallback] = new(600, 1200),
        };

    public static async Task<LatencyBenchmarkReport> RunAsync(
        int iterations = 5,
        bool allowParallel = true,
        CancellationToken token = default)
    {
        var count = Math.Clamp(iterations, 1, 50);

        // Warm up JIT/scheduler once per scenario; those runs are not counted.
        foreach (var scenario in LatencyScenarios.All)
        {
            token.ThrowIfCancellationRequested();
            await LatencyScenarios.RunAsync(scenario, allowParallel: allowParallel, token: token).ConfigureAwait(false);
        }

        var rows = new List<ScenarioLatencyStats>(LatencyScenarios.All.Length);
        foreach (var scenario in LatencyScenarios.All)
        {
            var samples = new List<double>(count);
            var maxConcurrency = 0;
            var fallbacks = 0;
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var result = await LatencyScenarios.RunAsync(scenario, allowParallel: allowParallel, token: token)
                    .ConfigureAwait(false);
                samples.Add(result.ElapsedMs);
                maxConcurrency = Math.Max(maxConcurrency, result.MaxConcurrency);
                fallbacks = Math.Max(fallbacks, result.FallbackCount);
            }

            var sorted = samples.OrderBy(x => x).ToArray();
            var budget = Budgets.TryGetValue(scenario, out var configured)
                ? configured
                : new ScenarioLatencyBudget(1000, 2000);
            rows.Add(new ScenarioLatencyStats(
                scenario,
                count,
                Percentile(sorted, 0.50),
                Percentile(sorted, 0.95),
                sorted[0],
                sorted[^1],
                maxConcurrency,
                fallbacks,
                budget.P50Ms,
                budget.P95Ms));
        }

        return new LatencyBenchmarkReport(count, rows);
    }

    private static double Percentile(double[] sorted, double quantile)
    {
        if (sorted.Length == 0) return 0;
        var index = (int)Math.Ceiling(quantile * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }
}
