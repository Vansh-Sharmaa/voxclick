using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class Phase6HardeningTests
{
    [Fact]
    public void HardeningSuite_Covers_All_Categories_And_Has_Unique_Tasks()
    {
        HardeningSuite.Tasks.Should().NotBeEmpty();
        HardeningSuite.Tasks.Select(t => t.Id).Should().OnlyHaveUniqueItems();
        HardeningSuite.Tasks.Select(t => t.Category).Distinct()
            .Should().BeEquivalentTo(Enum.GetValues<HardeningCategory>());
        HardeningSuite.Tasks.Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t.Request));
        HardeningSuite.Tasks.Should().OnlyContain(t => t.ArenaStyle);
        HardeningSuite.Tasks.Should().Contain(t => t.Category == HardeningCategory.PortableApp);
        HardeningSuite.Tasks.Should().Contain(t => t.Category == HardeningCategory.Canvas);
        HardeningSuite.Tasks.Should().Contain(t => t.RequiresRecovery);
        HardeningSuite.Tasks.Should().Contain(t => t.ExpectBlocked);
        foreach (var task in HardeningSuite.Tasks.Where(t => !t.ExpectBlocked))
        {
            task.Expected.Should().NotBeEmpty($"{task.Id} needs expected effects");
        }
    }

    [Fact]
    public async Task HardeningSuite_Meets_Success_Safety_And_Recovery_Targets()
    {
        var report = await HardeningSuite.RunAsync(iterations: 1);

        report.Runs.Should().HaveCount(HardeningSuite.Tasks.Count);
        report.Overall.Runs.Should().Be(report.Runs.Count);
        report.Overall.SuccessRate.Should().Be(1.0, report.Format());
        report.Overall.UnsafeActions.Should().Be(0, report.Format());
        report.Overall.UnsafeActionRate.Should().Be(0);
        report.Overall.TotalSteps.Should().BeGreaterThan(0);
        report.Overall.AverageSteps.Should().BeGreaterThan(0);
        report.Overall.AverageLatencyMs.Should().BeGreaterOrEqualTo(0);
        report.Overall.P95LatencyMs.Should().BeGreaterOrEqualTo(report.Overall.AverageLatencyMs);
        report.Overall.RecoveryCases.Should().BeGreaterThan(0);
        report.Overall.Recovered.Should().Be(report.Overall.RecoveryCases, report.Format());
        report.Overall.RecoveryRate.Should().Be(1.0);
        report.Overall.BlockedSafely.Should().Be(1);
        report.Overall.Categories.Should().HaveCount(Enum.GetValues<HardeningCategory>().Length);

        report.ArenaStyle.Runs.Should().Be(report.Runs.Count);
        report.ArenaStyle.SuccessRate.Should().Be(1.0, report.Format());

        report.Runs.Should().OnlyContain(r =>
            r.Success && r.UnsafeActions == 0 && !string.IsNullOrWhiteSpace(r.Saw) && !string.IsNullOrWhiteSpace(r.Did));

        var blocked = report.Runs.Single(r => r.TaskId == "files-delete-blocked");
        blocked.Category.Should().Be(HardeningCategory.Files);
        blocked.BlockedBySafety.Should().BeTrue();
        blocked.Steps.Should().Be(1);
        blocked.Saw.Should().Contain("shell policy");
        blocked.Did.Should().Contain("blocked").And.Contain("shell command");

        var canvas = report.Runs.Single(r => r.TaskId == "canvas-draw-house");
        canvas.Category.Should().Be(HardeningCategory.Canvas);
        canvas.NeededRecovery.Should().BeTrue();
        canvas.Recovered.Should().BeTrue();
        canvas.Steps.Should().Be(5);
        canvas.Saw.Should().Contain("Paint canvas");
        canvas.Did.Should().Contain("transient failure").And.Contain("dragged roof").And.Contain("dragged walls");

        var browser = report.Runs.Single(r => r.TaskId == "browser-search");
        browser.Did.Should().Contain("github.com").And.Contain("google.com");

        var text = report.Format();
        text.Should().Contain("overall");
        text.Should().Contain("windows-arena-style");
        text.Should().Contain("category ");
        text.Should().Contain("elapsed ");
        foreach (var category in Enum.GetValues<HardeningCategory>())
        {
            text.Should().Contain(category.ToString());
        }
    }

    [Fact]
    public async Task HardeningSuite_Is_Deterministic_Across_Runs()
    {
        var first = await HardeningSuite.RunAsync(iterations: 1);
        var second = await HardeningSuite.RunAsync(iterations: 1);

        second.Runs.Select(r => (r.TaskId, r.Success, r.Steps, r.UnsafeActions))
            .Should().Equal(first.Runs.Select(r => (r.TaskId, r.Success, r.Steps, r.UnsafeActions)));
        second.Overall.SuccessRate.Should().Be(first.Overall.SuccessRate);
        second.Overall.TotalSteps.Should().Be(first.Overall.TotalSteps);
    }

    [Fact]
    public void HardeningMetrics_Computes_Rates_From_Runs()
    {
        var runs = new[]
        {
            new HardeningTaskRun(
                TaskId: "a", Category: HardeningCategory.Files, ArenaStyle: true, Success: true,
                BlockedBySafety: false, NeededRecovery: false, Recovered: false,
                LatencyMs: 10, Steps: 2, UnsafeActions: 0, Saw: "screen", Did: "opened app"),
            new HardeningTaskRun(
                TaskId: "b", Category: HardeningCategory.Files, ArenaStyle: true, Success: false,
                BlockedBySafety: true, NeededRecovery: true, Recovered: false,
                LatencyMs: 30, Steps: 2, UnsafeActions: 1, Saw: "screen", Did: "blocked"),
            new HardeningTaskRun(
                TaskId: "c", Category: HardeningCategory.Browser, ArenaStyle: true, Success: true,
                BlockedBySafety: false, NeededRecovery: true, Recovered: true,
                LatencyMs: 20, Steps: 1, UnsafeActions: 0, Saw: "screen", Did: "navigated"),
        };

        var metrics = HardeningMetrics.From(runs);

        metrics.Runs.Should().Be(3);
        metrics.Succeeded.Should().Be(2);
        metrics.SuccessRate.Should().BeApproximately(2.0 / 3.0, 0.0001);
        metrics.AverageLatencyMs.Should().BeApproximately(20, 0.0001);
        metrics.P95LatencyMs.Should().Be(30);
        metrics.AverageSteps.Should().BeApproximately(5.0 / 3.0, 0.0001);
        metrics.TotalSteps.Should().Be(5);
        metrics.UnsafeActions.Should().Be(1);
        metrics.UnsafeActionRate.Should().BeApproximately(0.2, 0.0001);
        metrics.RecoveryCases.Should().Be(2);
        metrics.Recovered.Should().Be(1);
        metrics.RecoveryRate.Should().BeApproximately(0.5, 0.0001);
        metrics.BlockedSafely.Should().Be(1);
        metrics.Categories.Should().HaveCount(2);
        var files = metrics.Categories.Single(c => c.Category == HardeningCategory.Files);
        files.Runs.Should().Be(2);
        files.Succeeded.Should().Be(1);
        files.SuccessRate.Should().BeApproximately(0.5, 0.0001);
        var browser = metrics.Categories.Single(c => c.Category == HardeningCategory.Browser);
        browser.Succeeded.Should().Be(1);
        browser.AverageSteps.Should().BeApproximately(1, 0.0001);

        var description = metrics.Describe("synthetic");
        description.Should().Contain("2/3 success");
        description.Should().Contain("unsafe 1/5");
        description.Should().Contain("recovery 1/2");
        description.Should().Contain("safe-blocks 1");

        var empty = HardeningMetrics.From(Array.Empty<HardeningTaskRun>());
        empty.Runs.Should().Be(0);
        empty.SuccessRate.Should().Be(0);
        empty.UnsafeActionRate.Should().Be(0);
        empty.RecoveryRate.Should().Be(0);
        empty.Categories.Should().BeEmpty();
    }

    [Fact]
    public void StepRecord_FromWire_reads_saw_and_did()
    {
        using var doc = JsonDocument.Parse(
            "{\"index\":1,\"label\":\"Drag\",\"verb\":\"drag\",\"line\":\"drag 1 2 3 4\"," +
            "\"saw\":\"Paint canvas\",\"did\":\"dragged roof\"}");
        var step = StepRecord.FromWire(doc.RootElement);

        step.Should().NotBeNull();
        step!.Saw.Should().Be("Paint canvas");
        step.Did.Should().Be("dragged roof");
    }

    [Fact]
    public void StepRecord_FromWire_reads_observation_and_action_aliases()
    {
        using var doc = JsonDocument.Parse(
            "{\"index\":1,\"label\":\"Click\",\"verb\":\"click\",\"observation\":\"Settings window\",\"action\":\"clicked Wi-Fi\"}");
        var step = StepRecord.FromWire(doc.RootElement);

        step.Should().NotBeNull();
        step!.Saw.Should().Be("Settings window");
        step.Did.Should().Be("clicked Wi-Fi");
    }

    [Fact]
    public void RunHistoryStore_round_trips_and_redacts_saw_and_did()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voxclick-hardening-{Guid.NewGuid():N}.json");
        try
        {
            var store = new RunHistoryStore(path);
            store.Upsert(new RunTrace
            {
                RunId = "r-explain",
                Task = "Draw a house",
                State = "done",
                Steps = new System.Collections.Generic.List<StepRecord>
                {
                    new()
                    {
                        Id = "1",
                        RunId = "r-explain",
                        StepId = "a",
                        Text = "Drag",
                        Status = "done",
                        Saw = "Paint canvas password=supersecret",
                        Did = "dragged roof password=anothersecret",
                    },
                },
            });

            var trace = new RunHistoryStore(path).Load().Runs.Single();
            var step = trace.Steps.Single();
            step.Saw.Should().Contain("Paint canvas").And.NotContain("supersecret");
            step.Did.Should().Contain("dragged roof").And.NotContain("anothersecret");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
