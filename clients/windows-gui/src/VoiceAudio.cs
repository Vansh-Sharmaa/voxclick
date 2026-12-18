using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using WinRT;
using global::Windows.Media;
using global::Windows.Media.Audio;
using global::Windows.Media.Capture;
using global::Windows.Media.MediaProperties;
using global::Windows.Media.Render;

namespace Freefall.Windows;

/// <summary>The brain's voice format: 24 kHz mono PCM16, sent in 20-40 ms chunks.</summary>
internal static class VoiceFormat
{
    public const int SampleRate = 24_000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int BytesPerSample = BitsPerSample / 8;
    public const int ChunkSamples = SampleRate * 40 / 1000;

    public static AudioEncodingProperties Encoding()
        => AudioEncodingProperties.CreatePcm(SampleRate, Channels, BitsPerSample);
}

/// <summary>RMS level in 0...1 (dBFS -50...0 mapped linearly), for the listening rings.</summary>
public static class AudioLevel
{
    public static double Level(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty)
        {
            return 0;
        }

        var sum = 0.0;
        foreach (var v in samples)
        {
            var f = v / 32768.0;
            sum += f * f;
        }

        var rms = Math.Sqrt(sum / samples.Length);
        if (rms <= 0)
        {
            return 0;
        }

        var db = 20 * Math.Log10(rms);
        return Math.Min(1, Math.Max(0, (db + 50) / 50));
    }

    /// <summary>RMS level 0...1 for little-endian PCM16 bytes, same scale as <see cref="Level"/>.</summary>
    public static double LevelPcm16(ReadOnlySpan<byte> pcm16)
    {
        var count = pcm16.Length / 2;
        if (count == 0)
        {
            return 0;
        }

        var sum = 0.0;
        for (var i = 0; i < count; i++)
        {
            var sample = (short)(pcm16[i * 2] | (pcm16[i * 2 + 1] << 8));
            var f = sample / 32768.0;
            sum += f * f;
        }

        var rms = Math.Sqrt(sum / count);
        if (rms <= 0)
        {
            return 0;
        }

        var db = 20 * Math.Log10(rms);
        return Math.Min(1, Math.Max(0, (db + 50) / 50));
    }
}

/// <summary>
/// Microphone to 24 kHz mono PCM16 chunks. Nothing opens the microphone until
/// <see cref="StartAsync"/>; the user holds the talk key to get there.
/// </summary>
public sealed class MicStreamer : IDisposable
{
    private AudioGraph? _graph;
    private AudioFrameOutputNode? _output;
    private readonly List<short> _pending = new();
    private readonly object _lock = new();
    private bool _disposed;
    private bool _failed;

    /// <summary>One 40 ms chunk of little-endian PCM16, ready for the engine.</summary>
    public event Action<byte[]>? Chunk;

    /// <summary>0...1, as the audio arrives.</summary>
    public event Action<double>? Level;

    public bool Running { get; private set; }

    public async Task<bool> StartAsync()
    {
        if (Running)
        {
            return true;
        }

        _failed = false;
        AudioGraph? graph = null;
        try
        {
            var settings = new AudioGraphSettings(AudioRenderCategory.Speech)
            {
                EncodingProperties = VoiceFormat.Encoding(),
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency
            };
            var created = await AudioGraph.CreateAsync(settings);
            if (created.Status != AudioGraphCreationStatus.Success || created.Graph == null)
            {
                return false;
            }

            graph = created.Graph;
            var device = await graph.CreateDeviceInputNodeAsync(MediaCategory.Speech);
            if (device.Status != AudioDeviceNodeCreationStatus.Success || device.DeviceInputNode == null)
            {
                graph.Dispose();
                return false;
            }

            var output = graph.CreateFrameOutputNode(VoiceFormat.Encoding());
            device.DeviceInputNode.AddOutgoingConnection(output);
            graph.QuantumStarted += (sender, _) => OnQuantumStarted();
            graph.Start();

            _graph = graph;
            _output = output;
            Running = true;
            return true;
        }
        catch
        {
            graph?.Dispose();
            return false;
        }
    }

    public void Stop()
    {
        if (!Running)
        {
            return;
        }

        Running = false;
        _graph?.Stop();
        _graph?.Dispose();
        _graph = null;
        _output = null;

        byte[]? tail = null;
        lock (_lock)
        {
            if (_pending.Count > 0)
            {
                tail = ToBytes(_pending.ToArray());
                _pending.Clear();
            }
        }

        // The last partial chunk still has to reach the brain, or the final
        // syllable is the one it never hears.
        if (tail != null)
        {
            Chunk?.Invoke(tail);
        }
    }

    // A bad audio device or a failed buffer cast repeats every quantum (tens of
    // times a second). Log and stop once instead of flooding startup-error.log.
    private unsafe void OnQuantumStarted()
    {
        if (_failed)
        {
            return;
        }

        try
        {
            OnQuantumStartedCore();
        }
        catch (Exception ex)
        {
            _failed = true;
            StartupLog.Write("microphone", ex);
            Stop();
        }
    }

    private unsafe void OnQuantumStartedCore()
    {
        var sender = _output;
        if (!Running || sender == null)
        {
            return;
        }

        using var frame = sender.GetFrame();
        if (frame == null)
        {
            return;
        }

        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data, out _);

        var count = (int)buffer.Length / VoiceFormat.BytesPerSample;
        if (count <= 0)
        {
            return;
        }

        var samples = new short[count];
        for (var i = 0; i < count; i++)
        {
            samples[i] = (short)(data[i * 2] | (data[i * 2 + 1] << 8));
        }

        Level?.Invoke(AudioLevel.Level(samples));

        List<byte[]>? chunks = null;
        lock (_lock)
        {
            _pending.AddRange(samples);
            while (_pending.Count >= VoiceFormat.ChunkSamples)
            {
                var chunk = _pending.GetRange(0, VoiceFormat.ChunkSamples).ToArray();
                _pending.RemoveRange(0, VoiceFormat.ChunkSamples);
                (chunks ??= new List<byte[]>()).Add(ToBytes(chunk));
            }
        }

        if (chunks == null)
        {
            return;
        }

        foreach (var chunk in chunks)
        {
            Chunk?.Invoke(chunk);
        }
    }

    private static byte[] ToBytes(short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var u = (ushort)samples[i];
            bytes[i * 2] = (byte)(u & 0xFF);
            bytes[i * 2 + 1] = (byte)(u >> 8);
        }

        return bytes;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}

/// <summary>
/// Where the agent's voice goes: PCM16 24 kHz mono frames from the brain,
/// played as they arrive. <see cref="Flush"/> silences it at once.
/// </summary>
public sealed class VoicePlayer : IDisposable
{
    private AudioGraph? _graph;
    private AudioFrameInputNode? _input;
    private readonly Queue<byte[]> _queue = new();
    private byte[]? _current;
    private int _offset;
    private readonly object _lock = new();
    private bool _disposed;
    private bool _failed;

    public bool Running { get; private set; }

    /// <summary>True while queued audio is still playing or waiting to play.</summary>
    public bool IsPlaying
    {
        get
        {
            lock (_lock)
            {
                return _current != null || _queue.Count > 0;
            }
        }
    }

    public async Task<bool> StartAsync()
    {
        if (Running)
        {
            return true;
        }

        _failed = false;
        AudioGraph? graph = null;
        try
        {
            var settings = new AudioGraphSettings(AudioRenderCategory.Speech)
            {
                EncodingProperties = VoiceFormat.Encoding(),
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency
            };
            var created = await AudioGraph.CreateAsync(settings);
            if (created.Status != AudioGraphCreationStatus.Success || created.Graph == null)
            {
                return false;
            }

            graph = created.Graph;
            var output = await graph.CreateDeviceOutputNodeAsync();
            if (output.Status != AudioDeviceNodeCreationStatus.Success || output.DeviceOutputNode == null)
            {
                graph.Dispose();
                return false;
            }

            var input = graph.CreateFrameInputNode(VoiceFormat.Encoding());
            input.AddOutgoingConnection(output.DeviceOutputNode);
            input.QuantumStarted += (sender, args) => OnQuantumStarted(sender, args.RequiredSamples);
            graph.Start();

            _graph = graph;
            _input = input;
            Running = true;
            return true;
        }
        catch
        {
            graph?.Dispose();
            return false;
        }
    }

    /// <summary>Queues PCM16 24 kHz mono; frames play in order.</summary>
    public void Play(byte[] pcm)
    {
        if (!Running || pcm.Length < VoiceFormat.BytesPerSample)
        {
            return;
        }

        lock (_lock)
        {
            _queue.Enqueue(pcm);
        }
    }

    /// <summary>Drops everything queued and stays silent until the next <see cref="Play"/>.</summary>
    public void Flush()
    {
        lock (_lock)
        {
            _queue.Clear();
            _current = null;
            _offset = 0;
        }
    }

    // See MicStreamer: fail once rather than log the same COM error per quantum.
    private unsafe void OnQuantumStarted(AudioFrameInputNode sender, int needed)
    {
        if (_failed)
        {
            return;
        }

        try
        {
            OnQuantumStartedCore(sender, needed);
        }
        catch (Exception ex)
        {
            _failed = true;
            StartupLog.Write("voice playback", ex);
            Flush();
        }
    }

    private unsafe void OnQuantumStartedCore(AudioFrameInputNode sender, int needed)
    {
        while (needed > 0)
        {
            var available = AvailableSamples();
            var take = Math.Min(needed, available);
            if (take <= 0)
            {
                return;
            }

            var frame = new AudioFrame((uint)(take * VoiceFormat.BytesPerSample));
            using (var buffer = frame.LockBuffer(AudioBufferAccessMode.Write))
            using (var reference = buffer.CreateReference())
            {
                reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data, out _);
                CopyOut(data, take * VoiceFormat.BytesPerSample);
            }

            sender.AddFrame(frame);
            needed -= take;
        }
    }

    private int AvailableSamples()
    {
        lock (_lock)
        {
            var bytes = (_current?.Length ?? 0) - _offset;
            foreach (var queued in _queue)
            {
                bytes += queued.Length;
            }

            return bytes / VoiceFormat.BytesPerSample;
        }
    }

    private unsafe void CopyOut(byte* destination, int bytes)
    {
        var written = 0;
        lock (_lock)
        {
            while (written < bytes)
            {
                if (_current == null)
                {
                    if (_queue.Count == 0)
                    {
                        break;
                    }

                    _current = _queue.Dequeue();
                    _offset = 0;
                }

                var take = Math.Min(bytes - written, _current.Length - _offset);
                // A chunk that ends mid-sample would shift every sample after it.
                take -= take % VoiceFormat.BytesPerSample;
                if (take <= 0)
                {
                    break;
                }

                Marshal.Copy(_current, _offset, (IntPtr)(destination + written), take);
                _offset += take;
                written += take;
                if (_offset >= _current.Length)
                {
                    _current = null;
                    _offset = 0;
                }
            }
        }

        for (; written < bytes; written++)
        {
            destination[written] = 0;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Running = false;
        _graph?.Stop();
        _graph?.Dispose();
        _graph = null;
        _input = null;
    }
}

// CreateReference() is projected as WinRT.IInspectable; a plain C# cast cannot
// QueryInterface to this native interface. As<T>() from the WinRT projection
// does the QueryInterface, so call sites use reference.As<IMemoryBufferByteAccess>().
[ComImport]
[Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal unsafe interface IMemoryBufferByteAccess
{
    void GetBuffer(out byte* buffer, out uint capacity);
}
