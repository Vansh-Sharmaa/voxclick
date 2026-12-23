using System;
using System.Text;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class VoiceActivityTests
{
    private static readonly double Loud = 0.65;
    private static readonly double Quiet = 0.02;

    private static VoiceActivityDetector NewDetector() => new()
    {
        SilenceStopMs = 5000,
        StartTimeoutMs = 8000,
        MaxDurationMs = 30000,
        MinSpeechMs = 200,
    };

    [Fact]
    public void Waits_Until_Speech_Is_Confirmed()
    {
        var vad = NewDetector();
        vad.State.Should().Be(VadState.Waiting);

        // A single short frame below MinSpeechMs is not speech yet.
        vad.AddFrame(Loud, 100).Should().Be(VadState.Waiting);
        vad.HasSpeech.Should().BeFalse();

        // Second consecutive frame reaches MinSpeechMs (200ms).
        vad.AddFrame(Loud, 100).Should().Be(VadState.Hearing);
        vad.HasSpeech.Should().BeTrue();
        vad.SilenceMs.Should().Be(0);
    }

    [Fact]
    public void Stops_Exactly_Five_Seconds_After_Speech_Ends()
    {
        var vad = NewDetector();
        vad.AddFrame(Loud, 100);
        vad.AddFrame(Loud, 100);
        vad.State.Should().Be(VadState.Hearing);

        // 49 quiet frames = 4.9 s of silence: still listening.
        for (var i = 0; i < 49; i++)
        {
            vad.AddFrame(Quiet, 100).Should().Be(VadState.Hearing);
        }
        vad.SilenceMs.Should().Be(4900);

        // The 50th frame reaches 5 s: stop.
        vad.AddFrame(Quiet, 100).Should().Be(VadState.Done);
        vad.StopReason.Should().Be("silence");
        vad.SilenceMs.Should().Be(5000);
    }

    [Fact]
    public void Continued_Speech_Resets_The_Silence_Countdown()
    {
        var vad = NewDetector();
        vad.AddFrame(Loud, 100);
        vad.AddFrame(Loud, 100);

        // Speak again after 3 seconds of silence: countdown restarts.
        for (var i = 0; i < 30; i++) vad.AddFrame(Quiet, 100);
        vad.SilenceMs.Should().Be(3000);

        vad.AddFrame(Loud, 100).Should().Be(VadState.Hearing);
        vad.AddFrame(Loud, 100).Should().Be(VadState.Hearing);
        vad.SilenceMs.Should().Be(0);

        // Another 5 s of silence is needed from the new end of speech.
        for (var i = 0; i < 49; i++)
        {
            vad.AddFrame(Quiet, 100).Should().Be(VadState.Hearing);
        }
        vad.AddFrame(Quiet, 100).Should().Be(VadState.Done);
        vad.StopReason.Should().Be("silence");
    }

    [Fact]
    public void Short_Blip_After_Speech_Does_Not_Restart_Countdown()
    {
        var vad = NewDetector();
        vad.AddFrame(Loud, 100);
        vad.AddFrame(Loud, 100);

        for (var i = 0; i < 20; i++) vad.AddFrame(Quiet, 100); // 2 s
        vad.AddFrame(Loud, 100); // 100 ms blip < MinSpeechMs
        vad.SilenceMs.Should().Be(2100);
    }

    [Fact]
    public void No_Speech_Times_Out()
    {
        var vad = NewDetector();
        for (var i = 0; i < 79; i++)
        {
            vad.AddFrame(Quiet, 100).Should().Be(VadState.Waiting);
        }
        vad.AddFrame(Quiet, 100).Should().Be(VadState.Done);
        vad.StopReason.Should().Be("no-speech");
        vad.HasSpeech.Should().BeFalse();
    }

    [Fact]
    public void Max_Duration_Caps_Long_Speech()
    {
        var vad = new VoiceActivityDetector
        {
            SilenceStopMs = 5000,
            StartTimeoutMs = 8000,
            MaxDurationMs = 1000,
            MinSpeechMs = 200,
        };

        vad.AddFrame(Loud, 100);
        vad.AddFrame(Loud, 100);
        for (var i = 0; i < 7; i++)
        {
            vad.AddFrame(Loud, 100).Should().Be(VadState.Hearing);
        }
        vad.AddFrame(Loud, 100).Should().Be(VadState.Done);
        vad.StopReason.Should().Be("max");
        vad.HasSpeech.Should().BeTrue();
    }

    [Fact]
    public void ForceStop_Ends_Immediately_With_Reason()
    {
        var vad = NewDetector();
        vad.AddFrame(Loud, 100);
        vad.ForceStop("manual");
        vad.State.Should().Be(VadState.Done);
        vad.StopReason.Should().Be("manual");

        // Frames after Done are ignored.
        vad.AddFrame(Loud, 100).Should().Be(VadState.Done);
    }

    [Fact]
    public void Quiet_Room_Noise_Does_Not_Trigger_Speech()
    {
        var vad = NewDetector();
        // Steady low background noise around 0.1 stays under threshold (>= 0.18).
        for (var i = 0; i < 50; i++)
        {
            vad.AddFrame(0.1, 100).Should().Be(VadState.Waiting);
        }
        vad.HasSpeech.Should().BeFalse();
    }

    [Fact]
    public void Sensitive_Batch_Threshold_Hears_Quiet_Speech()
    {
        var vad = new VoiceActivityDetector
        {
            SilenceStopMs = 900,
            StartTimeoutMs = 6000,
            MaxDurationMs = 15000,
            MinSpeechMs = 100,
            MinThreshold = 0.07,
            NoiseMargin = 0.06,
            MaxThreshold = 0.35,
            InitialNoiseFloor = 0.02,
        };
        vad.AddFrame(0.12, 80).Should().Be(VadState.Waiting);
        vad.AddFrame(0.12, 80).Should().Be(VadState.Hearing);
        vad.HasSpeech.Should().BeTrue();
    }

    [Theory]
    [InlineData(45, false, "no-speech", true, false, true)]
    [InlineData(45, false, "no-speech", false, false, false)]
    [InlineData(45, true, "silence", false, false, true)]
    [InlineData(45, false, "no-speech", false, true, true)]
    [InlineData(44, true, "silence", true, true, false)]
    public void BatchVoiceGate_Transcribes_When_Mic_Signal_Was_Heard(
        int wavLength, bool vadHeard, string vadStop, bool heardSignal, bool stopRequested, bool expected)
    {
        BatchVoiceGate.ShouldTranscribe(wavLength, vadHeard, vadStop, heardSignal, stopRequested)
            .Should().Be(expected);
    }

    [Fact]
    public void Noise_Floor_Adapts_Down_In_A_Quiet_Room()
    {
        var vad = NewDetector();
        var start = vad.NoiseFloor;
        for (var i = 0; i < 100; i++) vad.AddFrame(0.0, 100);
        vad.NoiseFloor.Should().BeLessThan(start);
        vad.Threshold.Should().BeGreaterOrEqualTo(vad.MinThreshold);
    }

    [Fact]
    public void Wav_Header_Describes_Pcm16_Mono_24k()
    {
        var pcm = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var wav = VoiceWav.FromPcm16(pcm, 24000, 1);

        wav.Length.Should().Be(44 + pcm.Length);
        Encoding.ASCII.GetString(wav, 0, 4).Should().Be("RIFF");
        BitConverter.ToInt32(wav, 4).Should().Be(36 + pcm.Length);
        Encoding.ASCII.GetString(wav, 8, 4).Should().Be("WAVE");
        Encoding.ASCII.GetString(wav, 12, 4).Should().Be("fmt ");
        BitConverter.ToInt32(wav, 16).Should().Be(16);
        BitConverter.ToInt16(wav, 20).Should().Be(1);      // PCM
        BitConverter.ToInt16(wav, 22).Should().Be(1);      // mono
        BitConverter.ToInt32(wav, 24).Should().Be(24000);  // sample rate
        BitConverter.ToInt32(wav, 28).Should().Be(48000);  // byte rate
        BitConverter.ToInt16(wav, 32).Should().Be(2);      // block align
        BitConverter.ToInt16(wav, 34).Should().Be(16);     // bits per sample
        Encoding.ASCII.GetString(wav, 36, 4).Should().Be("data");
        BitConverter.ToInt32(wav, 40).Should().Be(pcm.Length);

        wav[44].Should().Be(1);
        wav[^1].Should().Be(8);
    }

    [Fact]
    public void Wav_Truncates_Odd_Length_And_Handles_Null()
    {
        var odd = VoiceWav.FromPcm16(new byte[] { 1, 2, 3, 4, 5 }, 24000, 1);
        odd.Length.Should().Be(44 + 4);
        BitConverter.ToInt32(odd, 40).Should().Be(4);

        var empty = VoiceWav.FromPcm16(null, 24000, 1);
        empty.Length.Should().Be(44);
        BitConverter.ToInt32(empty, 40).Should().Be(0);
    }
}
