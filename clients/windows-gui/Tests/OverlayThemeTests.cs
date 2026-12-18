using System;
using System.Drawing;
using FluentAssertions;
using Xunit;
using Freefall.Windows;
using Freefall.Windows.UI;

namespace Freefall.Windows.Tests;

public class OverlayThemeTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void Click_Indicator_Palette_Uses_Contrasting_Monochrome_Inks(AppTheme theme)
    {
        var (ring, halo) = ClickIndicatorWindow.PaletteFor(theme);
        var ringLum = Luminance(ring);
        var haloLum = Luminance(halo);

        IsNeutral(ring).Should().BeTrue($"ring {ring} should stay neutral");
        IsNeutral(halo).Should().BeTrue($"halo {halo} should stay neutral");
        Math.Abs(ringLum - haloLum).Should().BeGreaterThan(0.8);

        if (theme == AppTheme.Dark)
        {
            ringLum.Should().BeGreaterThan(0.9);
            haloLum.Should().BeLessThan(0.05);
        }
        else
        {
            ringLum.Should().BeLessThan(0.05);
            haloLum.Should().BeGreaterThan(0.9);
        }
    }

    [Theory]
    [InlineData(59, 130, 246)]
    [InlineData(255, 165, 0)]
    [InlineData(220, 38, 38)]
    [InlineData(34, 197, 94)]
    public void Overlay_Drawing_Ink_Is_Normalized_To_Monochrome(byte r, byte g, byte b)
    {
        var ink = OverlayManager.MonochromeInk(global::Windows.UI.Color.FromArgb(180, r, g, b));

        ink.A.Should().Be(180);
        ink.R.Should().Be(ink.G);
        ink.G.Should().Be(ink.B);
    }

    [Fact]
    public void Overlay_Monochrome_Ink_Preserves_Brightness_Order()
    {
        var dark = OverlayManager.MonochromeInk(global::Windows.UI.Color.FromArgb(255, 20, 20, 20));
        var light = OverlayManager.MonochromeInk(global::Windows.UI.Color.FromArgb(255, 240, 240, 240));

        dark.R.Should().BeLessThan(light.R);
    }

    private static bool IsNeutral(Color color) =>
        Math.Abs(color.R - color.G) <= 4 && Math.Abs(color.G - color.B) <= 10;

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }
}
