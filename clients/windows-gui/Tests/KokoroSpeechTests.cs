using System.Linq;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class KokoroSpeechTests
{
    [Fact]
    public void Clean_strips_markdown_and_links()
    {
        var text = "## Plan\n- Open **Notepad** and click [Save](https://example.com/page)\n- Run `dir` in the terminal\n```\ncode block\n```";

        var clean = SpeechText.Clean(text);

        clean.Should().Be("Plan Open Notepad and click Save Run dir in the terminal");
    }

    [Fact]
    public void Clean_turns_a_conversation_reply_into_plain_speech()
    {
        var text = "Done - opened **Notepad** and pasted the [link](https://example.com). `ctrl+s` saved it.";

        var clean = SpeechText.Clean(text);

        clean.Should().Be("Done opened Notepad and pasted the link. ctrl+s saved it.");
        clean.Should().NotContain("**");
        clean.Should().NotContain("https://");
    }

    [Fact]
    public void SplitSentences_breaks_at_sentence_ends_and_keeps_decimals()
    {
        var sentences = SpeechText.SplitSentences("It costs 3.5 dollars. Is that fine? Yes! Done");

        sentences.Should().Equal("It costs 3.5 dollars.", "Is that fine?", "Yes!", "Done");
    }

    [Fact]
    public void SplitSentences_returns_nothing_for_empty_text()
    {
        SpeechText.SplitSentences("   ").Should().BeEmpty();
        SpeechText.SplitSentences("```only code```").Should().BeEmpty();
    }

    [Fact]
    public void SplitSentences_cuts_very_long_sentences()
    {
        var longSentence = string.Join(", ", Enumerable.Repeat("this part is fairly long", 20));
        var sentences = SpeechText.SplitSentences(longSentence + ".");

        sentences.Count.Should().BeGreaterThan(1);
        sentences.Should().OnlyContain(s => s.Length <= SpeechText.MaxSentenceChars + 1);
    }

    [Fact]
    public void SplitFirstClause_cuts_at_first_comma_within_window()
    {
        var (lead, rest) = SpeechText.SplitFirstClause(
            "Done, I opened Notepad and pasted the link, then saved it.");

        lead.Should().Be("Done,");
        rest.Should().Be("I opened Notepad and pasted the link, then saved it.");
    }

    [Fact]
    public void SplitFirstClause_cuts_at_colon_or_semicolon()
    {
        var (lead, rest) = SpeechText.SplitFirstClause("Here is the summary: the build passed and tests are green.");

        lead.Should().Be("Here is the summary:");
        rest.Should().Be("the build passed and tests are green.");
    }

    [Fact]
    public void SplitFirstClause_uses_word_boundary_when_no_separator()
    {
        var (lead, rest) = SpeechText.SplitFirstClause(
            "The quick brown fox jumps over the lazy dog and keeps running away.");

        lead.Length.Should().BeLessOrEqualTo(SpeechText.SoftLeadClauseChars);
        rest.Length.Should().BeGreaterThan(0);
        (lead + " " + rest).Should().Be(
            "The quick brown fox jumps over the lazy dog and keeps running away.");
    }

    [Fact]
    public void SplitFirstClause_leaves_short_sentences_whole()
    {
        var (lead, rest) = SpeechText.SplitFirstClause("Done.");
        lead.Should().Be("Done.");
        rest.Should().BeEmpty();
    }

    [Fact]
    public void SplitFirstClause_keeps_lead_within_max_chars()
    {
        var (lead, rest) = SpeechText.SplitFirstClause(
            "This opening clause runs on and on with several words before any comma appears, and then continues further.");

        lead.Length.Should().BeLessOrEqualTo(SpeechText.MaxLeadClauseChars);
        rest.Length.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData(null, "af_heart")]
    [InlineData("", "af_heart")]
    [InlineData("System Default", "af_heart")]
    [InlineData("Alloy", "af_alloy")]
    [InlineData("Echo", "am_echo")]
    [InlineData("Onyx", "am_onyx")]
    [InlineData("Nova", "af_nova")]
    [InlineData("Shimmer", "af_sky")]
    [InlineData("am_michael", "am_michael")]
    [InlineData("AM_MICHAEL", "am_michael")]
    [InlineData("not a voice", "af_heart")]
    public void NormalizeVoice_maps_saved_values_to_kokoro_ids(string? saved, string expected)
    {
        KokoroSpeech.NormalizeVoice(saved).Should().Be(expected);
    }

    [Fact]
    public void Every_offered_voice_is_a_valid_voice_id()
    {
        KokoroSpeech.Voices.Should().NotBeEmpty();
        KokoroSpeech.Voices.Select(v => v.Id).Should().OnlyContain(id => KokoroSpeech.NormalizeVoice(id) == id);
    }

    [Fact]
    public void SpeedFromRate_maps_normal_rate_to_normal_speed()
    {
        KokoroSpeech.SpeedFromRate(0.5).Should().BeApproximately(1f, 0.001f);
        KokoroSpeech.SpeedFromRate(0.25).Should().BeLessThan(1f);
        KokoroSpeech.SpeedFromRate(1.0).Should().BeGreaterThan(1f);
    }
}
