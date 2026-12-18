using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class PhaseABTests
{
    private static RouteDecision Route(string text) => CommandRouter.Route(text, hasGeminiKey: true);

    [Fact]
    public void Compiler_Makes_Opens_Independent_And_Interactions_Dependent()
    {
        var decisions = new[]
        {
            new RouteDecision { Kind = RouteKind.Local, Intent = "open", Target = "brave" },
            new RouteDecision { Kind = RouteKind.Local, Intent = "open", Target = "https://youtube.com/results?search_query=test" },
            new RouteDecision { Kind = RouteKind.Local, Intent = "type", Target = "hello" },
        };

        var plan = ActionPlanCompiler.FromDecisions("u1", 1, decisions);

        plan.Steps.Should().HaveCount(3);
        plan.Steps[0].DependsOn.Should().BeEmpty();
        plan.Steps[1].DependsOn.Should().BeEmpty();
        plan.Steps[2].DependsOn.Should().BeEquivalentTo(new[] { "s1", "s2" });
    }

    [Fact]
    public void Compiler_Preserves_Type_Payload_And_Original_Fallback()
    {
        var decision = new RouteDecision { Kind = RouteKind.Local, Intent = "type", Target = "hello" };
        var plan = ActionPlanCompiler.FromDecisions(
            "u-type",
            1,
            new[] { decision },
            allowModelFallback: true,
            originalText: "type hello");

        var step = plan.Steps.Should().ContainSingle().Subject;
        step.Target.Should().Be("hello");
        step.Text.Should().BeEmpty();
        step.FallbackText.Should().Be("type hello");
    }

    [Fact]
    public void Local_Split_Routes_Open_And_Play_To_Independent_Opens()
    {
        CommandRouter.TrySplitLocal(
            "open brave and then play any singer song",
            hasGeminiKey: true,
            hasPersonalCommand: null,
            out var parts).Should().BeTrue();

        parts.Should().HaveCount(2);
        parts[0].Intent.Should().Be("open");
        parts[0].Target.Should().Be("brave");
        parts[1].Intent.Should().Be("open");
        parts[1].Target.Should().Contain("youtube.com/results?search_query=any%20singer%20song");
    }

    [Fact]
    public async Task Scheduler_Runs_Independent_Opens_In_Parallel()
    {
        var openAStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var openBStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new ConcurrentBag<string>();

        using var scheduler = new ActionScheduler(async (step, token) =>
        {
            executed.Add(step.Target);
            if (step.Target == "a") openAStarted.TrySetResult(true);
            if (step.Target == "b") openBStarted.TrySetResult(true);
            await release.Task.WaitAsync(token);
        });

        var plan = new ActionPlan
        {
            UtteranceId = "u-par",
            Revision = 1,
            Steps = new[]
            {
                new PlanStep { Id = "s1", Action = "open", Target = "a", Order = 0 },
                new PlanStep { Id = "s2", Action = "open", Target = "b", Order = 1 },
            },
        };

        var submitted = scheduler.SubmitAsync(plan);
        await Task.WhenAll(openAStarted.Task, openBStarted.Task).WaitAsync(TimeSpan.FromSeconds(2));
        release.TrySetResult(true);
        await submitted.WaitAsync(TimeSpan.FromSeconds(2));

        executed.Should().BeEquivalentTo(new[] { "a", "b" });
        scheduler.ExecutedSteps.Should().Be(2);
    }

    [Fact]
    public async Task Scheduler_Waits_For_Dependencies_Before_Interaction()
    {
        var openStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOpen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();

        using var scheduler = new ActionScheduler(async (step, token) =>
        {
            if (step.Action == "open")
            {
                order.Enqueue("open-start");
                openStarted.TrySetResult(true);
                await releaseOpen.Task.WaitAsync(token);
                order.Enqueue("open-end");
            }
            else
            {
                order.Enqueue("type");
            }
        });

        var plan = new ActionPlan
        {
            UtteranceId = "u-order",
            Revision = 1,
            Steps = new[]
            {
                new PlanStep { Id = "s1", Action = "open", Target = "notepad", Order = 0 },
                new PlanStep { Id = "s2", Action = "type", Target = "hello", DependsOn = new[] { "s1" }, Order = 1 },
            },
        };

        var submitted = scheduler.SubmitAsync(plan);
        await openStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(40);
        order.Should().NotContain("type");
        releaseOpen.TrySetResult(true);
        await submitted.WaitAsync(TimeSpan.FromSeconds(2));

        order.Should().ContainInOrder("open-start", "open-end", "type");
    }

    [Fact]
    public async Task Scheduler_Rejects_Stale_Revision_And_Cancels_Previous()
    {
        var oldStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new ConcurrentBag<string>();

        using var scheduler = new ActionScheduler(async (step, token) =>
        {
            if (step.Target == "old")
            {
                oldStarted.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    oldCanceled.TrySetResult(true);
                    throw;
                }
            }
            executed.Add(step.Target);
        });

        var rev1 = scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-rev",
            Revision = 1,
            Steps = new[] { new PlanStep { Id = "s1", Action = "open", Target = "old", Order = 0 } },
        });
        await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var rev2 = scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-rev",
            Revision = 2,
            Steps = new[] { new PlanStep { Id = "s1", Action = "open", Target = "new", Order = 0 } },
        });
        await rev2.WaitAsync(TimeSpan.FromSeconds(2));
        await oldCanceled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await rev1.WaitAsync(TimeSpan.FromSeconds(2));

        await scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-rev",
            Revision = 1,
            Steps = new[] { new PlanStep { Id = "s1", Action = "open", Target = "stale", Order = 0 } },
        });

        executed.Should().ContainSingle().Which.Should().Be("new");
        scheduler.RejectedPlans.Should().Be(1);
    }

    [Fact]
    public async Task Scheduler_Dedupes_Completed_Fingerprints_Across_Submissions()
    {
        var count = 0;
        using var scheduler = new ActionScheduler((step, token) =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        });

        ActionPlan Make(int revision) => new()
        {
            UtteranceId = "u-dedupe",
            Revision = revision,
            Steps = new[]
            {
                new PlanStep { Id = "s1", Action = "open", Target = "notepad", Order = 0 },
                new PlanStep { Id = "s2", Action = "type", Text = "hello", DependsOn = new[] { "s1" }, Order = 1 },
            },
        };

        await scheduler.SubmitAsync(Make(1));
        await scheduler.SubmitAsync(Make(1));
        await scheduler.SubmitAsync(Make(2));

        count.Should().Be(2);
        scheduler.SkippedSteps.Should().BeGreaterOrEqualTo(4);
    }

    [Fact]
    public void WindowReadiness_Requires_Change_And_Name_Match()
    {
        WindowReadinessPolicy.ShouldAccept("Old (old)", "Old (old)", "Notepad").Should().BeFalse();
        WindowReadinessPolicy.ShouldAccept("Old (old)", "Untitled - Notepad (notepad)", "Notepad").Should().BeTrue();
        WindowReadinessPolicy.ShouldAccept("Old (old)", "Settings (SystemSettings)", "Notepad").Should().BeFalse();
    }

    [Fact]
    public void DynamicAgent_Parses_Planner_Json_And_Streams_Steps()
    {
        var firstPartial = "{\"reply\":\"ok\",\"steps\":[{\"action\":\"open\",\"target\":\"notepad\"},";
        DynamicAgent.TryParseCompletedPlanSteps(firstPartial, 0, out var first).Should().BeTrue();
        first.Should().ContainSingle();
        first[0].Action.Should().Be("open");
        first[0].Target.Should().Be("notepad");

        var completed = "{\"reply\":\"ok\",\"steps\":[{\"action\":\"open\",\"target\":\"notepad\"},{\"action\":\"type\",\"text\":\"hello\"}]}";
        DynamicAgent.TryParseCompletedPlanSteps(completed, 1, out var second).Should().BeTrue();
        second.Should().ContainSingle();
        second[0].Action.Should().Be("type");
        second[0].Text.Should().Be("hello");
        second[0].DependsOn.Should().Contain("s1");

        var all = DynamicAgent.ParsePlanJson(completed);
        all.Should().HaveCount(2);
        all[1].DependsOn.Should().Contain("s1");
    }

    [Fact]
    public void RemainingTaskFromHypothesis_Skips_Executed_Local_Prefix()
    {
        var executed = new List<string> { "open brave" };
        var remaining = StreamingCommandExtractor.RemainingTaskFromHypothesis(
            "open brave and summarize the current page",
            executed,
            Route);

        remaining.Should().Be("summarize the current page");
    }

    [Fact]
    public void Router_Play_And_Navigate_Are_Semantic_Local_Routes()
    {
        var play = Route("play any singer song");
        play.Kind.Should().Be(RouteKind.Local);
        play.Intent.Should().Be("open");
        play.Target.Should().Be("https://www.youtube.com/results?search_query=any%20singer%20song");

        var spotify = Route("play lofi beats on spotify");
        spotify.Kind.Should().Be(RouteKind.Local);
        spotify.Target.Should().Be("https://open.spotify.com/search/lofi%20beats");

        var navigate = Route("navigate to github");
        navigate.Kind.Should().Be(RouteKind.Local);
        navigate.Intent.Should().Be("open");
        navigate.Target.Should().Be("https://github.com");
    }

    [Fact]
    public async Task SpeculativeCoordinator_Submits_Partial_Prefix_And_Suppresses_Stale_Runs()
    {
        var submitted = new ConcurrentQueue<(string Utterance, int Revision, string FirstTarget)>();
        var firstRunStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRunCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        using var coordinator = new SpeculativePlanCoordinator(
            async (utteranceId, revision, text, onPartial, token) =>
            {
                var call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    firstRunStarted.TrySetResult(true);
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token);
                    }
                    catch (OperationCanceledException)
                    {
                        firstRunCanceled.TrySetResult(true);
                        throw;
                    }
                }

                var partial = new ActionPlan
                {
                    UtteranceId = utteranceId,
                    Revision = revision,
                    Speculative = true,
                    Steps = new[] { new PlanStep { Id = "s1", Action = "open", Target = "youtube.com" } },
                };
                onPartial(partial);
                return partial;
            },
            plan => submitted.Enqueue((plan.UtteranceId, plan.Revision, plan.Steps[0].Target)),
            debounceMs: 0);

        coordinator.OnUpdate(new VoicePlanSignal
        {
            UtteranceId = "u-spec",
            Kind = VoiceSignalKind.Speculative,
            Revision = 1,
            Text = "first hypothesis about playing music",
        });
        await firstRunStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        coordinator.OnUpdate(new VoicePlanSignal
        {
            UtteranceId = "u-spec",
            Kind = VoiceSignalKind.Speculative,
            Revision = 2,
            Text = "second hypothesis about playing music",
        });
        await coordinator.CurrentTask.WaitAsync(TimeSpan.FromSeconds(2));
        await firstRunCanceled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        submitted.Should().NotBeEmpty();
        submitted.Should().OnlyContain(s => s.Revision == 2);
        coordinator.StartedCount.Should().Be(2);
    }

    [Fact]
    public async Task SpeculativeCoordinator_OnFinal_Cancels_InFlight_Speculation()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var submitCount = 0;

        using var coordinator = new SpeculativePlanCoordinator(
            async (utteranceId, revision, text, onPartial, token) =>
            {
                started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return null;
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult(true);
                    throw;
                }
            },
            plan => Interlocked.Increment(ref submitCount),
            debounceMs: 0);

        coordinator.OnUpdate(new VoicePlanSignal
        {
            UtteranceId = "u-final",
            Kind = VoiceSignalKind.Speculative,
            Revision = 1,
            Text = "summarize everything on the screen",
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        coordinator.OnFinal(new VoicePlanSignal
        {
            UtteranceId = "u-final",
            Kind = VoiceSignalKind.FinalTask,
            Revision = 2,
            Text = "summarize everything on the screen",
            IsFinal = true,
        });
        await coordinator.CurrentTask.WaitAsync(TimeSpan.FromSeconds(2));
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        submitCount.Should().Be(0);
    }
}
