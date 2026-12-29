using System;
using FluentAssertions;
using SkiaSharp;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class OverlayAnimationTests
{
    [Fact]
    public void StrokeReveal_StartsAtZero_EndsAtOne_AndFrontLoads()
    {
        SkiaScreenOverlay.StrokeReveal(0f).Should().Be(0f);
        SkiaScreenOverlay.StrokeReveal(0.45f).Should().Be(1f);
        SkiaScreenOverlay.StrokeReveal(2f).Should().Be(1f);
        SkiaScreenOverlay.StrokeReveal(0.15f).Should().BeGreaterThan(0.5f);
    }

    [Fact]
    public void StrokeReveal_IsMonotonic()
    {
        var prev = 0f;
        for (var t = 0f; t <= 0.5f; t += 0.01f)
        {
            var v = SkiaScreenOverlay.StrokeReveal(t);
            v.Should().BeGreaterThanOrEqualTo(prev - 1e-6f);
            v.Should().BeLessThanOrEqualTo(1f);
            prev = v;
        }
    }

    [Fact]
    public void CatmullRomPath_ContainsAllPoints_Bounds()
    {
        var pts = new[]
        {
            new SKPoint(10, 10),
            new SKPoint(50, 20),
            new SKPoint(90, 60),
        };
        using var path = SkiaScreenOverlay.BuildCatmullRomPath(pts);
        var bounds = path.Bounds;
        bounds.Left.Should().BeApproximately(10f, 0.01f);
        bounds.Top.Should().BeApproximately(10f, 0.01f);
        bounds.Right.Should().BeApproximately(90f, 0.01f);
        bounds.Bottom.Should().BeApproximately(60f, 0.01f);
    }
}
