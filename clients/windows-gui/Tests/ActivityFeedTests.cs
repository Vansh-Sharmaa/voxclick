using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FluentAssertions;
using VoxClick.Windows;
using VoxClick.Windows.UI;
using Xunit;

namespace VoxClick.Windows.Tests;

public class ActivityFeedTests
{
    [Fact]
    public void StepRecord_FromWire_reads_enriched_plan_lifecycle_fields()
    {
        using var doc = JsonDocument.Parse(
            "{\"index\":2,\"label\":\"Click\",\"verb\":\"click\",\"line\":\"click 30 30\"," +
            "\"cmd_id\":\"c_000000000002\",\"status\":\"running\",\"step_id\":\"b\"," +
            "\"run_id\":\"r1\",\"task_id\":\"42\",\"worker\":\"operator\",\"app\":\"Gmail\",\"lane\":\"operator\"," +
            "\"parallel\":true,\"duration_ms\":42.5,\"error\":\"\"}");
        var step = StepRecord.FromWire(doc.RootElement);

        step.Should().NotBeNull();
        step!.Id.Should().Be("2");
        step.CmdId.Should().Be("c_000000000002");
        step.Status.Should().Be("running");
        step.Ok.Should().BeTrue();
        step.StepId.Should().Be("b");
        step.RunId.Should().Be("r1");
        step.TaskId.Should().Be("42");
        step.Worker.Should().Be("operator");
        step.AppName.Should().Be("Gmail");
        step.Lane.Should().Be("operator");
        step.Parallel.Should().BeTrue();
        step.DurationMs.Should().Be(42.5);
        step.Key.Should().Be("r1:b");
    }

    [Fact]
    public void StepRecord_FromWire_marks_failed_steps()
    {
        using var doc = JsonDocument.Parse(
            "{\"index\":3,\"label\":\"Open Gmail\",\"verb\":\"open\",\"line\":\"open \\\"Gmail\\\"\"," +
            "\"status\":\"failed\",\"error\":\"denied by the safety gate\",\"step_id\":\"a\",\"run_id\":\"r1\"}");
        var step = StepRecord.FromWire(doc.RootElement);

        step.Should().NotBeNull();
        step!.Status.Should().Be("failed");
        step.Ok.Should().BeFalse();
        step.Error.Should().Be("denied by the safety gate");
        step.Key.Should().Be("r1:a");
    }

    [Fact]
    public void StepRecord_ApplyClock_maps_wire_milliseconds_to_seconds()
    {
        using var doc = JsonDocument.Parse(
            "{\"cmd_id\":\"c_1\",\"obs\":1000,\"net\":200,\"inf\":500,\"disp\":50,\"app\":null,\"fb\":300}");
        var step = new StepRecord { CmdId = "c_1" };

        step.ApplyClock(doc.RootElement).Should().BeTrue();

        step.See.Should().Be(1.0);
        step.Send.Should().Be(0.2);
        step.Think.Should().Be(0.5);
        step.Act.Should().Be(0.05);
        step.App.Should().BeNull();
        step.Check.Should().Be(0.3);
    }

    [Fact]
    public void RecoveryCardRecord_FromWire_reads_resumed_and_abandoned_steps()
    {
        using var doc = JsonDocument.Parse(
            "{\"run_id\":\"r1\",\"summary\":\"run r1: 1 safe step(s) can resume; 1 side-effecting step(s) were left in flight and will not replay\"," +
            "\"auto_resumed\":true,\"completed\":0," +
            "\"resume\":[{\"step_id\":\"a\",\"action\":\"inspect\",\"line\":\"inspect 10 10 20 20\",\"safe\":true}]," +
            "\"abandoned\":[{\"step_id\":\"b\",\"action\":\"click\",\"line\":\"click 30 30\",\"safe\":false}]}");
        var card = RecoveryCardRecord.FromWire(doc.RootElement);

        card.Should().NotBeNull();
        card!.RunId.Should().Be("r1");
        card.AutoResumed.Should().BeTrue();
        card.Resume.Should().ContainSingle().Which.StepId.Should().Be("a");
        card.Abandoned.Should().ContainSingle().Which.Action.Should().Be("click");
        card.Completed.Should().Be(0);
    }

    [Fact]
    public void RunHistoryStore_round_trips_upserts_and_redacts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voxclick-history-{Guid.NewGuid():N}.json");
        try
        {
            var store = new RunHistoryStore(path);
            var older = new RunTrace
            {
                RunId = "r1",
                Task = "Open Gmail",
                State = "failed",
                Started = new DateTime(2026, 1, 1, 10, 0, 0),
                Steps = new List<StepRecord>
                {
                    new()
                    {
                        Id = "1",
                        RunId = "r1",
                        StepId = "a",
                        Text = "Open Gmail",
                        Line = "open \"Gmail\" password=supersecret",
                        Status = "failed",
                        Via = "open",
                        AppName = "Gmail",
                        DurationMs = 120,
                        Error = "denied",
                    },
                },
            };
            store.Upsert(older);
            var newer = new RunTrace
            {
                RunId = "r2",
                Task = "Plan",
                State = "done",
                Started = new DateTime(2026, 1, 1, 11, 0, 0),
            };
            store.Upsert(newer);

            var loaded = new RunHistoryStore(path).Load();
            loaded.Runs.Should().HaveCount(2);
            loaded.Runs[0].RunId.Should().Be("r2");
            loaded.Runs[1].RunId.Should().Be("r1");
            loaded.Runs[1].Steps.Should().ContainSingle();
            loaded.Runs[1].Steps[0].Error.Should().Be("denied");
            loaded.Runs[1].Steps[0].Line.Should().NotContain("supersecret");
            loaded.Runs[1].Steps[0].DurationMs.Should().Be(120);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void StepVisuals_map_apps_and_verbs_to_distinct_icons()
    {
        StepVisuals.For("Gmail", "open").Icon.Should().Be(AppIconKind.Send);
        StepVisuals.For("https://youtube.com", "open").Icon.Should().Be(AppIconKind.Play);
        StepVisuals.For("Chrome", "open").Icon.Should().Be(AppIconKind.Globe);
        StepVisuals.For("Calendar", "open").Icon.Should().Be(AppIconKind.History);
        StepVisuals.For("", "say").Icon.Should().Be(AppIconKind.Speaker);
        StepVisuals.For("", "click").Icon.Should().Be(AppIconKind.Pointer);
        StepVisuals.Duration(42.4).Should().Be("42ms");
        StepVisuals.Duration(1500).Should().Be("1.5s");
    }
}
