using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WinRT;
using global::Windows.Media;
using global::Windows.Media.Audio;
using global::Windows.Media.Capture;
using global::Windows.Media.MediaProperties;
using global::Windows.Media.Render;

namespace VoxClick.Windows;

public enum VadState
{
    /// <summary>Waiting for the user to start speaking.</summary>
    Waiting,
    /// <summary>Speech has been confirmed; waiting for the trailing silence.</summary>
    Hearing,
    /// <summary>Recording should stop now.</summary>
    Done,
}

/// <summary>
/// Pure voice-activity detector for hands-free capture. After the wake word
/// it waits up to <see cref="StartTimeoutMs"/> for speech to begin, then stops
/// <see cref="SilenceStopMs"/> (5 s) after the user stops speaking. It adapts
/// its threshold to the room's noise floor and ignores tiny blips shorter
/// than <see cref="MinSpeechMs"/> so a cough does not restart the countdown.
/// Kept free of audio-device code so the timing rules can be unit-tested.
/// </summary>
public sealed class VoiceActivityDetector
{
    public int SilenceStopMs { get; init; } = 5000;
    public int StartTimeoutMs { get; init; } = 8000;
    public int MaxDurationMs { get; init; } = 30000;
    public int MinSpeechMs { get; init; } = 200;
    public double MinThreshold { get; init; } = 0.15;
    public double NoiseMargin { get; init; } = 0.10;
    public double MaxThreshold { get; init; } = 0.45;
    public double InitialNoiseFloor { get; init; } = 0.06;

    public VadState State { get; private set; } = VadState.Waiting;
    public bool HasSpeech { get; private set; }
    public int ElapsedMs { get; private set; }
    /// <summary>Continuous silence since the last confirmed speech.</summary>
    public int SilenceMs { get; private set; }
    public int SpeechMs { get; private set; }
    public string StopReason { get; private set; } = "";
    public double NoiseFloor { get; private set; }
    public double Threshold { get; private set; }

    private int _speechRunMs;

    public VoiceActivityDetector()
    {
        NoiseFloor = InitialNoiseFloor;
        Threshold = Math.Clamp(NoiseFloor + NoiseMargin, MinThreshold, MaxThreshold);
    }

    /// <summary>
    /// Feeds one analysis frame (level 0..1 from <see cref="AudioLevel.Level"/>)
    /// and returns the new state.
    /// </summary>
    public VadState AddFrame(double level, int frameMs)
    {
        if (State == VadState.Done) return State;
        if (frameMs <= 0) frameMs = 1;

        ElapsedMs += frameMs;
        Threshold = Math.Clamp(NoiseFloor + NoiseMargin, MinThreshold, MaxThreshold);
        var isSpeech = level >= Threshold;

        if (isSpeech)
        {
            _speechRunMs += frameMs;
            if (_speechRunMs >= MinSpeechMs)
            {
                HasSpeech = true;
                SilenceMs = 0;
                SpeechMs += frameMs;
                State = VadState.Hearing;
            }
            else if (HasSpeech)
            {
                // A very short blip does not reset the silence countdown.
                SilenceMs += frameMs;
            }
        }
        else
        {
            _speechRunMs = 0;
            // Adapt the noise floor only while the room is quiet.
            NoiseFloor = NoiseFloor * 0.97 + Math.Clamp(level, 0, 1) * 0.03;

            if (HasSpeech)
            {
                SilenceMs += frameMs;
                if (SilenceMs >= SilenceStopMs)
                {
                    State = VadState.Done;
                    StopReason = "silence";
                    return State;
                }
            }
            else if (ElapsedMs >= StartTimeoutMs)
            {
                State = VadState.Done;
                StopReason = "no-speech";
                return State;
            }
        }

        if (ElapsedMs >= MaxDurationMs)
        {
            State = VadState.Done;
            StopReason = HasSpeech ? "max" : "no-speech";
        }

        return State;
    }

    /// <summary>Stops the recording immediately (manual toggle-off or cancellation).</summary>
    public void ForceStop(string reason = "manual")
    {
        if (State == VadState.Done) return;
        State = VadState.Done;
        StopReason = reason;
    }
}

/// <summary>
/// The voice-activity settings the live push-to-talk session uses. They match
/// the batch recorder (MinThreshold 0.07, NoiseMargin 0.06) because the old
/// 0.15 floor missed quiet, soft and distant speakers: the level never passed
/// the VAD, no partial ran, and the turn was discarded when the key came up.
/// </summary>
public static class StreamingVadPolicy
{
    public const double MinThreshold = 0.07;
    public const double NoiseMargin = 0.06;
    public const double MaxThreshold = 0.35;
    public const double InitialNoiseFloor = 0.02;
    public const int MinSpeechMs = 120;
    public const int MaxDurationMs = 60000;

    public static VoiceActivityDetector Create(int silenceStopMs, int startTimeoutMs = 5000) =>
        new()
        {
            SilenceStopMs = silenceStopMs,
            StartTimeoutMs = startTimeoutMs,
            MaxDurationMs = MaxDurationMs,
            MinSpeechMs = MinSpeechMs,
            MinThreshold = MinThreshold,
            NoiseMargin = NoiseMargin,
            MaxThreshold = MaxThreshold,
            InitialNoiseFloor = InitialNoiseFloor,
        };
}

/// <summary>
/// Decides whether a recorded batch clip should be sent to speech-to-text.
/// A real microphone signal outweighs a conservative VAD "no-speech" verdict,
/// so quiet speakers are not silently dropped before transcription.
/// </summary>
public static class BatchVoiceGate
{
    public static bool ShouldTranscribe(
        int wavLength,
        bool vadHeard,
        string? vadStop,
        bool heardSignal,
        bool stopRequested)
    {
        if (wavLength <= 44) return false;
        if (vadHeard || heardSignal || stopRequested) return true;
        return !string.Equals(vadStop, "no-speech", StringComparison.Ordinal);
    }
}

/// <summary>
/// Pure adaptive end-of-turn timing: ends the turn quickly when the partial
/// transcript looks finished or the room is quiet, and waits a little longer
/// over trailing connectives or noisy input.
/// </summary>
public static class EndpointPolicy
{
    public const int MinSilenceMs = 220;
    public const int DefaultSilenceMs = 450;
    public const int CompleteCommandSilenceMs = 300;
    public const int MaxSilenceMs = 650;

    private static readonly System.Collections.Generic.HashSet<string> ContinuationWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "or", "then", "but", "the", "a", "an", "to", "of", "in", "on", "at", "for", "with", "from", "my", "your", "that", "this", "is", "are",
    };

    public static int SilenceMs(string? partial, double noiseFloor = 0, bool completeCommand = false)
    {
        var text = (partial ?? string.Empty).Trim();
        var ms = DefaultSilenceMs;
        if (text.Length > 0)
        {
            var last = text[^1];
            if (last is '.' or '?' or '!' or '。' or '？' or '！') ms = MinSilenceMs;
            else if (last == ',') ms = MaxSilenceMs;
            else if (EndsWithContinuation(text)) ms = MaxSilenceMs;
            else if (completeCommand) ms = CompleteCommandSilenceMs;
        }

        if (noiseFloor > 0.12) ms += 100;
        else if (noiseFloor > 0 && noiseFloor < 0.04) ms -= 50;

        return Math.Clamp(ms, MinSilenceMs, 700);
    }

    private static bool EndsWithContinuation(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return false;
        var tail = words[^1].Trim('.', '!', '?', ',', ';', ':');
        return ContinuationWords.Contains(tail);
    }
}

/// <summary>WAV container helpers for the captured PCM16 mono audio.</summary>
public static class VoiceWav
{
    public static byte[] FromPcm16(byte[]? pcm, int sampleRate = 24000, int channels = 1)
    {
        var data = pcm ?? Array.Empty<byte>();
        // Data chunk must stay sample-aligned.
        var dataSize = data.Length - (data.Length % (2 * channels));
        using var ms = new MemoryStream(44 + dataSize);
        using var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);

        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataSize);
        w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        w.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        w.Write(dataSize);
        w.Write(data, 0, dataSize);
        w.Flush();
        return ms.ToArray();
    }
}

/// <summary>
/// Hands-free microphone capture: records 24 kHz mono PCM16 through AudioGraph,
/// feeds live levels to a <see cref="VoiceActivityDetector"/>, trims leading
/// and trailing silence, and returns a ready-to-send WAV. Stops automatically
/// after the configured silence, on the max duration, or when cancelled.
/// </summary>
public sealed class HandsFreeVoiceRecorder : IDisposable
{
    private const int SampleRate = VoiceFormat.SampleRate;
    private const int LeadKeepSamples = SampleRate * 150 / 1000;
    private const int TailKeepSamples = SampleRate * 350 / 1000;

    public sealed class Result
    {
        public byte[] Wav { get; init; } = Array.Empty<byte>();
        public bool HasSpeech { get; init; }
        public string StopReason { get; init; } = "";
        public int DurationMs { get; init; }
        public double PeakLevel { get; init; }

        public static Result Empty(string reason) => new() { StopReason = reason };
    }

    private readonly object _lock = new();
    private readonly MemoryStream _pcm = new();
    private AudioGraph? _graph;
    private AudioFrameOutputNode? _output;
    private VoiceActivityDetector? _detector;
    private TaskCompletionSource<Result>? _tcs;
    private bool _finished;
    private long _totalSamples;
    private int _runStartSample = -1;
    private int _firstSpeechSample = -1;
    private int _lastSpeechSample;
    private double _peak;

    /// <summary>Live input level 0..1, raised for every captured frame.</summary>
    public event Action<double>? Level;

    /// <summary>Raised once when capture starts, so callers can show "listening".</summary>
    public event Action? Started;

    public async Task<Result> RecordAsync(VoiceActivityDetector detector, CancellationToken token)
    {
        if (token.IsCancellationRequested) return Result.Empty("manual");

        _detector = detector;
        _tcs = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => Finish("manual"));

        AudioGraph? graph = null;
        try
        {
            var settings = new AudioGraphSettings(AudioRenderCategory.Speech)
            {
                EncodingProperties = VoiceFormat.Encoding(),
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,
            };

            // The wake recognizer releases the microphone asynchronously, so the
            // first open can transiently fail; retry briefly before giving up.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (token.IsCancellationRequested) return Result.Empty("manual");

                var created = await AudioGraph.CreateAsync(settings);
                if (created.Status == AudioGraphCreationStatus.Success && created.Graph != null)
                {
                    graph = created.Graph;
                    var device = await graph.CreateDeviceInputNodeAsync(MediaCategory.Speech);
                    if (device.Status == AudioDeviceNodeCreationStatus.Success && device.DeviceInputNode != null)
                    {
                        var output = graph.CreateFrameOutputNode(VoiceFormat.Encoding());
                        device.DeviceInputNode.AddOutgoingConnection(output);
                        graph.QuantumStarted += OnQuantumStarted;
                        _graph = graph;
                        _output = output;
                        graph.Start();
                        Started?.Invoke();
                        return await _tcs.Task;
                    }
                }

                try { graph?.Dispose(); } catch { }
                graph = null;
                if (attempt < 2)
                {
                    await Task.Delay(180, token);
                }
            }

            return Result.Empty("mic-unavailable");
        }
        catch (OperationCanceledException)
        {
            return Result.Empty("manual");
        }
        catch (Exception ex)
        {
            StartupLog.Write("voice capture", ex);
            return Result.Empty("mic-error");
        }
        finally
        {
            if (graph != null)
            {
                try { graph.QuantumStarted -= OnQuantumStarted; } catch { }
                try { graph.Stop(); } catch { }
                try { graph.Dispose(); } catch { }
            }
            _graph = null;
            _output = null;
            _detector = null;
        }
    }

    private unsafe void OnQuantumStarted(AudioGraph sender, object args)
    {
        if (_finished) return;
        try
        {
            var output = _output;
            if (output == null) return;

            using var frame = output.GetFrame();
            if (frame == null) return;

            using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
            using var reference = buffer.CreateReference();
            reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data, out _);

            var byteCount = (int)buffer.Length;
            if (byteCount < 2) return;
            byteCount -= byteCount % 2;
            var sampleCount = byteCount / 2;
            if (sampleCount <= 0) return;

            var samples = new short[sampleCount];
            for (var i = 0; i < sampleCount; i++)
            {
                samples[i] = (short)(data[i * 2] | (data[i * 2 + 1] << 8));
            }

            var level = AudioLevel.Level(samples);
            var frameMs = Math.Max(1, (int)Math.Round(sampleCount * 1000.0 / SampleRate));

            lock (_lock)
            {
                if (_finished) return;

                if (level > _peak) _peak = level;
                var frameStart = _totalSamples;
                _totalSamples += sampleCount;

                var bytes = new byte[byteCount];
                for (var i = 0; i < sampleCount; i++)
                {
                    var u = (ushort)samples[i];
                    bytes[i * 2] = (byte)(u & 0xFF);
                    bytes[i * 2 + 1] = (byte)(u >> 8);
                }
                _pcm.Write(bytes, 0, bytes.Length);

                var detector = _detector;
                if (detector != null)
                {
                    var state = detector.AddFrame(level, frameMs);
                    if (level >= detector.Threshold)
                    {
                        if (_runStartSample < 0) _runStartSample = (int)Math.Min(int.MaxValue, frameStart);
                        if (detector.HasSpeech)
                        {
                            if (_firstSpeechSample < 0) _firstSpeechSample = _runStartSample;
                            _lastSpeechSample = (int)Math.Min(int.MaxValue, _totalSamples);
                        }
                    }
                    else
                    {
                        _runStartSample = -1;
                    }

                    if (state == VadState.Done)
                    {
                        FinishLocked(detector.StopReason);
                    }
                }
            }

            Level?.Invoke(level);
        }
        catch (Exception ex)
        {
            StartupLog.Write("voice capture frame", ex);
            lock (_lock) { FinishLocked("error"); }
        }
    }

    private void Finish(string reason)
    {
        lock (_lock) { FinishLocked(reason); }
    }

    private void FinishLocked(string reason)
    {
        if (_finished) return;
        _finished = true;

        var detector = _detector;
        var hasSpeech = detector?.HasSpeech == true;
        var pcm = _pcm.ToArray();

        // Trim the leading silence and the trailing 5 s of silence we waited
        // through, keeping a short natural lead/tail around the speech.
        if (hasSpeech && _firstSpeechSample >= 0 && _lastSpeechSample > _firstSpeechSample)
        {
            var startSample = Math.Max(0, _firstSpeechSample - LeadKeepSamples);
            var endSample = Math.Min((int)Math.Min(int.MaxValue, _totalSamples), _lastSpeechSample + TailKeepSamples);
            var startByte = Math.Min(pcm.Length, startSample * 2);
            var endByte = Math.Min(pcm.Length, endSample * 2);
            endByte -= endByte % 2;
            if (endByte > startByte)
            {
                var trimmed = new byte[endByte - startByte];
                Buffer.BlockCopy(pcm, startByte, trimmed, 0, trimmed.Length);
                pcm = trimmed;
            }
        }

        var wav = hasSpeech && pcm.Length > 0
            ? VoiceWav.FromPcm16(pcm, SampleRate, VoiceFormat.Channels)
            : Array.Empty<byte>();

        _tcs?.TrySetResult(new Result
        {
            Wav = wav,
            HasSpeech = hasSpeech,
            StopReason = reason,
            DurationMs = detector?.ElapsedMs ?? 0,
            PeakLevel = _peak,
        });
    }

    public void Dispose()
    {
        try { _graph?.Stop(); } catch { }
        try { _graph?.Dispose(); } catch { }
        _graph = null;
        _output = null;
    }
}
