using System.Collections.Generic;
using FluentAssertions;
using Windows.Graphics;
using Xunit;

namespace VoxClick.Windows.Tests;

public class GuideWalkthroughTests
{
    [Fact]
    public void Advances_only_on_matching_click_and_ignores_wrong_clicks()
    {
        var steps = new List<GuideStep>
        {
            new("Click File", new RectInt32(10, 20, 80, 30), "File"),
            new("Click Save", new RectInt32(100, 200, 90, 30), "Save"),
        };
        var session = new GuideWalkthroughSession(steps);

        session.IsActive.Should().BeTrue();
        session.StepBanner.Should().Be("Step 1/2");
        session.CurrentStep!.Instruction.Should().Be("Click File");

        // Wrong click outside rect and wrong element name must NOT advance
        session.HandlePointerClick(500, 500, "Cancel").Should().BeFalse();
        session.CurrentIndex.Should().Be(0);
        session.StepBanner.Should().Be("Step 1/2");

        // Matching click inside TargetRect advances to step 2
        session.HandlePointerClick(40, 35).Should().BeTrue();
        session.CurrentIndex.Should().Be(1);
        session.StepBanner.Should().Be("Step 2/2");

        // Matching UIA element name advances and completes walkthrough
        session.HandlePointerClick(0, 0, "Save").Should().BeTrue();
        session.IsActive.Should().BeFalse();
        session.IsCompleted.Should().BeTrue();
        session.CurrentStep.Should().BeNull();
    }

    [Fact]
    public void Skip_advances_and_Exit_terminates_walkthrough()
    {
        var steps = new List<GuideStep>
        {
            new("Step A", new RectInt32(0, 0, 50, 50)),
            new("Step B", new RectInt32(60, 60, 50, 50)),
            new("Step C", new RectInt32(120, 120, 50, 50)),
        };
        var session = new GuideWalkthroughSession(steps);

        session.Skip().Should().BeTrue();
        session.CurrentIndex.Should().Be(1);
        session.StepBanner.Should().Be("Step 2/3");

        session.Exit();
        session.Exited.Should().BeTrue();
        session.IsActive.Should().BeFalse();
        session.IsCompleted.Should().BeFalse();
        session.HandlePointerClick(70, 70).Should().BeFalse();
        session.Next().Should().BeFalse();
    }

    [Fact]
    public void Unchanged_screen_keeps_the_step_and_warns_twice()
    {
        var steps = new List<GuideStep>
        {
            new("Click File", new RectInt32(10, 20, 80, 30), "File"),
            new("Click Save", new RectInt32(100, 200, 90, 30), "Save"),
        };
        var session = new GuideWalkthroughSession(steps);

        session.HandlePointerClickDeferred(40, 35).Should().BeTrue();
        session.IsAwaitingScreenCheck.Should().BeTrue();
        session.CurrentIndex.Should().Be(0);
        // A second click while the first is being checked is ignored.
        session.HandlePointerClickDeferred(40, 35).Should().BeFalse();

        session.ResolveClick(screenChanged: false).Should().BeFalse();
        session.IsAwaitingScreenCheck.Should().BeFalse();
        session.CurrentIndex.Should().Be(0);
        session.Notice.Should().Be(GuideWalkthroughSession.UnchangedFirstNotice);
        session.UnchangedClicks.Should().Be(1);

        session.HandlePointerClickDeferred(40, 35).Should().BeTrue();
        session.ResolveClick(screenChanged: false).Should().BeFalse();
        session.CurrentIndex.Should().Be(0);
        session.Notice.Should().Be(GuideWalkthroughSession.UnchangedTwiceNotice);
        session.UnchangedClicks.Should().Be(2);

        session.HandlePointerClickDeferred(40, 35).Should().BeTrue();
        session.ResolveClick(screenChanged: true).Should().BeTrue();
        session.CurrentIndex.Should().Be(1);
        session.Notice.Should().BeNull();
        session.UnchangedClicks.Should().Be(0);
    }

    [Fact]
    public void Next_clears_a_pending_screen_check_and_its_notice()
    {
        var steps = new List<GuideStep>
        {
            new("Click File", new RectInt32(10, 20, 80, 30)),
            new("Click Save", new RectInt32(100, 200, 90, 30)),
        };
        var session = new GuideWalkthroughSession(steps);
        session.HandlePointerClickDeferred(40, 35).Should().BeTrue();
        session.ResolveClick(false);
        session.HandlePointerClickDeferred(40, 35).Should().BeTrue();
        session.Next().Should().BeTrue();
        session.CurrentIndex.Should().Be(1);
        session.IsAwaitingScreenCheck.Should().BeFalse();
        session.Notice.Should().BeNull();
        session.ResolveClick(false).Should().BeFalse();
        session.CurrentIndex.Should().Be(1);
    }
}
