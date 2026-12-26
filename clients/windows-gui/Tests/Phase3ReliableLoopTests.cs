using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class Phase3ReliableLoopTests
{
    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "voxclick-hints-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void RunState_Tracks_Goal_Steps_Failures_And_Caps_History()
    {
        var state = new AgentRunState();
        state.SetGoal("draw a house in paint");
        state.SetVisible("Untitled - Paint (paintdotnet)", "Canvas, Brushes, Layers");
        for (var i = 0; i < AgentRunState.MaxCompletedSteps + 4; i++)
        {
            state.RecordCompleted($"step {i}");
        }
        for (var i = 0; i < AgentRunState.MaxFailedAttempts + 3; i++)
        {
            state.RecordFailed($"fail {i}");
        }
        state.RecordRepair();
        state.Complete();

        state.Status.Should().Be("done");
        state.CompletedSteps.Should().HaveCount(AgentRunState.MaxCompletedSteps);
        state.CompletedSteps.First().Should().Be("step 4");
        state.FailedAttempts.Should().HaveCount(AgentRunState.MaxFailedAttempts);
        state.FailedAttempts.First().Should().Be("fail 3");
        state.RepairsUsed.Should().Be(1);

        var task = state.ToTaskState();
        task.Goal.Should().Be("draw a house in paint");
        task.Status.Should().Be("done");
        task.StepsDone.Should().HaveCount(12);
        task.FailedSteps.Should().HaveCount(8);
        task.Window.Should().Be("Untitled - Paint (paintdotnet)");
        task.VisibleLabels.Should().Be("Canvas, Brushes, Layers");
    }

    [Fact]
    public void RunState_ToTaskState_Redacts_Secrets_And_Fail_Stores_Reason()
    {
        var state = new AgentRunState();
        state.SetGoal("open notepad and type password=supersecret123");
        state.RecordCompleted("typed sk-abcdefghijklmnopqrstuvwxyz");
        state.Fail("could not find the button");

        state.Status.Should().Be("failed");
        state.FailedAttempts.Last().Should().Be("could not find the button");

        var task = state.ToTaskState();
        task.Goal.Should().NotContain("supersecret123");
        task.StepsDone.Single().Should().NotContain("sk-abcdefghijklmnopqrstuvwxyz");
    }

    [Fact]
    public void RunState_CompilePrompt_Drops_Oldest_Steps_And_Honors_Budget()
    {
        var state = new AgentRunState();
        state.SetGoal("finish the report");
        state.SetVisible("Report.docx - Word (winword)", "File Home Insert");
        for (var i = 0; i < 12; i++)
        {
            state.RecordCompleted($"completed step {i} with a fairly long description");
        }
        state.RecordFailed("click Save did not open the dialog");

        var prompt = state.CompilePrompt();
        prompt.Should().Contain("Background state:");
        prompt.Should().Contain("Goal: finish the report");
        prompt.Should().Contain("Visible window: Report.docx - Word (winword)");
        prompt.Should().Contain("Failed attempts (1):");
        prompt.Should().Contain("Completed steps");
        prompt.Should().Contain("completed step 11");
        prompt.Should().NotContain("completed step 0 ");
        prompt.Length.Should().BeLessOrEqualTo(AgentRunState.DefaultPromptChars);

        var tight = state.CompilePrompt(260);
        tight.Length.Should().BeLessOrEqualTo(260);
        tight.Should().Contain("Background state:");
    }

    [Fact]
    public void RunState_CompilePrompt_Empty_State_Has_No_Noise()
    {
        var state = new AgentRunState();
        var empty = state.CompilePrompt();
        empty.Should().Contain("Background state:");
        empty.Should().NotContain("Goal");
        empty.Should().NotContain("Completed steps");
        empty.Should().NotContain("Failed attempts");
        state.SetGoal("hello");
        var prompt = state.CompilePrompt();
        prompt.Should().Contain("Goal: hello");
        prompt.Should().Contain("Status: running");
        prompt.Should().NotContain("Completed steps");
        prompt.Should().NotContain("Failed attempts");
    }

    [Fact]
    public void Verifier_Failed_Output_Is_A_Failure_With_Reason()
    {
        var result = AgentVerifier.Verify("open", "open notepad", "no installed app named notepad", visualChanged: true);
        result.Status.Should().Be(AgentVerificationStatus.Failed);
        result.Reason.Should().Contain("no installed app");

        var failedLine = AgentVerifier.Verify("click", "click FAILED", null, visualChanged: false);
        failedLine.Failed.Should().BeTrue();
    }

    [Fact]
    public void Verifier_WaitFor_And_Non_Visual_Actions_Succeed_Without_Change()
    {
        AgentVerifier.Verify("wait_for", "wait_for element Save", "condition met", false)
            .Status.Should().Be(AgentVerificationStatus.Succeeded);
        AgentVerifier.Verify("scroll", "scroll down", null, false)
            .Status.Should().Be(AgentVerificationStatus.Succeeded);
        AgentVerifier.Verify("hover", "hover Tools", null, false)
            .Status.Should().Be(AgentVerificationStatus.Succeeded);
        AgentVerifier.Verify("key", "press ctrl+s", null, false)
            .Status.Should().Be(AgentVerificationStatus.Succeeded);
    }

    [Fact]
    public void Verifier_Click_Or_Type_Without_Change_Is_A_NoOp_Unless_Output_Confirms()
    {
        var noop = AgentVerifier.Verify("click", "click Save", null, visualChanged: false);
        noop.Status.Should().Be(AgentVerificationStatus.NoOp);
        noop.Reason.Should().Contain("no visible change");

        AgentVerifier.Verify("type", "type hello", null, false)
            .Status.Should().Be(AgentVerificationStatus.NoOp);
        AgentVerifier.Verify("open", "open paint", null, false)
            .Status.Should().Be(AgentVerificationStatus.NoOp);

        AgentVerifier.Verify("click", "click Save", "Clicked \"Save\"", false)
            .Status.Should().Be(AgentVerificationStatus.Succeeded);
        AgentVerifier.Verify("open", "open paint", "opened paint", false)
            .Status.Should().Be(AgentVerificationStatus.Succeeded);
        AgentVerifier.Verify("click", "click Save", null, visualChanged: true)
            .Status.Should().Be(AgentVerificationStatus.Succeeded);
    }

    [Fact]
    public void NoVisibleChange_Repair_Is_Bounded_And_Explains_What_To_Do()
    {
        var first = AgentRepairPolicy.NoVisibleChange("click", 0);
        first.ShouldRepair.Should().BeTrue();
        first.Hint.Should().Contain("screen and window did not change");
        first.Hint.Should().Contain("do not repeat");

        AgentRepairPolicy.NoVisibleChange("click", AgentRepairPolicy.MaxRepairs)
            .ShouldRepair.Should().BeFalse();
    }

    [Fact]
    public void StuckDetector_Catches_Repeated_And_A_B_A_Loops_On_Unchanged_Screen()
    {
        var detector = new AgentStuckDetector();

        detector.Record("click:10,20", "hash-a").IsStuck.Should().BeFalse();
        var second = detector.Record("click:10,20", "hash-a");
        second.IsStuck.Should().BeTrue();
        second.RepeatCount.Should().Be(1);

        // Different screen state means it was not actually stuck.
        detector.Record("click:10,20", "hash-b").IsStuck.Should().BeFalse();

        // A -> B -> A on the same unchanged screen is still a loop.
        detector.Reset();
        detector.Record("click:1,1", "same").IsStuck.Should().BeFalse();
        detector.Record("type:hello", "same").IsStuck.Should().BeFalse();
        var loop = detector.Record("click:1,1", "same");
        loop.IsStuck.Should().BeTrue();
        loop.Signature.Should().Be("click:1,1");
    }

    [Fact]
    public void StuckDetector_Evicts_Old_Entries_And_Ignores_Blank_Signature()
    {
        var detector = new AgentStuckDetector(window: 2);
        detector.Record("click:1,1", "same");
        detector.Record("type:x", "same");
        detector.Record("key:enter", "same");
        detector.HistoryCount.Should().Be(2);

        // The first click has rolled out of the window.
        detector.Record("click:1,1", "same").IsStuck.Should().BeFalse();

        detector.Record("   ", "same").IsStuck.Should().BeFalse();
        detector.HistoryCount.Should().Be(0);
    }

    [Fact]
    public void AppKeyForWindow_Uses_Process_When_Present_And_Window_Title_Otherwise()
    {
        AppHintStore.AppKeyForWindow("Untitled - Notepad (notepad)").Should().Be("app:notepad");
        AppHintStore.AppKeyForWindow("doc.pdf - Microsoft Edge (msedge)").Should().Be("app:msedge");
        AppHintStore.AppKeyForWindow("Weird Window Title").Should().Be("win:weird window title");
        AppHintStore.AppKeyForWindow("   ").Should().BeEmpty();
    }

    [Fact]
    public void SafeStep_Never_Stores_Typed_Content_Coordinates_Or_Shell_Commands()
    {
        AppHintStore.SafeStep("type", target: "secret", textLength: 14).Should().Be("type 14 chars");
        AppHintStore.SafeStep("click", target: "Save").Should().Be("click 'Save'");
        AppHintStore.SafeStep("double_click", target: "Layer 1").Should().Be("double click 'Layer 1'");
        AppHintStore.SafeStep("drag").Should().Be("drag");
        AppHintStore.SafeStep("key", key: "ctrl+s").Should().Be("press ctrl+s");
        AppHintStore.SafeStep("scroll", direction: "down").Should().Be("scroll down");
        AppHintStore.SafeStep("open", target: "paint").Should().Be("open paint");
        AppHintStore.SafeStep("uia", target: "Save", operation: "invoke").Should().Be("uia invoke Save");
        AppHintStore.SafeStep("window", target: "Paint", operation: "focus").Should().Be("window focus Paint");
        AppHintStore.SafeStep("wait_for", target: "Save", condition: "element").Should().Be("wait_for element Save");
        AppHintStore.SafeStep("powershell", target: "rm -rf /").Should().BeEmpty();
        AppHintStore.SafeStep("say", target: "hello").Should().BeEmpty();
        AppHintStore.SafeStep("type", target: "password=hunter2", textLength: 3)
            .Should().Be("type 3 chars");
    }

    [Fact]
    public void AppHints_Persist_Redact_Rank_And_Clear()
    {
        var dir = NewTempDir();
        var path = Path.Combine(dir, "app-hints.json");
        try
        {
            var store = new AppHintStore(path);
            store.RecordSuccessfulRun(
                "Untitled - Paint (paintdotnet)",
                "draw a house",
                new[] { "open paint", "click 'Brushes'", "drag" }).Should().NotBeNull();
            store.RecordSuccessfulRun(
                "Untitled - Paint (paintdotnet)",
                "save the picture as png",
                new[] { "press ctrl+s", "click 'Save'" });
            store.RecordSuccessfulRun(
                "Inbox - Gmail (chrome)",
                "send email",
                new[] { "click 'Compose'" });
            store.RecordSuccessfulRun(
                "Secret - Notepad (notepad)",
                "type password=supersecret123",
                new[] { "type 20 chars" });
            store.RecordSuccessfulRun(
                "Untitled - Paint (paintdotnet)",
                "draw a house",
                new[] { "open paint", "click 'Brushes'", "drag" }).Should().NotBeNull();

            File.Exists(path).Should().BeTrue();
            var reloaded = new AppHintStore(path);
            reloaded.Hints.Should().HaveCount(4);
            var house = reloaded.Hints.Single(h => h.Goal == "draw a house");
            house.SuccessCount.Should().Be(2);
            house.Steps.Should().Equal("open paint", "click 'Brushes'", "drag");
            reloaded.Hints.Single(h => h.Window.Contains("Notepad"))
                .Goal.Should().NotContain("supersecret123");

            // Only hints for the same app are shown, and the goal match ranks first.
            var paintHints = reloaded.FormatForWindow("Untitled - Paint (paintdotnet)", "please draw a house");
            paintHints.Should().Contain("untrusted local data");
            var houseIndex = paintHints.IndexOf("Past goal \"draw a house\"", StringComparison.Ordinal);
            var saveIndex = paintHints.IndexOf("Past goal \"save the picture", StringComparison.Ordinal);
            houseIndex.Should().BeGreaterOrEqualTo(0);
            saveIndex.Should().BeGreaterThan(houseIndex);
            paintHints.Should().NotContain("send email");

            reloaded.FormatForWindow("Inbox - Gmail (chrome)", "x")
                .Should().Contain("send email")
                .And.NotContain("draw a house");

            reloaded.FormatForWindow("Other (other)", "anything").Should().BeEmpty();
            reloaded.FormatForWindow("Untitled - Paint (paintdotnet)", "draw", maxChars: 120)
                .Length.Should().BeLessOrEqualTo(120);

            reloaded.Clear();
            reloaded.Hints.Should().BeEmpty();
            File.Exists(path).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AppHints_Cap_Per_App_And_Handle_Broken_Files_Safely()
    {
        var dir = NewTempDir();
        var path = Path.Combine(dir, "app-hints.json");
        try
        {
            var store = new AppHintStore(path);
            for (var i = 0; i < AppHintStore.MaxHintsPerApp + 5; i++)
            {
                store.RecordSuccessfulRun("Paint (paintdotnet)", $"goal {i}", new[] { "click 'A'" });
            }
            store.Hints.Should().HaveCount(AppHintStore.MaxHintsPerApp);

            // Corrupt file: safe load means no hints, and new runs still work.
            File.WriteAllText(path, "{not valid json");
            var broken = new AppHintStore(path);
            broken.Hints.Should().BeEmpty();
            broken.RecordSuccessfulRun("Paint (paintdotnet)", "fresh goal", new[] { "click 'B'" })
                .Should().NotBeNull();
            broken.Hints.Should().ContainSingle();

            var wrongVersion = Path.Combine(dir, "wrong-version.json");
            File.WriteAllText(wrongVersion, "{\"Version\":99,\"Hints\":[{\"Window\":\"Paint (paintdotnet)\",\"Goal\":\"x\",\"Steps\":[\"click 'A'\"]}]}");
            new AppHintStore(wrongVersion).Hints.Should().BeEmpty();

            new AppHintStore(Path.Combine(dir, "missing.json")).Hints.Should().BeEmpty();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AppHints_Reject_Empty_Goal_Or_No_Useful_Steps()
    {
        var dir = NewTempDir();
        var path = Path.Combine(dir, "app-hints.json");
        try
        {
            var store = new AppHintStore(path);
            store.RecordSuccessfulRun("Paint (paintdotnet)", "  ", new[] { "click 'A'" }).Should().BeNull();
            store.RecordSuccessfulRun("Paint (paintdotnet)", "draw", new[] { "  " }).Should().BeNull();
            store.RecordSuccessfulRun("", "draw", new[] { "click 'A'" }).Should().BeNull();
            store.Hints.Should().BeEmpty();
            File.Exists(path).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Scheduler_NonRetryable_Failure_Skips_Dependents_And_Reports_Once()
    {
        var ran = new List<string>();
        var reported = new List<string>();
        using var scheduler = new ActionScheduler(
            (step, token) =>
            {
                lock (ran) ran.Add(step.Id);
                if (step.Id == "root")
                {
                    return Task.FromException(new PlanStepFailedException("target not found", retryable: false));
                }
                return Task.CompletedTask;
            },
            allowParallel: true,
            onFinalFailure: step => { lock (reported) reported.Add(step.Id); });

        var plan = new ActionPlan
        {
            UtteranceId = "u-nonretry",
            Revision = 1,
            Speculative = false,
            Steps = new[]
            {
                new PlanStep { Id = "root", Action = "click", Target = "missing", Order = 0 },
                new PlanStep
                {
                    Id = "dependent",
                    Action = "type",
                    Text = "hello",
                    Order = 1,
                    DependsOn = new[] { "root" },
                },
            },
        };

        await scheduler.SubmitAsync(plan);
        ran.Should().Equal("root");
        reported.Should().Equal("root");
        scheduler.ExecutedSteps.Should().Be(1);

        // A second final submission of the same failed non-retryable step does
        // not execute it again or report a second failure.
        await scheduler.SubmitAsync(plan);
        ran.Should().Equal("root");
        reported.Should().Equal("root");
    }

    [Fact]
    public async Task Scheduler_Retryable_Failure_Retries_On_Final_Plan_And_Reports_When_Exhausted()
    {
        var attempts = 0;
        var reported = new List<string>();
        using var scheduler = new ActionScheduler(
            (step, token) =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromException(new PlanStepFailedException("transient", retryable: true));
            },
            allowParallel: true,
            onFinalFailure: step => reported.Add(step.Id));

        var step = new PlanStep { Id = "s1", Action = "open", Target = "paint", Order = 0 };
        var partial = new ActionPlan
        {
            UtteranceId = "u-retryable",
            Revision = 1,
            Speculative = true,
            Steps = new[] { step },
        };
        var final = new ActionPlan
        {
            UtteranceId = "u-retryable",
            Revision = 1,
            Speculative = false,
            Steps = new[] { step },
        };

        await scheduler.SubmitAsync(partial);
        attempts.Should().Be(1);
        reported.Should().BeEmpty();

        await scheduler.SubmitAsync(final);
        attempts.Should().Be(2);
        reported.Should().Equal("s1");

        await scheduler.SubmitAsync(final);
        attempts.Should().Be(2);
        reported.Should().Equal("s1");
    }

    [Fact]
    public async Task Scheduler_Aborted_Or_Cancelled_Step_Does_Not_Report_Failure()
    {
        var reported = new List<string>();
        using var scheduler = new ActionScheduler(
            (step, token) =>
            {
                if (step.Id == "denied")
                {
                    return Task.FromException(new OperationCanceledException("denied"));
                }
                return Task.CompletedTask;
            },
            allowParallel: true,
            onFinalFailure: step => reported.Add(step.Id));

        await scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-abort",
            Revision = 1,
            Speculative = false,
            Steps = new[] { new PlanStep { Id = "denied", Action = "shell", Command = "echo hi", Order = 0 } },
        });

        scheduler.ExecutedSteps.Should().Be(1);
        reported.Should().BeEmpty();
    }

    [Fact]
    public async Task Scheduler_Dependent_Failure_Does_Not_Mask_Prerequisite_Or_Double_Report()
    {
        var reported = new List<string>();
        using var scheduler = new ActionScheduler(
            (step, token) =>
            {
                if (step.Id == "root")
                {
                    return Task.FromException(new PlanStepFailedException("root failed", retryable: false));
                }
                return Task.CompletedTask;
            },
            allowParallel: true,
            onFinalFailure: step => reported.Add(step.Id));

        await scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-cascade",
            Revision = 1,
            Speculative = false,
            Steps = new[]
            {
                new PlanStep { Id = "root", Action = "open", Target = "paint", Order = 0 },
                new PlanStep { Id = "a", Action = "click", Target = "x", Order = 1, DependsOn = new[] { "root" } },
                new PlanStep { Id = "b", Action = "click", Target = "y", Order = 2, DependsOn = new[] { "a" } },
            },
        });

        reported.Should().Equal("root");
    }
}
