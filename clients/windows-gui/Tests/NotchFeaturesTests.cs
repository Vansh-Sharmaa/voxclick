using System;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class NotchFeaturesTests
{
    [Fact]
    public void ReminderParser_Parses_Relative_And_Absolute_Reminders()
    {
        var now = new DateTimeOffset(2026, 12, 27, 14, 0, 0, TimeSpan.FromHours(5.5));

        NotchReminderParser.TryParse("remind me in 10 minutes to stretch", now, out var rel).Should().BeTrue();
        rel.DueAt.Should().Be(now.AddMinutes(10));
        rel.Title.Should().Be("stretch");

        NotchReminderParser.TryParse("remind me at 6:30 pm to call Mom", now, out var abs).Should().BeTrue();
        abs.DueAt.Hour.Should().Be(18);
        abs.DueAt.Minute.Should().Be(30);
        abs.Title.Should().Be("call Mom");
    }

    [Fact]
    public void DictationFormatter_Cleans_Fillers_And_Detects_ScratchThat()
    {
        DictationFormatter.IsScratchThat("Scratch that.").Should().BeTrue();
        DictationFormatter.IsScratchThat("undo that").Should().BeTrue();
        DictationFormatter.IsScratchThat("hello world").Should().BeFalse();

        DictationFormatter.Format("um hello there uh how are you", "Clean")
            .Should().Be("Hello there how are you.");
        DictationFormatter.Format("um hello there", "Exact")
            .Should().Be("um hello there");
    }

    [Fact]
    public void VectorNotchWindow_HoverZone_Triggers_On_TopEdge_And_RestingPill()
    {
        // 1920x1080 monitor at (0,0), resting notch 118x32 at scale 1.0 (centerX = 960)
        VectorNotchWindow.IsPointInHoverZone(960, 28, 0, 0, 1920, 118, 32, 1.0, isOpen: false).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(830, 4, 0, 0, 1920, 118, 32, 1.0, isOpen: false).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(830, 60, 0, 0, 1920, 118, 32, 1.0, isOpen: false).Should().BeFalse();

        // When open (640x186), staying inside expanded hysteresis bounds (+52px X, +44px Y) keeps it open
        VectorNotchWindow.IsPointInHoverZone(750, 140, 0, 0, 1920, 640, 186, 1.0, isOpen: true).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(750, 215, 0, 0, 1920, 640, 186, 1.0, isOpen: true).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(750, 260, 0, 0, 1920, 640, 186, 1.0, isOpen: true).Should().BeFalse();
    }

    [Fact]
    public void VectorNotchWindow_ShouldRetractFromHover_Uses_GracePeriod_And_PointerLock()
    {
        long leaveSince = 0;

        // First frame outside starts grace timer, does not retract
        VectorNotchWindow.ShouldRetractFromHover(false, 1000, ref leaveSince, pointerPressed: false).Should().BeFalse();
        leaveSince.Should().Be(1000);

        // Still within 1150ms grace period -> stays open
        VectorNotchWindow.ShouldRetractFromHover(false, 1900, ref leaveSince, pointerPressed: false).Should().BeFalse();

        // Pointer held down -> resets timer and stays open
        VectorNotchWindow.ShouldRetractFromHover(false, 2500, ref leaveSince, pointerPressed: true).Should().BeFalse();
        leaveSince.Should().Be(0);

        // Leave again and pass 1150ms -> retracts
        VectorNotchWindow.ShouldRetractFromHover(false, 3000, ref leaveSince, pointerPressed: false).Should().BeFalse();
        VectorNotchWindow.ShouldRetractFromHover(false, 4200, ref leaveSince, pointerPressed: false).Should().BeTrue();
        leaveSince.Should().Be(0);
    }

    [Fact]
    public void VectorNotchWindow_CursorGaze_Tracks_Cursor_Direction_And_Clamps()
    {
        var (gxRight, gyDown) = VectorNotchWindow.ComputeCursorGaze(1400, 500, 900, 20, 1.0);
        gxRight.Should().BeGreaterThan(0.5);
        gyDown.Should().BeGreaterThan(0.5);
        Math.Sqrt(gxRight * gxRight + gyDown * gyDown).Should().BeLessThanOrEqualTo(1.0001);

        var (gxLeft, gySame) = VectorNotchWindow.ComputeCursorGaze(500, 20, 900, 20, 1.0);
        gxLeft.Should().BeApproximately(-1.0, 0.01);
        gySame.Should().BeApproximately(0.0, 0.01);

        var (gxCenter, gyCenter) = VectorNotchWindow.ComputeCursorGaze(900, 20, 900, 20, 1.0);
        gxCenter.Should().Be(0.0);
        gyCenter.Should().Be(0.0);
    }
}
