using FluentAssertions;
using Xunit;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class GroundingTests
{
    [Fact]
    public void ResolvePoint_Scales_Image_Pixels_To_Screen_Pixels()
    {
        // 1280x720 screenshot on a 1920x1080 screen: the centre maps to 960,540.
        var (x, y) = Grounding.ResolvePoint(640, 360, "pixel", 1280, 720, 0, 0, 1920, 1080);
        x.Should().Be(960);
        y.Should().Be(540);
    }

    [Fact]
    public void ResolvePoint_Supports_Norm1000_And_Normalized()
    {
        var (x1, y1) = Grounding.ResolvePoint(500, 500, "norm1000", 1280, 720, 0, 0, 1920, 1080);
        x1.Should().Be(960);
        y1.Should().Be(540);

        var (x2, y2) = Grounding.ResolvePoint(0.5, 0.5, "normalized", 1280, 720, 0, 0, 1920, 1080);
        x2.Should().Be(960);
        y2.Should().Be(540);

        var (x3, y3) = Grounding.ResolvePoint(0, 0, "normalized", 1280, 720, 0, 0, 1920, 1080);
        x3.Should().Be(0);
        y3.Should().Be(0);
    }

    [Fact]
    public void ResolvePoint_Accounts_For_Bounds_Origin_And_Size()
    {
        // Capture region starts at (100,50) and is 800x600 on screen.
        var (x, y) = Grounding.ResolvePoint(640, 360, "pixel", 1280, 720, 100, 50, 800, 600);
        x.Should().Be(500);
        y.Should().Be(350);
    }

    [Fact]
    public void ResolvePoint_Infers_Space_When_Omitted()
    {
        Grounding.ResolveSpace(null, 640, 360).Should().Be("pixel");
        Grounding.ResolveSpace(null, 0.5, 0.5).Should().Be("normalized");
        Grounding.ResolveSpace("norm1000").Should().Be("norm1000");
        Grounding.ResolveSpace("pixels").Should().Be("pixel");
    }

    [Fact]
    public void ResolvePoint_Clamps_Out_Of_Bounds_Coordinates()
    {
        var (x, y) = Grounding.ResolvePoint(5000, -20, "pixel", 1280, 720, 100, 50, 800, 600);
        x.Should().Be(899); // 100 + 800 - 1
        y.Should().Be(50);
    }

    [Fact]
    public void Parse_Reads_A_Point_Object_With_Norm1000_Space()
    {
        var json = "{\"point\":{\"x\":500,\"y\":250},\"space\":\"norm1000\",\"found\":true}";
        var result = Grounding.Parse(json, 1280, 720, 0, 0, 1920, 1080);
        result.Should().NotBeNull();
        result!.Found.Should().BeTrue();
        result.ScreenX.Should().Be(960);
        result.ScreenY.Should().Be(270);
        result.Space.Should().Be("norm1000");
    }

    [Fact]
    public void Parse_Reads_TopLevel_Pixel_Coordinates_And_Bounds_Object()
    {
        var json = "{\"x\":640,\"y\":360,\"bounds\":{\"x\":600,\"y\":330,\"width\":80,\"height\":60}}";
        var result = Grounding.Parse(json, 1280, 720, 0, 0, 1920, 1080);
        result.Should().NotBeNull();
        result!.Found.Should().BeTrue();
        result.ScreenX.Should().Be(960);
        result.ScreenY.Should().Be(540);
        result.HasBounds.Should().BeTrue();
        result.Left.Should().Be(900);
        result.Top.Should().Be(495);
        result.Width.Should().Be(120);
        result.Height.Should().Be(90);
    }

    [Fact]
    public void Parse_Falls_Back_To_Bounds_Centre_When_No_Point()
    {
        // Array bounds are corners [x0,y0,x1,y1] in norm1000 space.
        var json = "{\"bbox\":[200,200,600,600],\"space\":\"norm1000\"}";
        var result = Grounding.Parse(json, 1280, 720, 0, 0, 1920, 1080);
        result.Should().NotBeNull();
        result!.Found.Should().BeTrue();
        result.ScreenX.Should().Be(768); // centre 400/1000 * 1920
        result.ScreenY.Should().Be(432); // centre 400/1000 * 1080
        result.HasBounds.Should().BeTrue();
    }

    [Fact]
    public void Parse_Accepts_Array_Point_And_Fenced_Json()
    {
        var json = "```json\n{\"point\":[320,180],\"space\":\"pixel\"}\n```";
        var result = Grounding.Parse(json, 1280, 720, 0, 0, 1920, 1080);
        result.Should().NotBeNull();
        result!.Found.Should().BeTrue();
        result.ScreenX.Should().Be(480);
        result.ScreenY.Should().Be(270);
    }

    [Fact]
    public void Parse_Reports_Not_Found_For_Found_False()
    {
        var result = Grounding.Parse("{\"found\":false}", 1280, 720, 0, 0, 1920, 1080);
        result.Should().NotBeNull();
        result!.Found.Should().BeFalse();
    }

    [Fact]
    public void Parse_Rejects_Malformed_And_Out_Of_Range_Replies()
    {
        Grounding.Parse(null, 1280, 720, 0, 0, 1920, 1080).Should().BeNull();
        Grounding.Parse("not json", 1280, 720, 0, 0, 1920, 1080).Should().BeNull();
        Grounding.Parse("{}", 1280, 720, 0, 0, 1920, 1080).Should().BeNull();
        Grounding.Parse("{\"point\":{\"x\":2000,\"y\":100},\"space\":\"pixel\"}", 1280, 720, 0, 0, 1920, 1080).Should().BeNull();
        Grounding.Parse("{\"point\":{\"x\":1500,\"y\":1500},\"space\":\"norm1000\"}", 1280, 720, 0, 0, 1920, 1080).Should().BeNull();
        Grounding.Parse("{\"point\":{\"x\":2,\"y\":0.5},\"space\":\"normalized\"}", 1280, 720, 0, 0, 1920, 1080).Should().BeNull();
    }
}
