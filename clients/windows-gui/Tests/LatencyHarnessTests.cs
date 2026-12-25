using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

/// <summary>A deterministic clip of synthetic speech bursts and pauses, in 80 ms units.</summary>
internal sealed class ScriptedClip
{
    private readonly List<(int Ms, bool Speech)> _segments = new();

    public int SampleRate { get; init; } = StreamingMicCapture.SampleRate;

    public ScriptedClip Say(int ms)
    {
        _segments.Add((ms, true));
        return this;
    }

    public ScriptedClip Pause(int ms)
    {
        _segments.Add((ms, false));
        return this;
    }

    public int DurationMs => _segments.Sum(s => s.Ms);

    public int SpeechEndMs
    {
        get
        {
            var end = 0;
            var elapsed = 0;
            foreach (var (ms, speech) in _segments)
            {
                elapsed += ms;
                if (speech) end = elapsed;
            }
            return end;
        }
    }

    public byte[] ToPcm16()
    {
        const double amplitude = 0.35;
        const double frequency = 440;
        var pcm = new List<byte>();
        var sampleIndex = 0;
        foreach (var (ms, speech) in _segments)
        {
            var samples = SampleRate * ms / 1000;
            for (var i = 0; i < samples; i++, sampleIndex++)
            {
                var value = speech
                    ? (short)Math.Round(Math.Sin(2 * Math.PI * frequency * sampleIndex / SampleRate) * amplitude * 32767)
                    : (short)0;
                pcm.Add((byte)(value & 0xff));
                pcm.Add((byte)((value >> 8) & 0xff));
            }
        }
        return pcm.ToArray();
    }

    public byte[] ToWav() => VoiceWav.FromPcm16(ToPcm16(), SampleRate, 1);
}

internal sealed record WaveData(int SampleRate, int Channels, int BitsPerSample, byte[] Pcm);

internal static class WaveFileReader
{
    public static WaveData Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 44 ||
            Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
        {
            throw new InvalidDataException("Not a RIFF/WAVE file");
        }

        var sampleRate = 0;
        var channels = 0;
        var bits = 0;
        byte[]? pcm = null;
        var pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var id = Encoding.ASCII.GetString(bytes, pos, 4);
            var size = BitConverter.ToInt32(bytes, pos + 4);
            var body = pos + 8;
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(bytes, body + 2);
                sampleRate = BitConverter.ToInt32(bytes, body + 4);
                bits = BitConverter.ToInt16(bytes, body + 14);
            }
            else if (id == "data")
            {
                pcm = new byte[size];
                Buffer.BlockCopy(bytes, body, pcm, 0, size);
            }
            pos = body + size + (size % 2);
        }

        if (pcm == null) throw new InvalidDataException("WAV has no data chunk");
        return new WaveData(sampleRate, channels, bits, pcm);
    }
}

internal sealed class TempWaveFile : IDisposable
{
    public string Path { get; }

    private TempWaveFile(string path)
    {
        Path = path;
    }

    public static TempWaveFile FromClip(ScriptedClip clip)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"voxclick-latency-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(path, clip.ToWav());
        return new TempWaveFile(path);
    }

    public void Dispose()
    {
        try { File.Delete(Path); } catch { }
    }
}

internal sealed record FiredCommand(int AtMs, string Text, RouteDecision Decision);

internal sealed class LatencyReport
{
    public List<FiredCommand> Commands { get; } = new();
    public int SpeechEndMs { get; init; }
    public int TurnEndMs { get; init; }
    public int EndpointLatencyMs => TurnEndMs - SpeechEndMs;
    public FiredCommand? First => Commands.Count > 0 ? Commands[0] : null;
}

/// <summary>
/// Replays a scripted WAV file through the real voice-activity detector and
/// streaming command extractor/router, with scripted transcript snapshots
/// arriving at fixed times. Produces simulated, machine-independent timings
/// so latency regressions are caught by unit tests.
/// </summary>
internal static class LatencyHarness
{
    private const int StableHits = 2;
    private const int InstantAppMatchScore = 95;

    public static LatencyReport Run(
        string wavPath,
        IReadOnlyList<(int AtMs, string Text)> hypotheses,
        string? finalText,
        Func<string, RouteDecision>? route = null,
        Func<string, int>? appMatchScore = null,
        ScriptedClip? clip = null)
    {
        route ??= text => CommandRouter.Route(text, hasGeminiKey: true);
        var wave = WaveFileReader.Read(wavPath);
        wave.Channels.Should().Be(1);
        wave.BitsPerSample.Should().Be(16);
        var frameMs = 80;
        var frameBytes = wave.SampleRate * 2 * frameMs / 1000;
        var frameCount = wave.Pcm.Length / frameBytes;

        var vad = new VoiceActivityDetector
        {
            SilenceStopMs = StreamingVoiceSession.SilenceAutoStopMs,
            StartTimeoutMs = StreamingVoiceSession.NoSpeechAutoStopMs,
            MaxDurationMs = 60000,
            MinSpeechMs = 120,
        };

        var reportCommands = new List<FiredCommand>();
        var executed = new List<string>();
        var pendingChunk = "";
        var pendingHits = 0;
        var hypothesisIndex = 0;
        var elapsed = 0;

        void Fire(string text, int atMs)
        {
            reportCommands.Add(new FiredCommand(atMs, text, route(text)));
        }

        void ProcessHypotheses(int atMs)
        {
            while (hypothesisIndex < hypotheses.Count && hypotheses[hypothesisIndex].AtMs <= atMs)
            {
                var text = hypotheses[hypothesisIndex].Text;
                hypothesisIndex++;

                var candidates = StreamingCommandExtractor.CommandsFromHypothesis(text, executed, route);
                string? instant = null;
                if (candidates.Count == 0 && appMatchScore != null)
                {
                    var ready = StreamingCommandExtractor.ReadyAppOpen(text, appMatchScore);
                    if (ready != null && !executed.Contains(ready, StringComparer.OrdinalIgnoreCase))
                    {
                        candidates.Add(ready);
                        var space = ready.IndexOf(' ');
                        var target = space >= 0 ? ready.Substring(space + 1).Trim() : ready;
                        if (appMatchScore(target) >= InstantAppMatchScore) instant = ready;
                    }
                }

                if (candidates.Count == 0)
                {
                    var readyLocal = StreamingCommandExtractor.ReadyLocalCommand(text, executed, route);
                    if (readyLocal != null && !executed.Contains(readyLocal, StringComparer.OrdinalIgnoreCase))
                        candidates.Add(readyLocal);
                }

                if (instant != null)
                {
                    executed.Add(instant);
                    pendingChunk = "";
                    pendingHits = 0;
                    Fire(instant, atMs);
                }
                else if (candidates.Count > 0)
                {
                    if (candidates[0] == pendingChunk)
                    {
                        pendingHits++;
                    }
                    else
                    {
                        pendingChunk = candidates[0];
                        pendingHits = 1;
                    }

                    if (pendingHits >= StableHits)
                    {
                        pendingChunk = "";
                        pendingHits = 0;
                        foreach (var command in candidates)
                        {
                            if (executed.Contains(command, StringComparer.OrdinalIgnoreCase)) continue;
                            executed.Add(command);
                            Fire(command, atMs);
                        }
                    }
                }
                else
                {
                    pendingChunk = "";
                    pendingHits = 0;
                }
            }
        }

        ProcessHypotheses(0);
        for (var i = 0; i < frameCount; i++)
        {
            var frame = new byte[frameBytes];
            Buffer.BlockCopy(wave.Pcm, i * frameBytes, frame, 0, frameBytes);
            var level = AudioLevel.LevelPcm16(frame);
            var state = vad.AddFrame(level, frameMs);
            elapsed += frameMs;
            ProcessHypotheses(elapsed);
            if (state == VadState.Done) break;
        }

        if (!string.IsNullOrWhiteSpace(finalText))
        {
            var executedSnapshot = executed.ToList();
            executed.Clear();
            pendingChunk = "";
            pendingHits = 0;
            var segments = StreamingCommandExtractor.SegmentsFromFinal(finalText, executedSnapshot, route);
            foreach (var segment in segments)
            {
                Fire(segment.Text, elapsed);
            }
        }

        var speechEnd = clip?.SpeechEndMs ?? elapsed;
        return new LatencyReport
        {
            SpeechEndMs = speechEnd,
            TurnEndMs = elapsed,
        }.WithCommands(reportCommands);
    }

    private static LatencyReport WithCommands(this LatencyReport report, IEnumerable<FiredCommand> commands)
    {
        report.Commands.AddRange(commands);
        return report;
    }
}

public class LatencyHarnessTests
{
    // Budgets from SPEED_PLAN_V3: endpoint within ~0.45-0.6 s of speech end,
    // and the first local command fires before the user finishes speaking.
    private const int EndpointBudgetMs = 600;
    private const int FinalCommandBudgetMs = 600;

    [Fact]
    public void ScriptedLocalChain_FiresWhileSpeaking_AndEndsWithinBudget()
    {
        var clip = new ScriptedClip().Say(1120).Pause(800);
        using var wav = TempWaveFile.FromClip(clip);
        var report = LatencyHarness.Run(
            wav.Path,
            hypotheses: new[]
            {
                (560, "open notepad and"),
                (640, "open notepad and"),
            },
            finalText: "open notepad and scroll down",
            clip: clip);

        report.First.Should().NotBeNull();
        report.First!.Text.Should().Be("open notepad");
        report.First.AtMs.Should().Be(640);
        report.First.AtMs.Should().BeLessThan(report.SpeechEndMs, "closed local clauses fire mid-sentence");

        report.Commands.Should().ContainSingle(c => c.Text == "scroll down");
        var final = report.Commands.Last();
        final.Text.Should().Be("scroll down");
        final.Decision.Kind.Should().Be(RouteKind.Local);
        final.Decision.Intent.Should().Be("scroll");
        final.Decision.Target.Should().Be("down");

        report.EndpointLatencyMs.Should().BeLessOrEqualTo(EndpointBudgetMs);
        (final.AtMs - report.SpeechEndMs).Should().BeLessOrEqualTo(FinalCommandBudgetMs);
        report.Commands.Should().OnlyContain(c => c.Decision.Kind == RouteKind.Local);
        report.Commands.Select(c => c.Text).Should().Equal("open notepad", "scroll down");
    }

    [Fact]
    public void ScriptedSafeLocalCommand_FiresMidSentence_AndEndsWithinBudget()
    {
        var clip = new ScriptedClip().Say(960).Pause(640);
        using var wav = TempWaveFile.FromClip(clip);
        var report = LatencyHarness.Run(
            wav.Path,
            hypotheses: new[]
            {
                (400, "scroll down"),
                (480, "scroll down"),
            },
            finalText: "scroll down",
            clip: clip);

        report.First.Should().NotBeNull();
        report.First!.Text.Should().Be("scroll down");
        report.First.Decision.Kind.Should().Be(RouteKind.Local);
        report.First.Decision.Intent.Should().Be("scroll");
        report.First.AtMs.Should().Be(480);
        report.First.AtMs.Should().BeLessThan(report.SpeechEndMs);
        report.Commands.Should().ContainSingle();
        report.EndpointLatencyMs.Should().BeLessOrEqualTo(EndpointBudgetMs);
    }

    [Fact]
    public void ScriptedRiskyClick_WaitsForFinal_NotPartial()
    {
        var clip = new ScriptedClip().Say(720).Pause(640);
        using var wav = TempWaveFile.FromClip(clip);
        var report = LatencyHarness.Run(
            wav.Path,
            hypotheses: new[]
            {
                (320, "click send"),
                (400, "click send"),
            },
            finalText: "click send",
            clip: clip);

        report.Commands.Should().ContainSingle();
        report.First!.Text.Should().Be("click send");
        report.First.AtMs.Should().BeGreaterThanOrEqualTo(report.SpeechEndMs);
        report.EndpointLatencyMs.Should().BeLessOrEqualTo(EndpointBudgetMs);
    }

    [Fact]
    public void ScriptedAppOpen_FiresEarlyOnStableIndexedMatch()
    {
        var clip = new ScriptedClip().Say(960).Pause(640);
        using var wav = TempWaveFile.FromClip(clip);
        var report = LatencyHarness.Run(
            wav.Path,
            hypotheses: new[]
            {
                (320, "open brave"),
                (400, "open brave"),
            },
            finalText: "open brave",
            appMatchScore: q => q == "brave" ? 80 : 0,
            clip: clip);

        report.First.Should().NotBeNull();
        report.First!.Text.Should().Be("open brave");
        report.First.AtMs.Should().Be(400);
        report.First.AtMs.Should().BeLessThan(report.SpeechEndMs);
        report.First.Decision.Kind.Should().Be(RouteKind.Local);
        report.First.Decision.Intent.Should().Be("open");
        report.First.Decision.Target.Should().Be("brave");

        // The final transcript must not fire the already-opened app again.
        report.Commands.Should().ContainSingle();
        report.EndpointLatencyMs.Should().BeLessOrEqualTo(EndpointBudgetMs);
    }

    [Fact]
    public void ScriptedFinalOnly_RoutesAndEndsWithinBudget()
    {
        var clip = new ScriptedClip().Say(720).Pause(640);
        using var wav = TempWaveFile.FromClip(clip);
        var report = LatencyHarness.Run(
            wav.Path,
            hypotheses: Array.Empty<(int, string)>(),
            finalText: "scroll up three",
            clip: clip);

        report.Commands.Should().ContainSingle();
        var command = report.First!;
        command.Text.Should().Be("scroll up three");
        command.Decision.Kind.Should().Be(RouteKind.Local);
        command.Decision.Intent.Should().Be("scroll");
        command.Decision.Target.Should().Be("up 3");
        (command.AtMs - report.SpeechEndMs).Should().BeLessOrEqualTo(FinalCommandBudgetMs);

        // VAD stops on the 450 ms silence threshold quantized to 80 ms frames.
        report.EndpointLatencyMs.Should().Be(480);
        report.EndpointLatencyMs.Should().BeLessOrEqualTo(EndpointBudgetMs);
    }

    [Fact]
    public void ScriptedWavReader_RejectsNonWavGarbage()
    {
        var bad = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"voxclick-bad-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(bad, Encoding.ASCII.GetBytes("not a wave file"));
        try
        {
            Action read = () => WaveFileReader.Read(bad);
            read.Should().Throw<InvalidDataException>();
        }
        finally
        {
            try { File.Delete(bad); } catch { }
        }
    }
}
