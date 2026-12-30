using System;
using FluentAssertions;
using Windows.Graphics;
using Xunit;
using VoxClick.Windows.UI;

namespace VoxClick.Windows.Tests;

public class NotchWebWindowTests
{
    private const long WsExWindowEdge = 0x00000100;
    private const long WsExClientEdge = 0x00000200;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExNoActivate = 0x08000000;

    [Fact]
    public void ComputeNotchExStyle_Toggles_NoActivate_Based_On_Interactive_State()
    {
        // WinUI's raised/client edges draw a white border around the notch.
        var withEdges = NotchWebWindow.ComputeNotchExStyle(WsExWindowEdge | WsExClientEdge, interactive: false);
        (withEdges & (WsExWindowEdge | WsExClientEdge)).Should().Be(0);

        var resting = NotchWebWindow.ComputeNotchExStyle(0, interactive: false);
        (resting & WsExToolWindow).Should().Be(WsExToolWindow);
        (resting & WsExNoActivate).Should().Be(WsExNoActivate);

        var open = NotchWebWindow.ComputeNotchExStyle(resting, interactive: true);
        (open & WsExToolWindow).Should().Be(WsExToolWindow);
        (open & WsExNoActivate).Should().Be(0);

        var collapsedAgain = NotchWebWindow.ComputeNotchExStyle(open, interactive: false);
        (collapsedAgain & WsExNoActivate).Should().Be(WsExNoActivate);
    }

    [Fact]
    public void ComputeNotchWindowBounds_Uses_Requested_Dimensions_And_Clamps_To_WorkArea()
    {
        var workArea = new RectInt32(0, 0, 1920, 1040);

        var measured = NotchWebWindow.ComputeNotchWindowBounds(
            620, 440, workArea, isOpen: true, isExpanded: true, hasDecision: false, hasPeek: false, sideOpen: false);
        measured.Width.Should().Be(652);
        measured.Height.Should().Be(460);
        measured.X.Should().Be((1920 - 652) / 2);
        measured.Y.Should().Be(4);

        var oversized = NotchWebWindow.ComputeNotchWindowBounds(
            3000, 2000, workArea, isOpen: true, isExpanded: true, hasDecision: false, hasPeek: false, sideOpen: false);
        oversized.Width.Should().Be(1904);
        oversized.Height.Should().Be(1024);
    }

    [Fact]
    public void ComputeNotchWindowBounds_Falls_Back_To_Discrete_Sizes_When_Unmeasured()
    {
        var workArea = new RectInt32(100, 20, 1280, 720);

        var closed = NotchWebWindow.ComputeNotchWindowBounds(null, null, workArea, false, false, false, false, false);
        closed.Width.Should().Be(350);
        closed.Height.Should().Be(56);
        closed.X.Should().Be(100 + (1280 - 350) / 2);
        closed.Y.Should().Be(24);

        var peek = NotchWebWindow.ComputeNotchWindowBounds(null, null, workArea, false, false, false, true, false);
        peek.Width.Should().Be(450);
        peek.Height.Should().Be(220);

        var decision = NotchWebWindow.ComputeNotchWindowBounds(null, null, workArea, false, false, true, false, false);
        decision.Width.Should().Be(468);
        decision.Height.Should().Be(260);

        var openSide = NotchWebWindow.ComputeNotchWindowBounds(null, null, workArea, true, false, false, false, true);
        openSide.Width.Should().Be(576);
        openSide.Height.Should().Be(510);

        var expanded = NotchWebWindow.ComputeNotchWindowBounds(null, null, workArea, true, true, false, false, false);
        expanded.Width.Should().Be(992);
        expanded.Height.Should().Be(580);
    }

    [Fact]
    public void ComputeNotchWindowBounds_Scales_Css_Pixels_To_Physical_Pixels_At_High_Dpi()
    {
        var workArea = new RectInt32(0, 0, 1536, 864);

        var measured = NotchWebWindow.ComputeNotchWindowBounds(
            540, 460, workArea, true, false, false, false, false, dpiScale: 1.25);
        measured.Width.Should().Be((int)Math.Ceiling(540 * 1.25) + 32);
        measured.Height.Should().Be((int)Math.Ceiling(460 * 1.25) + 20);
        measured.X.Should().Be((1536 - measured.Width) / 2);
    }
}
