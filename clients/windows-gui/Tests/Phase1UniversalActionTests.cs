using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using VoxClick.Windows;
using Xunit;

namespace VoxClick.Windows.Tests;

public class UiaActionPolicyTests
{
    [Theory]
    [InlineData("invoke", 0)]
    [InlineData("click", 0)]
    [InlineData("press", 0)]
    [InlineData("", 0)]
    [InlineData("set_value", 1)]
    [InlineData("set-text", 1)]
    [InlineData("fill", 1)]
    [InlineData("check", 2)]
    [InlineData("uncheck", 2)]
    [InlineData("select", 3)]
    [InlineData("expand", 4)]
    [InlineData("collapse", 5)]
    [InlineData("focus", 6)]
    [InlineData("scroll_down", 7)]
    [InlineData("page_up", 7)]
    public void TryParse_MapsOperationAliases(string raw, int expected)
    {
        UiaLocator.UiaActionPolicy.TryParse(raw, out var kind).Should().BeTrue();
        ((int)kind).Should().Be(expected);
    }

    [Fact]
    public void TryParse_UnknownOperationFailsButDefaultsToInvoke()
    {
        UiaLocator.UiaActionPolicy.TryParse("teleport", out var kind).Should().BeFalse();
        kind.Should().Be(UiaLocator.UiaOperationKind.Invoke);
    }

    [Theory]
    [InlineData("check", true)]
    [InlineData("uncheck", false)]
    [InlineData("toggle", null)]
    [InlineData("invoke", null)]
    public void TryResolveToggle_DistinguishesCheckAndUncheck(string raw, bool? expected)
    {
        UiaLocator.UiaActionPolicy.TryResolveToggle(raw, out var desiredOn).Should().BeTrue();
        desiredOn.Should().Be(expected);
    }

    [Theory]
    [InlineData("scroll", "down", 2, 3)]
    [InlineData("scroll", "up", 2, 0)]
    [InlineData("scroll", "right", 3, 2)]
    [InlineData("scroll", "left", 0, 2)]
    [InlineData("scroll_down", null, 2, 3)]
    [InlineData("scroll_up", null, 2, 0)]
    [InlineData("scroll_right", null, 3, 2)]
    [InlineData("scroll_left", null, 0, 2)]
    [InlineData("scroll_top", null, 2, 0)]
    [InlineData("scroll_bottom", null, 2, 3)]
    [InlineData("page_up", null, 2, 0)]
    [InlineData("page_down", null, 2, 3)]
    [InlineData("scroll", "small_down", 2, 4)]
    [InlineData("scroll", "small_up", 2, 1)]
    public void TryResolveScroll_MapsDirectionAndAmount(string op, string? value, int expectedH, int expectedV)
    {
        UiaLocator.UiaActionPolicy.TryResolveScroll(op, value, out var h, out var v).Should().BeTrue();
        h.Should().Be(expectedH);
        v.Should().Be(expectedV);
    }

    [Fact]
    public void TryResolveScroll_RejectsUnknownDirection()
    {
        UiaLocator.UiaActionPolicy.TryResolveScroll("scroll", "diagonal", out _, out _).Should().BeFalse();
    }
}

public class WindowOperationPolicyTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("focus", 0)]
    [InlineData("activate", 0)]
    [InlineData("switch", 0)]
    [InlineData("minimize", 1)]
    [InlineData("min", 1)]
    [InlineData("hide", 1)]
    [InlineData("maximize", 2)]
    [InlineData("max", 2)]
    [InlineData("fullscreen", 2)]
    [InlineData("restore", 3)]
    [InlineData("unminimize", 3)]
    [InlineData("normal", 3)]
    [InlineData("close", 4)]
    [InlineData("quit", 4)]
    [InlineData("exit", 4)]
    [InlineData("move", 5)]
    [InlineData("resize", 6)]
    [InlineData("size", 6)]
    public void TryParse_MapsAliases(string raw, int expected)
    {
        WindowOperationPolicy.TryParse(raw, out var kind).Should().BeTrue();
        ((int)kind).Should().Be(expected);
    }

    [Fact]
    public void TryParse_UnknownOperationFails()
    {
        WindowOperationPolicy.TryParse("explode", out _).Should().BeFalse();
    }

    [Fact]
    public void TryPlanGeometry_MoveRequiresBothCoordinatesAndKeepsSize()
    {
        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Move, 10, 20, null, null, 100, 100, 800, 600,
            out var x, out var y, out var w, out var h).Should().BeTrue();
        (x, y, w, h).Should().Be((10, 20, 800, 600));

        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Move, 10, null, null, null, 100, 100, 800, 600,
            out _, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryPlanGeometry_ResizeKeepsOriginUnlessProvidedAndRejectsTiny()
    {
        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Resize, null, null, 1024, 768, 50, 60, 800, 600,
            out var x, out var y, out var w, out var h).Should().BeTrue();
        (x, y, w, h).Should().Be((50, 60, 1024, 768));

        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Resize, 5, null, 900, 700, 50, 60, 800, 600,
            out x, out y, out w, out h).Should().BeTrue();
        (x, y, w, h).Should().Be((5, 60, 900, 700));

        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Resize, null, null, 79, 600, 0, 0, 800, 600,
            out _, out _, out _, out _).Should().BeFalse();
        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Resize, null, null, 800, 59, 0, 0, 800, 600,
            out _, out _, out _, out _).Should().BeFalse();
        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Resize, null, null, null, 600, 0, 0, 800, 600,
            out _, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryPlanGeometry_NonGeometryKindReturnsFalse()
    {
        WindowOperationPolicy.TryPlanGeometry(
            WindowActionKind.Focus, 1, 2, 300, 200, 0, 0, 800, 600,
            out _, out _, out _, out _).Should().BeFalse();
    }
}

public class AppIndexDiscoveryTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --flag", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Apps\\tool.exe -minimized", "C:\\Apps\\tool.exe")]
    [InlineData("  C:\\Apps\\tool.exe  ", "C:\\Apps\\tool.exe")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void CleanExecutablePath_StripsQuotesAndArguments(string raw, string expected)
    {
        AppIndex.CleanExecutablePath(raw).Should().Be(expected);
    }

    [Fact]
    public void ResolveExecutableInDirs_MatchesExactAndRejectsUnknown()
    {
        var dir = Path.Combine(Path.GetTempPath(), "voxclick-pathtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "my_tool.exe"), string.Empty);
            File.WriteAllText(Path.Combine(dir, "notepad.exe"), string.Empty);

            AppIndex.ResolveExecutableInDirs(new[] { dir }, "my_tool", out var exe, out var name)
                .Should().BeTrue();
            exe.Should().Be(Path.Combine(dir, "my_tool.exe"));
            name.Should().Be("my_tool");

            AppIndex.ResolveExecutableInDirs(new[] { dir }, "NOTEPAD", out var padExe, out var padName)
                .Should().BeTrue();
            padExe.Should().Be(Path.Combine(dir, "notepad.exe"));
            padName.Should().Be("notepad");

            AppIndex.ResolveExecutableInDirs(new[] { dir }, "zzzz-unknown", out _, out _)
                .Should().BeFalse();
            AppIndex.ResolveExecutableInDirs(Array.Empty<string>(), "notepad", out _, out _)
                .Should().BeFalse();
            AppIndex.ResolveExecutableInDirs(new[] { dir }, "", out _, out _)
                .Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}

public class DynamicAgentUniversalActionTests
{
    [Fact]
    public void ResponseSchema_IncludesUniversalActionsAndFields()
    {
        var json = JsonSerializer.Serialize(DynamicAgent.ResponseSchema());
        using var doc = JsonDocument.Parse(json);
        var action = doc.RootElement.GetProperty("properties").GetProperty("action");
        var types = action.GetProperty("properties").GetProperty("type").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()).ToList();

        types.Should().Contain(new[]
        {
            "click", "double_click", "right_click", "hover", "drag", "type", "key",
            "scroll", "uia", "window",
        });

        var props = action.GetProperty("properties");
        props.TryGetProperty("x2", out _).Should().BeTrue();
        props.TryGetProperty("y2", out _).Should().BeTrue();
        props.TryGetProperty("points", out _).Should().BeTrue();
        props.TryGetProperty("operation", out _).Should().BeTrue();
        props.TryGetProperty("width", out _).Should().BeTrue();
        props.TryGetProperty("height", out _).Should().BeTrue();
    }

    [Fact]
    public void ParseActionJson_ReadsDragPointsAndUniversalFields()
    {
        const string raw = """
        {"reply":"Drawing","transcript":"draw a house","action":{
          "type":"drag","x":1,"y":2,"x2":3,"y_2":4,
          "points":[{"x":10,"y":20},{"x":30,"y":40},[50,60]],
          "operation":"move","target":"Paint","width":800,"height":600
        }}
        """;

        var action = DynamicAgent.ParseActionJson(raw);

        action.Should().NotBeNull();
        action!.Type.Should().Be("drag");
        action.Reply.Should().Be("Drawing");
        action.X.Should().Be(1);
        action.Y.Should().Be(2);
        action.X2.Should().Be(3);
        action.Y2.Should().Be(4);
        action.Points.Should().NotBeNull();
        action.Points!.Should().HaveCount(3);
        action.Points![0].Should().BeEquivalentTo(new AgentPoint { X = 10, Y = 20 });
        action.Points![1].Should().BeEquivalentTo(new AgentPoint { X = 30, Y = 40 });
        action.Points![2].Should().BeEquivalentTo(new AgentPoint { X = 50, Y = 60 });
        action.Operation.Should().Be("move");
        action.Target.Should().Be("Paint");
        action.Width.Should().Be(800);
        action.Height.Should().Be(600);
    }

    [Fact]
    public void ParseActionJson_ReadsFlatWindowAndUiaFields()
    {
        var window = DynamicAgent.ParseActionJson(
            """{"reply":"Resizing","type":"window","operation":"resize","target":"Notepad","x":10,"y":20,"width":500,"height":400}""");
        window.Should().NotBeNull();
        window!.Type.Should().Be("window");
        window.Operation.Should().Be("resize");
        window.Target.Should().Be("Notepad");
        (window.X, window.Y, window.Width, window.Height).Should().Be((10, 20, 500, 400));

        var uia = DynamicAgent.ParseActionJson(
            """{"reply":"Filling","action":{"type":"uia","element":4,"element_name":"Username","operation":"set_value","text":"vansh"}}""");
        uia.Should().NotBeNull();
        uia!.Type.Should().Be("uia");
        uia.Element.Should().Be(4);
        uia.ElementName.Should().Be("Username");
        uia.Operation.Should().Be("set_value");
        uia.Text.Should().Be("vansh");
    }

    [Fact]
    public void ParseActionJson_IgnoresPointListsWithFewerThanTwoPoints()
    {
        var action = DynamicAgent.ParseActionJson(
            """{"reply":"Dragging","action":{"type":"drag","points":[{"x":10,"y":20}]}}""");
        action.Should().NotBeNull();
        action!.Points.Should().BeNull();
    }

    [Fact]
    public void TryParseEarlyAction_ReadsPointsBeforeOuterJsonCloses()
    {
        const string partial =
            "{\"reply\":\"Drawing\",\"transcript\":\"draw a square\",\"action\":{\"type\":\"drag\",\"points\":[{\"x\":5,\"y\":6},{\"x\":7,\"y\":8}]},\"more\":";

        var action = DynamicAgent.TryParseEarlyAction(partial);

        action.Should().NotBeNull();
        action!.Type.Should().Be("drag");
        action.Points.Should().HaveCount(2);
        action.Points![0].Should().BeEquivalentTo(new AgentPoint { X = 5, Y = 6 });
        action.Points![1].Should().BeEquivalentTo(new AgentPoint { X = 7, Y = 8 });
    }

    [Fact]
    public void ActionSignature_DistinguishesPointsAndWindowGeometry()
    {
        var dragA = new AgentAction
        {
            Type = "drag",
            Points = new List<AgentPoint> { new() { X = 1, Y = 2 }, new() { X = 3, Y = 4 } },
        };
        var dragB = new AgentAction
        {
            Type = "drag",
            Points = new List<AgentPoint> { new() { X = 1, Y = 2 }, new() { X = 9, Y = 9 } },
        };
        DynamicAgent.ActionSignature(dragA).Should().NotBe(DynamicAgent.ActionSignature(dragB));

        var move = new AgentAction { Type = "window", Operation = "move", X = 10, Y = 20, Width = 500, Height = 400 };
        var focus = new AgentAction { Type = "window", Operation = "focus", X = 10, Y = 20, Width = 500, Height = 400 };
        DynamicAgent.ActionSignature(move).Should().NotBe(DynamicAgent.ActionSignature(focus));
    }
}
