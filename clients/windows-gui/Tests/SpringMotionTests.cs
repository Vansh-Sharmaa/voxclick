using System;
using System.Linq;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class SpringMotionTests
{
    [Fact]
    public void SpringCurve_StartsAtZero_AndSettlesAtOne()
    {
        var curve = new SpringCurve(NotchSprings.Open);
        curve.Evaluate(0).Should().Be(0);
        curve.Evaluate(10).Should().BeApproximately(1, 1e-4);
        curve.Evaluate(-1).Should().Be(0);
    }

    [Fact]
    public void Underdamped_Spring_Overshoots_Then_Settles()
    {
        var spring = new SwiftSpring(0.3, 0.5);
        var curve = new SpringCurve(spring);
        var max = 0.0;
        for (var t = 0.0; t <= 2.0; t += 0.005) max = Math.Max(max, curve.Evaluate(t));
        max.Should().BeGreaterThan(1.0, "an underdamped spring should overshoot its target");
        curve.Evaluate(spring.SettleTime + 0.5).Should().BeApproximately(1, 2e-3);
    }

    [Fact]
    public void CriticallyDamped_Spring_DoesNotOvershoot_AndIsMonotonic()
    {
        var spring = new SwiftSpring(0.3, 1.0);
        var curve = new SpringCurve(spring);
        var prev = 0.0;
        for (var t = 0.0; t <= 2.0; t += 0.01)
        {
            var v = curve.Evaluate(t);
            v.Should().BeGreaterThanOrEqualTo(prev - 1e-9);
            v.Should().BeLessThanOrEqualTo(1.0 + 1e-9);
            prev = v;
        }
    }

    [Fact]
    public void Overdamped_Spring_IsSlower_Than_Critically_Damped()
    {
        var critical = new SwiftSpring(0.3, 1.0);
        var over = new SwiftSpring(0.3, 2.0);
        var crit = new SpringCurve(critical).Evaluate(0.3);
        var overVal = new SpringCurve(over).Evaluate(0.3);
        overVal.Should().BeLessThan(crit);
        over.SettleTime.Should().BeGreaterThan(critical.SettleTime);
    }

    [Fact]
    public void SettleTime_IsFinite_AndReasonable_ForAllPresets()
    {
        foreach (var (name, spring) in NotchSprings.All)
        {
            spring.IsValid.Should().BeTrue($"{name} should be a valid spring");
            var settle = spring.SettleTime;
            settle.Should().BeGreaterThan(0.05, $"{name} should take some time");
            settle.Should().BeLessThan(5.0, $"{name} should not take forever");
            var curve = new SpringCurve(spring);
            Math.Abs(curve.Evaluate(settle) - 1.0).Should().BeLessThanOrEqualTo(1e-3 + 1e-6, $"{name} settles within tolerance");
        }
    }

    [Fact]
    public void SpringValue_EvaluatesAtAnyTime_AndReTargetsWithoutJumpOrVelocityLoss()
    {
        var value = new SpringValue(0, NotchSprings.Open);
        value.Move(100, 0);
        double atStart = value.ValueAt(0);
        atStart.Should().Be(0);
        var mid = value.ValueAt(0.12);
        mid.Should().BeGreaterThan(0);

        // Re-target mid-flight; value must be continuous and velocity preserved.
        var velocityBefore = value.VelocityAt(0.12);
        value.Move(40, 0.12);
        value.ValueAt(0.12).Should().BeApproximately(mid, 1e-6);
        value.VelocityAt(0.12).Should().BeApproximately(velocityBefore, 1e-2);
        value.ValueAt(10).Should().BeApproximately(40, 1e-6);
    }

    [Fact]
    public void SpringValue_Snap_JumpsImmediately()
    {
        var value = new SpringValue(0, NotchSprings.Content);
        value.Move(50, 0);
        value.Snap(50, 0.05);
        value.ValueAt(0.05).Should().Be(50);
        value.IsSettled(0.05).Should().BeTrue();
        value.VelocityAt(0.05).Should().Be(0);
    }

    [Fact]
    public void SpringValue_WithInitialVelocity_MovesImmediately()
    {
        var curve = new SpringCurve(NotchSprings.Open);
        var withVelocity = curve.Evaluate(0.001, 0, 1, 200);
        var rest = curve.Evaluate(0.001, 0, 1, 0);
        withVelocity.Should().BeGreaterThan(rest);
    }

    [Fact]
    public void CompositorTable_SamplesMatchCurve_AndInterpolate()
    {
        var table = new CompositorSpringTable(NotchSprings.Open, slots: 4, samples: 48);
        table.Slots.Should().Be(4);
        table.SamplesPerSlot.Should().Be(48);
        table.Sample(0, 0).Should().BeApproximately(0, 1e-9);
        table.Sample(0, 1).Should().BeApproximately(1, 2e-3);
        var curve = new SpringCurve(NotchSprings.Open);
        table.Sample(2, 0.5).Should().BeApproximately(curve.Evaluate(table.DurationSeconds * 0.5), 2e-3);
    }

    [Fact]
    public void EaseOutNotch_UsesSpring_AndFrontLoadsMotion()
    {
        HudMotion.EaseOutNotch(0).Should().Be(0);
        HudMotion.EaseOutNotch(1).Should().Be(1);
        HudMotion.EaseOutNotch(0.5).Should().BeGreaterThan(0.5);
    }

    [Fact]
    public void SpringProgress_MillisecondOverload_MatchesNormalised()
    {
        var a = HudMotion.SpringProgress(150, 300, NotchSprings.Open);
        var b = HudMotion.SpringProgress(0.5, NotchSprings.Open);
        a.Should().BeApproximately(b, 1e-9);
        HudMotion.SpringProgress(1000, 300, NotchSprings.Open).Should().Be(1);
    }
}
