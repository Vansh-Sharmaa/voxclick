using System.Collections.Generic;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class SpeedHelpersTests
{
    [Fact]
    public void SplitLocal_Splits_Chains_Of_Local_Commands()
    {
        CommandRouter.TrySplitLocal(
            "open notepad and open calculator",
            hasGeminiKey: true,
            hasPersonalCommand: null,
            out var parts).Should().BeTrue();

        parts.Should().HaveCount(2);
        parts[0].Intent.Should().Be("open");
        parts[0].Target.Should().Be("notepad");
        parts[1].Intent.Should().Be("open");
        parts[1].Target.Should().Be("calculator");
    }

    [Fact]
    public void SplitLocal_Handles_Then_And_Mixed_Intents()
    {
        CommandRouter.TrySplitLocal(
            "focus chrome then scroll down",
            hasGeminiKey: true,
            hasPersonalCommand: null,
            out var parts).Should().BeTrue();

        parts.Should().HaveCount(2);
        parts[0].Intent.Should().Be("focus");
        parts[1].Intent.Should().Be("scroll");
    }

    [Theory]
    [InlineData("open notepad and summarize this page")]
    [InlineData("type salt and pepper")]
    [InlineData("what is on my screen and scroll down")]
    [InlineData("open notepad")]
    [InlineData("")]
    public void SplitLocal_Rejects_NonLocal_Or_Single_Commands(string input)
    {
        CommandRouter.TrySplitLocal(input, hasGeminiKey: true, hasPersonalCommand: null, out _)
            .Should().BeFalse();
    }

    [Fact]
    public void CleanTranscript_Strips_Speech_Tags()
    {
        LocalSpeech.CleanTranscript("[BLANK_AUDIO]").Should().Be("");
        LocalSpeech.CleanTranscript("open notepad [BLANK_AUDIO]").Should().Be("open notepad");
        LocalSpeech.CleanTranscript("  open   notepad  ").Should().Be("open notepad");
        LocalSpeech.CleanTranscript("(coughing) scroll down").Should().Be("scroll down");
    }

    [Fact]
    public void ExtractServerText_Reads_Json_Or_Plain_Text()
    {
        LocalSpeech.ExtractServerText("{\"text\":\"open notepad\"}").Should().Be("open notepad");
        LocalSpeech.ExtractServerText("open notepad").Should().Be("open notepad");
        LocalSpeech.ExtractServerText("").Should().Be("");
    }

    [Fact]
    public void ShouldUseTranscript_Trusts_Server_And_High_Confidence()
    {
        LocalSpeech.ShouldUseTranscript(
            new LocalTranscript { Text = "anything", Confidence = 0.2, Source = "whisper-local" },
            hasGeminiKey: true).Should().BeTrue();

        LocalSpeech.ShouldUseTranscript(
            new LocalTranscript { Text = "what is this", Confidence = 0.7, Source = "system-speech" },
            hasGeminiKey: true).Should().BeTrue();
    }

    [Fact]
    public void ShouldUseTranscript_Accepts_Low_Confidence_Local_Commands()
    {
        LocalSpeech.ShouldUseTranscript(
            new LocalTranscript { Text = "open notepad", Confidence = 0.3, Source = "system-speech" },
            hasGeminiKey: true).Should().BeTrue();

        LocalSpeech.ShouldUseTranscript(
            new LocalTranscript { Text = "what is on my screen", Confidence = 0.3, Source = "system-speech" },
            hasGeminiKey: true).Should().BeFalse();
        // With an OpenAI-compatible endpoint there is no cloud audio fallback:
        // any usable local transcript (even low confidence) is the command.
        LocalSpeech.ShouldUseTranscript(
            new LocalTranscript { Text = "what is on my screen", Confidence = 0.3, Source = "system-speech" },
            hasGeminiKey: true, preferLocalOnly: true).Should().BeTrue();
        LocalSpeech.ShouldUseTranscript(
            new LocalTranscript { Text = "invented noise sentence", Confidence = 0.09, Source = "system-speech" },
            hasGeminiKey: true, preferLocalOnly: true).Should().BeFalse();
        LocalSpeech.ShouldUseTranscript(
            new LocalTranscript { Text = "", Confidence = 0.9 },
            hasGeminiKey: true, preferLocalOnly: true).Should().BeFalse();

        LocalSpeech.ShouldUseTranscript(new LocalTranscript { Text = "", Confidence = 0.9 }, true)
            .Should().BeFalse();
        LocalSpeech.ShouldUseTranscript(null, true).Should().BeFalse();
    }

    [Fact]
    public void Normalized_MatchScore_Matches_Public_Score()
    {
        foreach (var (name, query) in new[]
                 {
                     ("Visual Studio Code", "vs code"),
                     ("Notepad++", "notepad"),
                     ("Google Chrome", "chrome"),
                     ("Calculator", "calc"),
                 })
        {
            AppIndex.MatchScoreNormalized(AppIndex.Normalize(name), AppIndex.Normalize(query))
                .Should().Be(AppIndex.MatchScore(name, query));
        }
    }

    [Fact]
    public void LatencyTrace_Records_Stages()
    {
        var trace = LatencyTrace.Begin("test");
        trace.Mark("first");
        trace.Mark("second");
        var summary = trace.Summary();
        summary.Should().Contain("first");
        summary.Should().Contain("second");
        summary.Should().Contain("total");
    }

    [Fact]
    public void LatencyTrace_Accumulates_Cost_Metrics_Without_Affecting_Stages()
    {
        var trace = LatencyTrace.Begin("test-metrics");
        trace.Mark("capture");
        LatencyTrace.AddCurrentMetric("capture_ms", 12.4);
        LatencyTrace.AddCurrentMetric("capture_ms", 7.6);
        LatencyTrace.AddCurrentMetric("upload_bytes", 1024);
        trace.Stages.Count.Should().Be(1);
        trace.Metric("capture_ms").Should().BeApproximately(20.0, 0.01);
        trace.Metric("upload_bytes").Should().Be(1024);
        trace.Metric("missing").Should().Be(0);
        var metrics = trace.MetricsSummary();
        metrics.Should().Contain("capture_ms=20.0");
        metrics.Should().Contain("upload_bytes=1024");
    }

    [Theory]
    [InlineData("gemini-3.1-flash-lite", "gemini-3.1-flash-lite")]
    [InlineData("gemini-2.5-flash-lite", "gemini-2.5-flash-lite")]
    [InlineData("anthropic/claude-haiku-5.5", "gemini-3.1-flash-lite")]
    [InlineData("gemini-2.5-pro", "gemini-3.1-flash-lite")]
    [InlineData("", "gemini-3.1-flash-lite")]
    [InlineData(null, "gemini-3.1-flash-lite")]
    public void ResolveVisionModel_PinsLowestLatencyFlashLite(string? configured, string expected)
    {
        AppState.ResolveVisionModel(configured).Should().Be(expected);
    }

    [Fact]
    public void SplitLocal_Rejects_Type_First_Chain()
    {
        CommandRouter.TrySplitLocal("type hello and open notepad", true, null, out _).Should().BeFalse();
    }

    [Fact]
    public void SplitPartialLocal_Returns_Leading_Local_Commands_And_Remainder()
    {
        CommandRouter.TrySplitPartialLocal(
            "open notepad and summarize this page",
            hasGeminiKey: true,
            hasPersonalCommand: null,
            out var parts,
            out var remainder).Should().BeTrue();

        parts.Should().ContainSingle();
        parts[0].Intent.Should().Be("open");
        parts[0].Target.Should().Be("notepad");
        remainder.Should().Be("summarize this page");
    }

    [Fact]
    public void SplitPartialLocal_Rejects_Type_First_And_Fully_Local()
    {
        CommandRouter.TrySplitPartialLocal("type hello and open notepad", true, null, out _, out _).Should().BeFalse();
        CommandRouter.TrySplitPartialLocal("open notepad and open calculator", true, null, out _, out _).Should().BeFalse();
    }
}
