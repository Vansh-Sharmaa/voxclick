using System;
using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public class AudioLevelTests
{
    [Fact]
    public void Pcm16_Silence_IsZero()
    {
        var pcm = new byte[320];
        AudioLevel.LevelPcm16(pcm).Should().Be(0);
    }

    [Fact]
    public void Pcm16_Loud_IsHigher_Than_Quiet()
    {
        static byte[] Tone(short amplitude, int samples)
        {
            var bytes = new byte[samples * 2];
            for (var i = 0; i < samples; i++)
            {
                var s = (short)((i % 2 == 0 ? amplitude : -amplitude));
                bytes[i * 2] = (byte)(s & 0xff);
                bytes[i * 2 + 1] = (byte)((s >> 8) & 0xff);
            }
            return bytes;
        }

        var loud = AudioLevel.LevelPcm16(Tone(16000, 1280));
        var quiet = AudioLevel.LevelPcm16(Tone(300, 1280));

        loud.Should().BeGreaterThan(quiet);
        loud.Should().BeGreaterThan(0.5);
        quiet.Should().BeLessThan(0.5);
    }
}
