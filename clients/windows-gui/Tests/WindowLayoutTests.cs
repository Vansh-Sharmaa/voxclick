using System.Collections.Generic;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class WindowLayoutTests
{
    [Fact]
    public void Open_At_Named_Corner_Parses_Target_And_Slot()
    {
        WindowLayout.TryParsePlacementCommand("open youtube at the top right", out var verb, out var target, out var slot)
            .Should().BeTrue();
        verb.Should().Be("open");
        target.Should().Be("youtube");
        slot.Should().Be(WindowSlot.TopRight);
    }

    [Fact]
    public void Move_To_Named_Corner_Parses_As_Move()
    {
        WindowLayout.TryParsePlacementCommand("move YouTube to the bottom left corner", out var verb, out var target, out var slot)
            .Should().BeTrue();
        verb.Should().Be("move");
        target.Should().Be("YouTube");
        slot.Should().Be(WindowSlot.BottomLeft);
    }

    [Theory]
    [InlineData("open Zomato on my phone")]
    [InlineData("open the calculator")]
    [InlineData("open notepad and open calculator")]
    public void Placement_Parser_Ignores_Non_Placement_Commands(string input)
    {
        WindowLayout.TryParsePlacementCommand(input, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Open_Grid_Parses_Named_Quarters()
    {
        WindowLayout.TryParseOpenGrid(
            "open 4 browsers, top left YouTube, top right GitHub, bottom left ChatGPT, bottom right Instagram",
            out var placements).Should().BeTrue();

        placements.Should().HaveCount(4);
        placements[0].Target.Should().Be("YouTube");
        placements[0].Slot.Should().Be(WindowSlot.TopLeft);
        placements[1].Target.Should().Be("GitHub");
        placements[1].Slot.Should().Be(WindowSlot.TopRight);
        placements[2].Target.Should().Be("ChatGPT");
        placements[2].Slot.Should().Be(WindowSlot.BottomLeft);
        placements[3].Target.Should().Be("Instagram");
        placements[3].Slot.Should().Be(WindowSlot.BottomRight);
    }

    [Fact]
    public void Open_Grid_Assigns_Default_Slots_To_Plain_Names()
    {
        WindowLayout.TryParseOpenGrid("open 2 browsers, YouTube and GitHub", out var placements).Should().BeTrue();
        placements.Should().HaveCount(2);
        placements[0].Slot.Should().Be(WindowSlot.TopLeft);
        placements[1].Slot.Should().Be(WindowSlot.TopRight);
    }

    [Fact]
    public void Open_Placements_Parses_Two_Corner_Clauses()
    {
        WindowLayout.TryParseOpenPlacements(
            "open YouTube at top left and GitHub at top right", out var placements).Should().BeTrue();
        placements.Should().HaveCount(2);
        placements[0].Target.Should().Be("YouTube");
        placements[0].Slot.Should().Be(WindowSlot.TopLeft);
        placements[1].Target.Should().Be("GitHub");
        placements[1].Slot.Should().Be(WindowSlot.TopRight);
    }

    [Fact]
    public void Open_Placements_Ignores_Single_Or_Unplaced_Clauses()
    {
        WindowLayout.TryParseOpenPlacements("open YouTube at top left", out _).Should().BeFalse();
        WindowLayout.TryParseOpenPlacements("open Safari and search for kites", out _).Should().BeFalse();
    }

    [Fact]
    public void Bounds_For_Quarter_Slots_Cover_The_Work_Area()
    {
        var area = new global::Windows.Graphics.RectInt32(0, 0, 1000, 800);
        var tl = WindowLayout.BoundsForSlot(WindowSlot.TopLeft, area);
        var br = WindowLayout.BoundsForSlot(WindowSlot.BottomRight, area);
        tl.X.Should().Be(0);
        tl.Y.Should().Be(0);
        tl.Width.Should().Be(500);
        tl.Height.Should().Be(400);
        br.X.Should().Be(500);
        br.Y.Should().Be(400);
        br.Width.Should().Be(500);
        br.Height.Should().Be(400);
    }
}
