using System;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class HudMotionTests
{
    [Fact]
    public void Easing_Curves_StartAtZeroAndEndAtOne()
    {
        HudMotion.EaseOutCubic(0).Should().Be(0);
        HudMotion.EaseOutCubic(1).Should().BeApproximately(1, 1e-9);
        HudMotion.EaseInCubic(0).Should().Be(0);
        HudMotion.EaseInCubic(1).Should().BeApproximately(1, 1e-9);
        HudMotion.EaseInOutCubic(0).Should().Be(0);
        HudMotion.EaseInOutCubic(0.5).Should().BeApproximately(0.5, 1e-9);
        HudMotion.EaseInOutCubic(1).Should().BeApproximately(1, 1e-9);
        HudMotion.EaseOutBack(0).Should().BeApproximately(0, 1e-9);
        HudMotion.EaseOutBack(1).Should().BeApproximately(1, 1e-9);
    }

    [Fact]
    public void EaseOutCubic_FrontLoads_Motion()
    {
        // A decelerating curve is already past halfway at the midpoint.
        HudMotion.EaseOutCubic(0.5).Should().BeGreaterThan(0.5);
        HudMotion.EaseOutCubic(0.25).Should().BeLessThan(HudMotion.EaseOutCubic(0.75));
    }

    [Fact]
    public void Clamp01_Clamps_Out_Of_Range_Inputs()
    {
        HudMotion.Clamp01(-2).Should().Be(0);
        HudMotion.Clamp01(0.4).Should().Be(0.4);
        HudMotion.Clamp01(5).Should().Be(1);
        HudMotion.EaseOutCubic(-1).Should().Be(0);
        HudMotion.EaseOutCubic(3).Should().BeApproximately(1, 1e-9);
    }

    [Fact]
    public void Lerp_Interpolates_Numbers_And_Bytes()
    {
        HudMotion.Lerp(10, 20, 0).Should().Be(10);
        HudMotion.Lerp(10, 20, 1).Should().Be(20);
        HudMotion.Lerp(10, 20, 0.5).Should().Be(15);

        HudMotion.LerpInt(0, 100, 0.25).Should().Be(25);
        HudMotion.LerpInt(100, 0, 0.5).Should().Be(50);
        HudMotion.LerpByte(0, 255, 0.5).Should().Be(128);
        HudMotion.LerpByte(255, 0, 1).Should().Be(0);
        HudMotion.LerpByte(0, 255, 2).Should().Be(255);
    }

    [Fact]
    public void Progress_Is_Clamped_And_Zero_Duration_Is_Complete()
    {
        HudMotion.Progress(0, 200).Should().Be(0);
        HudMotion.Progress(100, 200).Should().BeApproximately(0.5, 1e-9);
        HudMotion.Progress(500, 200).Should().Be(1);
        HudMotion.Progress(50, 0).Should().Be(1);
        HudMotion.Progress(-10, 200).Should().Be(0);
    }

    [Fact]
    public void Click_Timeline_Is_Consistent()
    {
        HudMotion.ClickTotalMs.Should().Be(HudMotion.ClickApproachMs + HudMotion.ClickRippleMs);
        HudMotion.ClickApproachMs.Should().BeGreaterThan(0);
        HudMotion.ClickRippleMs.Should().BeGreaterThan(0);
        HudMotion.PillEnterMs.Should().BeGreaterThan(0);
        HudMotion.PillExitMs.Should().BeGreaterThan(0);
    }
}
