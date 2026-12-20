using System;
using System.IO;
using System.Threading.Tasks;
using WinRT;
using global::Windows.Media;
using global::Windows.Media.Audio;
using global::Windows.Media.Capture;
using global::Windows.Media.MediaProperties;
using global::Windows.Media.Render;

namespace VoxClick.Windows;

/// <summary>
/// Push-to-talk microphone capture held entirely in memory: 16 kHz mono PCM16
/// through AudioGraph, returned as a WAV when stopped. Replaces the MCI
/// record/save-to-disk path, so stopping the talk key costs no file I/O.
/// </summary>
public sealed class InMemoryVoiceRecorder : IDisposable
{
    public const int SampleRate = 16000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;

    private readonly object _lock = new();
    private readonly MemoryStream _pcm = new();
    private AudioGraph? _graph;
    private AudioFrameOutputNode? _output;
    private volatile bool _active;
    private long _samples;
    private double _peak;

    public bool IsActive => _active;
    public double PeakLevel => _peak;
    public int DurationMs => (int)(System.Threading.Interlocked.Read(ref _samples) * 1000 / SampleRate);

    private static AudioEncodingProperties Pcm16() =>
        AudioEncodingProperties.CreatePcm(SampleRate, Channels, BitsPerSample);

    public async Task<bool> StartAsync()
    {
        if (_active) return true;
        AudioGraph? graph = null;
        try
        {
            var encoding = Pcm16();
            var settings = new AudioGraphSettings(AudioRenderCategory.Speech)
            {
                EncodingProperties = encoding,
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,
            };

            var created = await AudioGraph.CreateAsync(settings);
            if (created.Status != AudioGraphCreationStatus.Success || created.Graph == null) return false;
            graph = created.Graph;

            var device = await graph.CreateDeviceInputNodeAsync(MediaCategory.Speech);
            if (device.Status != AudioDeviceNodeCreationStatus.Success || device.DeviceInputNode == null)
            {
                try { graph.Dispose(); } catch { }
                return false;
            }

            var output = graph.CreateFrameOutputNode(encoding);
            device.DeviceInputNode.AddOutgoingConnection(output);
            graph.QuantumStarted += OnQuantumStarted;
            _graph = graph;
            _output = output;
            _active = true;
            graph.Start();
            return true;
        }
        catch (Exception ex)
        {
            StartupLog.Write("voice capture start", ex);
            try { graph?.Dispose(); } catch { }
            return false;
        }
    }

    private unsafe void OnQuantumStarted(AudioGraph sender, object args)
    {
        if (!_active) return;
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

            var bytes = new byte[byteCount];
            for (var i = 0; i < byteCount; i++) bytes[i] = data[i];

            var sampleCount = byteCount / 2;
            var samples = new short[sampleCount];
            for (var i = 0; i < sampleCount; i++)
            {
                samples[i] = (short)(bytes[i * 2] | (bytes[i * 2 + 1] << 8));
            }
            var level = AudioLevel.Level(samples);

            lock (_lock)
            {
                if (!_active) return;
                _pcm.Write(bytes, 0, bytes.Length);
                _samples += sampleCount;
                if (level > _peak) _peak = level;
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write("voice capture frame", ex);
        }
    }

    /// <summary>Stops capture and returns a ready-to-send WAV (empty when nothing was recorded).</summary>
    public byte[] StopAndGetWav()
    {
        _active = false;
        StopGraph();

        byte[] pcm;
        lock (_lock)
        {
            pcm = _pcm.ToArray();
        }
        return pcm.Length > 0 ? VoiceWav.FromPcm16(pcm, SampleRate, Channels) : Array.Empty<byte>();
    }

    private void StopGraph()
    {
        var graph = _graph;
        _graph = null;
        _output = null;
        if (graph == null) return;
        try { graph.QuantumStarted -= OnQuantumStarted; } catch { }
        try { graph.Stop(); } catch { }
        try { graph.Dispose(); } catch { }
    }

    public void Dispose()
    {
        _active = false;
        StopGraph();
    }
}
