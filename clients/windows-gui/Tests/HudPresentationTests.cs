using System.Linq;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class HudPresentationTests
{
    [Theory]
    [InlineData("⚡ VoxClick", "VoxClick")]
    [InlineData("⚠ Error", "Error")]
    [InlineData("💬 VoxClick", "VoxClick")]
    [InlineData("🎤 Listening", "Listening")]
    [InlineData("🧪 Dry run", "Dry run")]
    [InlineData("  ✅  Done  ", "Done")]
    [InlineData("", "")]
    public void SanitizeHeader_Strips_Emoji_And_Collapses_Whitespace(string raw, string expected)
    {
        HudPresentation.SanitizeHeader(raw).Should().Be(expected);
    }

    [Fact]
    public void State_Specs_Define_Copy_And_Lingers()
    {
        var listening = HudPresentation.Spec(HudState.Listening);
        listening.Label.Should().Be("Listening");
        listening.Hint.Should().Be("Release to send");
        listening.ShowWaveform.Should().BeTrue();

        var acting = HudPresentation.Spec(HudState.Acting);
        acting.Hint.Should().Be("Esc Esc to stop");
        acting.ShowWaveform.Should().BeFalse();

        HudPresentation.Spec(HudState.Done).LingerMs.Should().Be(1600);
        HudPresentation.Spec(HudState.Error).LingerMs.Should().Be(6000);
        HudPresentation.Spec(HudState.Answer).LingerMs.Should().Be(0);
    }

    [Theory]
    [InlineData("⚡ VoxClick", "Opened Notepad", HudState.Done)]
    [InlineData("⚡ VoxClick", "Clicked Save", HudState.Done)]
    [InlineData("⚡ VoxClick", "Scrolled down", HudState.Done)]
    [InlineData("⚠ Error", "Something broke", HudState.Error)]
    [InlineData("⚠ VoxClick", "Could not click", HudState.Error)]
    [InlineData("⚠ VoxClick", "No installed app matched", HudState.Error)]
    [InlineData("💬 VoxClick", "The answer is 42", HudState.Answer)]
    [InlineData("🎤 Listening", "Hello there", HudState.Listening)]
    [InlineData("⚡ VoxClick", "Thinking...", HudState.Thinking)]
    [InlineData("⚡ VoxClick", "Listening...", HudState.Listening)]
    [InlineData("✋ Confirm", "Waiting for your permission...", HudState.NeedsPermission)]
    [InlineData("⚡ VoxClick", "Running: launch apps", HudState.Acting)]
    public void InferState_Maps_Legacy_Headers_To_Typed_States(string header, string message, HudState expected)
    {
        HudPresentation.InferState(header, message).Should().Be(expected);
    }

    [Theory]
    [InlineData(HudState.Acting, "⚡ VoxClick", "Acting")]
    [InlineData(HudState.Error, "⚠ Error", "Error")]
    [InlineData(HudState.Done, "Done", "Done")]
    [InlineData(HudState.NeedsPermission, "Confirm", "Permission needed")]
    [InlineData(HudState.Answer, "Dry run", "Dry run")]
    [InlineData(HudState.Answer, "Cancelled", "Cancelled")]
    [InlineData(HudState.Listening, "Listening", "Listening")]
    public void ResolveLabel_Uses_Generic_Spec_Label_Only_For_Generic_Headers(HudState state, string header, string expected)
    {
        HudPresentation.ResolveLabel(state, header).Should().Be(expected);
    }

    [Fact]
    public void EstimateHeight_Is_Compact_For_Empty_And_Clamped_For_Long_Answers()
    {
        HudPresentation.EstimateHeightDip(HudState.Listening, null).Should().Be(HudPresentation.MinHeightDip);
        HudPresentation.EstimateHeightDip(HudState.Acting, "   ").Should().Be(HudPresentation.MinHeightDip);

        var shortAnswer = HudPresentation.EstimateHeightDip(HudState.Answer, "Short reply");
        shortAnswer.Should().BeGreaterThan(HudPresentation.MinHeightDip).And.BeLessThan(HudPresentation.MaxHeightDip);

        var huge = string.Join("\n", Enumerable.Repeat(new string('a', 90), 30));
        var hugeHeight = HudPresentation.EstimateHeightDip(HudState.Answer, huge);
        hugeHeight.Should().BeGreaterThan(300).And.BeLessThanOrEqualTo(HudPresentation.MaxHeightDip);
    }
}
