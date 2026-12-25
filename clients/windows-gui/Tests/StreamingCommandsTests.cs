using System;
using System.Collections.Generic;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class StreamingCommandsTests
{
    private static RouteDecision Route(string text) => CommandRouter.Route(text, hasGeminiKey: true);

    [Fact]
    public void SplitSegments_Splits_Leading_Local_Commands()
    {
        var segments = StreamingCommandExtractor.SplitSegments("open notepad and click send", Route);

        segments.Should().HaveCount(2);
        segments[0].Local.Should().BeTrue();
        segments[0].Intent.Should().Be("open");
        segments[0].Target.Should().Be("notepad");
        segments[1].Local.Should().BeTrue();
        segments[1].Intent.Should().Be("click");
        segments[1].Target.Should().Be("send");
    }

    [Fact]
    public void SplitSegments_Handles_Then_And_Mixed_Local_Intents()
    {
        var segments = StreamingCommandExtractor.SplitSegments("focus chrome then scroll down", Route);

        segments.Should().HaveCount(2);
        segments[0].Intent.Should().Be("focus");
        segments[1].Intent.Should().Be("scroll");
        segments.Should().OnlyContain(s => s.Local);
    }

    [Fact]
    public void SplitSegments_Keeps_NonLocal_Tail_Together()
    {
        var segments = StreamingCommandExtractor.SplitSegments("open notepad and summarize this page", Route);

        segments.Should().HaveCount(2);
        segments[0].Local.Should().BeTrue();
        segments[0].Text.Should().Be("open notepad");
        segments[1].Local.Should().BeFalse();
        segments[1].Text.Should().Be("summarize this page");
    }

    [Theory]
    [InlineData("type salt and pepper")]
    [InlineData("what is on my screen and scroll down")]
    public void SplitSegments_Does_Not_Split_Sensitive_Phrases(string input)
    {
        var segments = StreamingCommandExtractor.SplitSegments(input, Route);

        segments.Should().ContainSingle();
        segments[0].Local.Should().BeFalse();
        segments[0].Text.Should().Be(input);
    }

    [Fact]
    public void SplitSegments_Allows_Type_Before_A_Local_Command()
    {
        var segments = StreamingCommandExtractor.SplitSegments("type hello and click send", Route);

        segments.Should().HaveCount(2);
        segments[0].Intent.Should().Be("type");
        segments[0].Target.Should().Be("hello");
        segments[1].Intent.Should().Be("click");
    }

    [Theory]
    [InlineData("open notepad")]
    [InlineData("open note")]
    [InlineData("type salt and")]
    [InlineData("what is on my screen and scroll")]
    public void Hypothesis_Does_Not_Fire_While_Chunk_Is_Still_Open_Or_NonLocal(string hypothesis)
    {
        StreamingCommandExtractor.CommandsFromHypothesis(hypothesis, Array.Empty<string>(), Route)
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData("open notepad and")]
    [InlineData("open notepad and click")]
    [InlineData("open notepad,")]
    public void Hypothesis_Fires_Closed_Local_Command(string hypothesis)
    {
        var commands = StreamingCommandExtractor.CommandsFromHypothesis(hypothesis, Array.Empty<string>(), Route);

        commands.Should().Equal("open notepad");
    }

    [Fact]
    public void Hypothesis_Skips_Already_Executed_Commands()
    {
        StreamingCommandExtractor.CommandsFromHypothesis(
                "open notepad and click send and",
                new[] { "open notepad" },
                Route)
            .Should().Equal("click send");
    }

    [Fact]
    public void Final_Drops_Commands_Already_Fired_From_Hypotheses()
    {
        var segments = StreamingCommandExtractor.SegmentsFromFinal(
            "open notepad and click send",
            new[] { "open notepad" },
            Route);

        segments.Should().ContainSingle();
        segments[0].Text.Should().Be("click send");
    }

    [Fact]
    public void Final_Keeps_All_Segments_When_Nothing_Was_Executed()
    {
        var segments = StreamingCommandExtractor.SegmentsFromFinal(
            "open notepad and click send",
            Array.Empty<string>(),
            Route);

        segments.Should().HaveCount(2);
        segments[0].Text.Should().Be("open notepad");
        segments[1].Text.Should().Be("click send");
    }

    [Fact]
    public void Click_On_Label_Strips_The_Preposition()
    {
        var decision = Route("click on send");

        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("click");
        decision.Target.Should().Be("send");
    }

    [Fact]
    public void ReadyAppOpen_Fires_When_Target_Resolves_To_An_App()
    {
        static int Score(string q) => q == "brave" || q == "brave browser" ? 80 : 0;

        StreamingCommandExtractor.ReadyAppOpen("open brave", Score).Should().Be("open brave");
        StreamingCommandExtractor.ReadyAppOpen("launch brave browser", Score).Should().Be("launch brave browser");
    }

    [Theory]
    [InlineData("open br")]           // too short to be reliable
    [InlineData("open brave and")]    // separator: closed-chunk logic handles it
    [InlineData("focus brave")]       // not an app-open
    [InlineData("open something")]    // no app matches
    [InlineData("open brave browser and then youtube")]
    public void ReadyAppOpen_Rejects_Partial_Or_Ambiguous_Hypotheses(string hypothesis)
    {
        static int Score(string q) => q == "brave" || q == "brave browser" ? 80 : 0;

        StreamingCommandExtractor.ReadyAppOpen(hypothesis, Score).Should().BeNull();
    }

    [Fact]
    public void ReadyAppOpen_Requires_A_Strong_App_Match()
    {
        StreamingCommandExtractor.ReadyAppOpen("open brave", _ => 60).Should().BeNull();
    }

    [Fact]
    public void Final_Tolerates_Slightly_Different_Hypothesis_Wording()
    {
        var segments = StreamingCommandExtractor.SegmentsFromFinal(
            "open note pad and click send",
            new[] { "open notepad" },
            Route);

        segments.Should().ContainSingle();
        segments[0].Text.Should().Be("click send");
    }

    [Theory]
    [InlineData("scroll down")]
    [InlineData("scroll up three")]
    [InlineData("scroll down.")]
    [InlineData("stop")]
    [InlineData("mute")]
    [InlineData("volume up")]
    [InlineData("next track")]
    [InlineData("maximize")]
    public void ReadyLocalCommand_Accepts_Complete_Safe_Commands(string hypothesis)
    {
        StreamingCommandExtractor.ReadyLocalCommand(hypothesis, Array.Empty<string>(), Route)
            .Should().NotBeNull();
    }

    [Theory]
    [InlineData("scroll")]             // direction missing: not complete
    [InlineData("open notepad")]       // open target may still be growing
    [InlineData("open note")]
    [InlineData("click send")]         // can submit/delete: final only
    [InlineData("press enter")]        // arbitrary key: final only
    [InlineData("type hello")]         // greedy payload: final only
    [InlineData("close window")]       // destructive shortcut: final only
    [InlineData("scroll down and")]
    public void ReadyLocalCommand_Rejects_Ambiguous_Or_Risky_Hypotheses(string hypothesis)
    {
        StreamingCommandExtractor.ReadyLocalCommand(hypothesis, Array.Empty<string>(), Route)
            .Should().BeNull();
    }

    [Fact]
    public void ReadyLocalCommand_Skips_Already_Executed_Command()
    {
        StreamingCommandExtractor.ReadyLocalCommand("scroll down", new[] { "scroll down" }, Route)
            .Should().BeNull();
    }

    [Fact]
    public void StreamingSession_Abort_Ends_Turn_Immediately_And_Is_Idempotent()
    {
        using var session = new StreamingVoiceSession(
            useWarmMic: false,
            usePreRoll: false,
            allowGeminiLive: false);

        session.Abort();

        session.IsRunning.Should().BeFalse();
        session.Abort();
        session.Dispose();
    }
}
