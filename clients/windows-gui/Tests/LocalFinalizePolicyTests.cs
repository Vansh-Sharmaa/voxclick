using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class LocalFinalizePolicyTests
{
    [Fact]
    public void Stop_waits_at_least_the_local_whisper_budget()
    {
        // The old fixed 2.5 s budget dropped whisper-base (~1.7 s + one queued
        // partial) and whisper-small (~6.9 s) transcripts. Stop() must never
        // shrink below the local budget, whatever the streaming timeout is.
        LocalFinalizePolicy.WaitMs(650).Should().Be(StreamingVoiceSession.LocalFinalizeTimeoutMs);
        LocalFinalizePolicy.WaitMs(2500).Should().Be(StreamingVoiceSession.LocalFinalizeTimeoutMs);
        LocalFinalizePolicy.WaitMs(400).Should().BeGreaterThanOrEqualTo(10_000);
    }

    [Fact]
    public void Local_budget_covers_two_slow_base_passes()
    {
        // One in-flight partial plus the final pass at ~2 s each, with headroom.
        StreamingVoiceSession.LocalFinalizeTimeoutMs.Should().BeGreaterThanOrEqualTo(8000);
    }

    [Fact]
    public void Final_budget_matches_the_model_speed()
    {
        // "base" finishes a pass in ~1.7 s: 6 s is several passes of headroom
        // and a hung sidecar no longer freezes the turn for 12 s.
        LocalFinalizePolicy.LocalTimeoutMsFor("base").Should().Be(LocalFinalizePolicy.BaseFinalizeTimeoutMs);
        LocalFinalizePolicy.LocalTimeoutMsFor("tiny").Should().Be(LocalFinalizePolicy.BaseFinalizeTimeoutMs);
        LocalFinalizePolicy.LocalTimeoutMsFor("large-v3-turbo").Should().Be(StreamingVoiceSession.LocalFinalizeTimeoutMs);
        // "small" needs ~7 s for one pass, so it keeps the long budget.
        LocalFinalizePolicy.LocalTimeoutMsFor("small").Should().Be(StreamingVoiceSession.LocalFinalizeTimeoutMs);
        LocalFinalizePolicy.LocalTimeoutMsFor(null).Should().Be(LocalFinalizePolicy.BaseFinalizeTimeoutMs);
    }

    [Fact]
    public void Stop_finalizes_quiet_speech_the_vad_missed()
    {
        // VAD never confirmed speech, but the mic heard a quiet speaker: the
        // final pass must still run, or the whole utterance is thrown away.
        LocalFinalizePolicy.ShouldFinalize(true, vadDetected: false, heardSpeech: false, peakLevel: 0.09, bufferedBytes: 16000).Should().BeTrue();
        // A transcript already proves speech, whatever the level was.
        LocalFinalizePolicy.ShouldFinalize(true, vadDetected: false, heardSpeech: true, peakLevel: 0.01, bufferedBytes: 16000).Should().BeTrue();
        // VAD confirmation is always enough.
        LocalFinalizePolicy.ShouldFinalize(true, vadDetected: true, heardSpeech: false, peakLevel: 0.2, bufferedBytes: 16000).Should().BeTrue();
    }

    [Fact]
    public void Stop_skips_the_final_pass_for_noise_or_no_audio()
    {
        // Room noise below the audible peak: do not ask Whisper to invent words.
        LocalFinalizePolicy.ShouldFinalize(true, vadDetected: false, heardSpeech: false, peakLevel: 0.03, bufferedBytes: 16000).Should().BeFalse();
        // Too little audio to be a word.
        LocalFinalizePolicy.ShouldFinalize(true, vadDetected: true, heardSpeech: false, peakLevel: 0.2, bufferedBytes: 200).Should().BeFalse();
        // waitForFinal false is a discard, not a turn.
        LocalFinalizePolicy.ShouldFinalize(false, vadDetected: true, heardSpeech: true, peakLevel: 0.2, bufferedBytes: 16000).Should().BeFalse();
    }

    [Fact]
    public void Stop_reuses_a_partial_when_only_silence_followed_it()
    {
        // 1.5 s of audio: 24000 samples -> 48000 bytes. The partial covered
        // 1.1 s (35200 bytes); the rest is 400 ms of trailing silence.
        LocalFinalizePolicy.CanReusePartialForStop(35200, 48000, 18, 400).Should().BeTrue();
        // Speech kept arriving after the partial: a fresh pass is needed.
        LocalFinalizePolicy.CanReusePartialForStop(16000, 48000, 18, 50).Should().BeFalse();
        // Empty text or a shorter-than-buffer quote is never reused.
        LocalFinalizePolicy.CanReusePartialForStop(48000, 48000, 0, 800).Should().BeFalse();
        LocalFinalizePolicy.CanReusePartialForStop(0, 48000, 9, 800).Should().BeFalse();
        LocalFinalizePolicy.CanReusePartialForStop(49000, 48000, 9, 800).Should().BeFalse();
    }

    [Fact]
    public void Streaming_vad_matches_the_batch_recorder_sensitivity()
    {
        var vad = StreamingVadPolicy.Create(450);
        vad.MinThreshold.Should().Be(0.07);
        vad.InitialNoiseFloor.Should().Be(0.02);
        vad.SilenceStopMs.Should().Be(450);
        vad.MaxDurationMs.Should().Be(60000);
    }

    [Fact]
    public void Partial_is_reused_only_when_it_covers_the_whole_buffer_with_text()
    {
        LocalFinalizePolicy.CanReusePartial(resultBytes: 32000, bufferBytes: 32000, textLength: 12).Should().BeTrue();
        LocalFinalizePolicy.CanReusePartial(resultBytes: 32000, bufferBytes: 16000, textLength: 12).Should().BeTrue();
        // Buffer grew while the partial was running: a fresh final pass is needed.
        LocalFinalizePolicy.CanReusePartial(resultBytes: 32000, bufferBytes: 48000, textLength: 12).Should().BeFalse();
        // Empty text is never a result, even when it covered the buffer.
        LocalFinalizePolicy.CanReusePartial(resultBytes: 32000, bufferBytes: 32000, textLength: 0).Should().BeFalse();
        LocalFinalizePolicy.CanReusePartial(resultBytes: 0, bufferBytes: 0, textLength: 5).Should().BeFalse();
    }
}
