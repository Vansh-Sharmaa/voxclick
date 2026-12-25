using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class Phase3StreamingTests
{
    [Fact]
    public void PlanParser_Uses_Actual_Previous_Id_For_Implicit_Dependency()
    {
        var steps = DynamicAgent.ParsePlanJson(
            "{\"reply\":\"ok\",\"steps\":[" +
            "{\"id\":\"open1\",\"action\":\"open\",\"target\":\"notepad\"}," +
            "{\"id\":\"type1\",\"action\":\"type\",\"text\":\"hello\"}]}");

        steps.Should().HaveCount(2);
        steps[1].DependsOn.Should().ContainSingle().Which.Should().Be("open1");
    }

    [Fact]
    public void StreamingPlanParser_Consumes_Malformed_Object_And_Does_Not_Duplicate_Steps()
    {
        var partial1 = "{\"reply\":\"ok\",\"steps\":[" +
                       "{\"foo\":\"bar\"}," +
                       "{\"id\":\"open1\",\"action\":\"open\",\"target\":\"notepad\"},";
        var partial2 = partial1 +
                       "{\"id\":\"type1\",\"action\":\"type\",\"text\":\"hello\"}]}";

        var emitted = new List<PlanStep>();
        DynamicAgent.TryParseCompletedPlanSteps(partial1, 0, out var batch1, out var consumed1)
            .Should().BeTrue();
        emitted.AddRange(batch1);
        consumed1.Should().Be(2);
        emitted.Select(s => s.Id).Should().Equal("open1");

        DynamicAgent.TryParseCompletedPlanSteps(partial2, consumed1, out var batch2, out var consumed2)
            .Should().BeTrue();
        emitted.AddRange(batch2);
        consumed2.Should().Be(3);
        emitted.Select(s => s.Id).Should().Equal("open1", "type1");
        emitted[1].DependsOn.Should().ContainSingle().Which.Should().Be("open1");

        DynamicAgent.TryParseCompletedPlanSteps(partial2, consumed2, out var batch3, out var consumed3)
            .Should().BeFalse();
        batch3.Should().BeEmpty();
        consumed3.Should().Be(3);
    }

    [Fact]
    public void StreamingPlanParser_Advances_Past_Malformed_Leading_Object()
    {
        var malformed = "{\"reply\":\"ok\",\"steps\":[{\"foo\":\"bar\"},";
        DynamicAgent.TryParseCompletedPlanSteps(malformed, 0, out var first, out var consumed)
            .Should().BeFalse();
        first.Should().BeEmpty();
        consumed.Should().Be(1);

        var next = malformed + "{\"action\":\"open\",\"target\":\"notepad\"}]}";
        DynamicAgent.TryParseCompletedPlanSteps(next, consumed, out var second, out var consumed2)
            .Should().BeTrue();
        second.Should().ContainSingle().Which.Target.Should().Be("notepad");
        consumed2.Should().Be(2);
    }

    [Fact]
    public void RepairPolicy_Unreadable_Reply_Is_Bounded()
    {
        var first = AgentRepairPolicy.UnreadableReply(0);
        first.ShouldRepair.Should().BeTrue();
        first.Hint.Should().Contain("JSON");

        AgentRepairPolicy.UnreadableReply(1).ShouldRepair.Should().BeTrue();
        AgentRepairPolicy.UnreadableReply(2).ShouldRepair.Should().BeFalse();
    }

    [Fact]
    public void RepairPolicy_Unresolved_Click_Names_Target_And_Is_Bounded()
    {
        var first = AgentRepairPolicy.UnresolvedClick("send", 0);
        first.ShouldRepair.Should().BeTrue();
        first.Hint.Should().Contain("send");
        first.Hint.Should().Contain("visible element");

        AgentRepairPolicy.UnresolvedClick("send", 1).ShouldRepair.Should().BeTrue();
        AgentRepairPolicy.UnresolvedClick("send", 2).ShouldRepair.Should().BeFalse();
    }

    [Fact]
    public void RepairPolicy_Stuck_Action_Retries_Once_Then_Stops()
    {
        AgentRepairPolicy.StuckAction("click", 1, 0).ShouldRepair.Should().BeTrue();
        AgentRepairPolicy.StuckAction("click", 2, 0).ShouldRepair.Should().BeFalse();
        AgentRepairPolicy.StuckAction("click", 1, 2).ShouldRepair.Should().BeFalse();
    }

    [Fact]
    public void RepairPolicy_Failed_Action_Describes_Failure_And_Detects_Failure_Output()
    {
        var repair = AgentRepairPolicy.FailedAction("click", "could not send the click", 0);
        repair.ShouldRepair.Should().BeTrue();
        repair.Hint.Should().Contain("click");
        repair.Hint.Should().Contain("could not send");

        AgentRepairPolicy.FailedAction("click", "could not send the click", 2)
            .ShouldRepair.Should().BeFalse();

        AgentRepairPolicy.IsFailureOutput("OPEN URL FAILED", "browser navigation failed")
            .Should().BeTrue();
        AgentRepairPolicy.IsFailureOutput("OPEN x", "no installed app matched 'x'")
            .Should().BeTrue();
        AgentRepairPolicy.IsFailureOutput("TYPE 3 chars", "hi")
            .Should().BeFalse();
        AgentRepairPolicy.IsFailureOutput("KEY enter", null)
            .Should().BeFalse();
    }

    [Fact]
    public void Goal_For_Failed_Step_Rebuilds_Action_Verb()
    {
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "click", Target = "send" })
            .Should().Be("click send");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "type", Text = "hello" })
            .Should().Be("type hello");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "type", Target = "hello" })
            .Should().Be("type hello");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "key", Key = "enter" })
            .Should().Be("press enter");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "open", Target = "notepad" })
            .Should().Be("open notepad");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "navigate", Target = "example.com" })
            .Should().Be("open example.com");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "scroll", Direction = "down" })
            .Should().Be("scroll down");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep { Action = "task", Target = "summarize" })
            .Should().Be("summarize");
        AgentRepairPolicy.GoalForFailedStep(new PlanStep
            {
                Action = "click",
                Target = "send",
                FallbackText = "original fallback",
            }).Should().Be("original fallback");
    }

    [Fact]
    public async Task Scheduler_Retries_Failed_Step_On_Final_Plan_And_Stops_At_Budget()
    {
        var attempts = 0;
        using var scheduler = new ActionScheduler((step, token) =>
        {
            Interlocked.Increment(ref attempts);
            return Task.FromException(new InvalidOperationException("boom"));
        });

        var step = new PlanStep { Id = "s1", Action = "open", Target = "notepad", Order = 0 };
        var partial = new ActionPlan
        {
            UtteranceId = "u-retry",
            Revision = 1,
            Speculative = true,
            Steps = new[] { step },
        };
        var final = new ActionPlan
        {
            UtteranceId = "u-retry",
            Revision = 1,
            Speculative = false,
            Steps = new[] { step },
        };

        await scheduler.SubmitAsync(partial);
        attempts.Should().Be(1);

        await scheduler.SubmitAsync(partial);
        attempts.Should().Be(1);

        await scheduler.SubmitAsync(final);
        attempts.Should().Be(2);

        await scheduler.SubmitAsync(final);
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task Scheduler_Final_Retry_Can_Recover_After_Partial_Failure()
    {
        var attempts = 0;
        using var scheduler = new ActionScheduler((step, token) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                return Task.FromException(new InvalidOperationException("transient"));
            }
            return Task.CompletedTask;
        });

        var step = new PlanStep { Id = "s1", Action = "open", Target = "notepad", Order = 0 };
        await scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-recover",
            Revision = 1,
            Speculative = true,
            Steps = new[] { step },
        });
        await scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-recover",
            Revision = 1,
            Speculative = false,
            Steps = new[] { step },
        });

        attempts.Should().Be(2);

        await scheduler.SubmitAsync(new ActionPlan
        {
            UtteranceId = "u-recover",
            Revision = 1,
            Speculative = false,
            Steps = new[] { step },
        });
        attempts.Should().Be(2);
    }
}
