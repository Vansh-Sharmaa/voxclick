using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinRT;
using global::Windows.Devices.Enumeration;
using global::Windows.Media;
using global::Windows.Media.Audio;
using global::Windows.Media.Capture;
using global::Windows.Media.Devices;
using global::Windows.Media.MediaProperties;
using global::Windows.Media.Render;

namespace VoxClick.Windows;

public sealed class MicDeviceInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsDefault { get; init; }
}

/// <summary>
/// Device-aware real-time microphone capture for Gemini Live streaming STT.
///
/// Opens an <see cref="AudioGraph"/> on a specific capture device (preferred,
/// Windows default, or any working input), reads the graph's *actual* frame
/// format — Windows typically gives 48 kHz / 8 channels / 32-bit float — and
/// converts it to 16 kHz mono PCM16 in ~80 ms chunks. Reading those frames as
/// PCM16 mono produces garbage audio (loud static with no recognizable words),
/// so the format conversion here is essential.
/// </summary>
public sealed class StreamingMicCapture : IDisposable
{
    public const int SampleRate = 16000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int ChunkBytes = SampleRate * 2 * 80 / 1000;

    private readonly object _lock = new();
    private readonly MemoryStream _pending = new();
    private AudioGraph? _graph;
    private AudioFrameOutputNode? _output;
    private volatile bool _active;
    private double _level;
    private volatile bool _heardSignal;
    private double _peakLevel;
    private volatile bool _conversionFailed;

    // Source format, read from the graph at open time.
    private int _sourceRate = 48000;
    private int _sourceChannels = 1;
    private int _sourceBits = 16;
    private bool _sourceFloat;
    private double _downsamplePhase;
    private double _downsampleSum;
    private int _downsampleCount;

    // Wall-clock sync for AudioGraph clock drift.
    private long _startTick;
    private double _smoothRate = -1;
    private double _keepPhase;
    private short _lastKeptSample;

    private long _graphMicros;

    public string DeviceName { get; private set; } = "";
    public string DeviceId { get; private set; } = "";
    public bool IsActive => _active;
    public double Level => _level;
    public bool HeardSignal => _heardSignal;
    public double PeakLevel => _peakLevel;
    public bool ConversionFailed => _conversionFailed;
    public double ClockRate => _smoothRate < 0 ? 1 : _smoothRate;
    public long GraphMicros => _graphMicros;
    public string SourceFormat => $"{_sourceRate}Hz/{_sourceChannels}ch/{_sourceBits}bit{(_sourceFloat ? " float" : " pcm")}";

    public event Action<byte[]>? ChunkReady;

    private static string PreferenceFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxClick", "mic-device.txt");

    public static async Task<List<MicDeviceInfo>> ListDevicesAsync()
    {
        var list = new List<MicDeviceInfo>();
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture);
            var defaultId = DefaultCaptureEndpointId();
            foreach (var d in devices)
            {
                if (d == null || string.IsNullOrEmpty(d.Id)) continue;
                var isDefault = !string.IsNullOrEmpty(defaultId) &&
                                d.Id.IndexOf(defaultId!, StringComparison.OrdinalIgnoreCase) >= 0;
                list.Add(new MicDeviceInfo { Id = d.Id, Name = d.Name ?? "Microphone", IsDefault = isDefault });
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write("mic list", ex);
        }
        return list;
    }

    private static string? DefaultCaptureEndpointId()
    {
        try { return MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Default); }
        catch { return null; }
    }

    public static string ReadPreference()
    {
        var env = Environment.GetEnvironmentVariable("VOXCLICK_MIC");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        try
        {
            if (File.Exists(PreferenceFile))
            {
                var text = File.ReadAllText(PreferenceFile).Trim();
                if (text.Length > 0) return text;
            }
        }
        catch { }
        return "";
    }

    public static void WritePreference(string value)
    {
        try
        {
            var dir = Path.GetDirectoryName(PreferenceFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(PreferenceFile, (value ?? "").Trim());
        }
        catch (Exception ex)
        {
            StartupLog.Write("mic pref", ex);
        }
    }

    private static bool IsLoopbackLike(string name) =>
        name.IndexOf("stereo mix", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("what u hear", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("wave out mix", StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool IsHeadsetMic(string name) =>
        name.IndexOf("headset", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("earpod", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("airpod", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("headphone", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Opens the first working input device. Preference → headset → default → all.</summary>
    public async Task<bool> StartAsync(string? preferred = null)
    {
        if (_active) return true;
        var pref = string.IsNullOrWhiteSpace(preferred) ? ReadPreference() : preferred!.Trim();

        List<MicDeviceInfo> devices;
        try { devices = await ListDevicesAsync(); }
        catch { devices = new List<MicDeviceInfo>(); }

        var candidates = new List<(DeviceInformation? Device, string Name, string Id)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(DeviceInformation? dev, string name, string id)
        {
            var key = string.IsNullOrEmpty(id) ? "<default>" : id;
            if (used.Add(key)) candidates.Add((dev, name, id));
        }

        if (pref.Length > 0)
        {
            var match = devices.FirstOrDefault(d => string.Equals(d.Id, pref, StringComparison.OrdinalIgnoreCase)) ??
                        devices.FirstOrDefault(d => d.Name.IndexOf(pref, StringComparison.OrdinalIgnoreCase) >= 0);
            if (match != null) Add(await FindDeviceAsync(match.Id), match.Name, match.Id);
            else StartupLog.Note("mic", $"preferred device '{pref}' not found; using default");
        }

        var defaultDev = devices.FirstOrDefault(d => d.IsDefault);
        var headset = devices.FirstOrDefault(d => !IsLoopbackLike(d.Name) && IsHeadsetMic(d.Name));
        if (pref.Length == 0 && headset != null && !IsHeadsetMic(defaultDev?.Name ?? ""))
        {
            Add(await FindDeviceAsync(headset.Id), headset.Name, headset.Id);
        }
        if (defaultDev != null && !IsLoopbackLike(defaultDev.Name))
        {
            Add(await FindDeviceAsync(defaultDev.Id), defaultDev.Name, defaultDev.Id);
        }
        Add(null, "System default", "");
        foreach (var d in devices.Where(d => !IsLoopbackLike(d.Name)).Concat(devices.Where(d => IsLoopbackLike(d.Name))))
        {
            Add(await FindDeviceAsync(d.Id), d.Name, d.Id);
        }

        foreach (var candidate in candidates)
        {
            if (await TryOpenAsync(candidate.Device, candidate.Name, candidate.Id))
            {
                StartupLog.Note("mic", $"capture started device='{DeviceName}' format={SourceFormat} chunks={ChunkBytes}b");
                return true;
            }
        }
        StartupLog.Note("mic", "capture failed on every input device");
        return false;
    }

    private static async Task<DeviceInformation?> FindDeviceAsync(string id)
    {
        try { return await DeviceInformation.CreateFromIdAsync(id); }
        catch { return null; }
    }

    private async Task<bool> TryOpenAsync(DeviceInformation? device, string name, string id)
    {
        AudioGraph? graph = null;
        try
        {
            // Do NOT force a 16 kHz PCM encoding: AudioGraph then hands us
            // frames in a format that does not match what we asked for. Use
            // the graph's native format and convert explicitly below.
            var settings = new AudioGraphSettings(AudioRenderCategory.Speech)
            {
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,
            };
            var created = await AudioGraph.CreateAsync(settings);
            if (created.Status != AudioGraphCreationStatus.Success || created.Graph == null) return false;
            graph = created.Graph;

            var format = graph.EncodingProperties;
            CreateAudioDeviceInputNodeResult result = device != null
                ? await graph.CreateDeviceInputNodeAsync(MediaCategory.Speech, format, device)
                : await graph.CreateDeviceInputNodeAsync(MediaCategory.Speech, format);
            if (result.Status != AudioDeviceNodeCreationStatus.Success || result.DeviceInputNode == null)
            {
                StartupLog.Note("mic", $"open failed device='{name}' status={result.Status}");
                try { graph.Dispose(); } catch { }
                return false;
            }

            var output = graph.CreateFrameOutputNode(format);
            result.DeviceInputNode.AddOutgoingConnection(output);
            graph.QuantumStarted += OnQuantumStarted;
            graph.UnrecoverableErrorOccurred += OnUnrecoverableErrorOccurred;

            _sourceRate = (int)format.SampleRate;
            _sourceChannels = (int)format.ChannelCount;
            _sourceBits = (int)format.BitsPerSample;
            _sourceFloat = string.Equals(format.Subtype, "Float", StringComparison.OrdinalIgnoreCase);
            if (_sourceRate <= 0) _sourceRate = 48000;
            if (_sourceChannels <= 0) _sourceChannels = 1;
            if (_sourceBits <= 0) _sourceBits = 32;

            lock (_lock)
            {
                _pending.SetLength(0);
                _downsamplePhase = 0;
                _downsampleSum = 0;
                _downsampleCount = 0;
            }
            _startTick = Environment.TickCount64;
            _smoothRate = -1;
            _keepPhase = 0;
            _graphMicros = 0;
            _heardSignal = false;
            _peakLevel = 0;
            _conversionFailed = false;
            _graph = graph;
            _output = output;
            DeviceName = name;
            DeviceId = id;
            _active = true;
            graph.Start();
            return true;
        }
        catch (Exception ex)
        {
            StartupLog.Write($"mic open '{name}'", ex);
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
            var bytesPerSample = _sourceBits / 8;
            var frameSize = bytesPerSample * _sourceChannels;
            if (byteCount < frameSize || bytesPerSample <= 0) return;
            var frameCount = byteCount / frameSize;

            _graphMicros += (long)((frame.Duration?.TotalSeconds ?? frameCount / (double)_sourceRate) * 1_000_000);

            // Graph clock vs wall clock (some AudioGraph sessions run ~2x).
            var wallSeconds = Math.Max(1, Environment.TickCount64 - _startTick) / 1000.0;
            var keepFraction = 1.0;
            if (wallSeconds > 0.2)
            {
                var rate = (_graphMicros / 1_000_000.0) / wallSeconds;
                if (rate > 0.4 && rate < 4.0)
                {
                    _smoothRate = _smoothRate < 0 ? rate : _smoothRate * 0.9 + rate * 0.1;
                }
            }
            if (_smoothRate > 0) keepFraction = 1.0 / Math.Max(0.25, Math.Min(4.0, _smoothRate));

            // Convert native frames to 16 kHz mono PCM16.
            var converted = new List<byte>((frameCount / 3 + 2) * 2);
            var channels = Math.Max(1, _sourceChannels);
            for (var f = 0; f < frameCount; f++)
            {
                float value = 0;
                var frameOffset = f * frameSize;
                for (var ch = 0; ch < channels; ch++)
                {
                    var offset = frameOffset + ch * bytesPerSample;
                    if (_sourceFloat && bytesPerSample == 4)
                    {
                        value += *(float*)(data + offset);
                    }
                    else if (bytesPerSample == 2)
                    {
                        value += *(short*)(data + offset) / 32768.0f;
                    }
                    else if (bytesPerSample == 4)
                    {
                        value += *(int*)(data + offset) / 2147483648.0f;
                    }
                    else
                    {
                        value += data[offset] / 128.0f - 1.0f;
                    }
                }
                if (channels > 1) value /= channels;

                // Averaging decimation: 48 kHz -> 16 kHz uses 3-sample groups.
                _downsampleSum += value;
                _downsampleCount++;
                _downsamplePhase += SampleRate / (double)_sourceRate;
                if (_downsamplePhase >= 1.0)
                {
                    _downsamplePhase -= 1.0;
                    var mono = Math.Max(-1.0, Math.Min(1.0, _downsampleSum / Math.Max(1, _downsampleCount)));
                    _downsampleSum = 0;
                    _downsampleCount = 0;

                    _keepPhase += keepFraction;
                    var copies = 0;
                    while (_keepPhase >= 1.0 && copies < 4)
                    {
                        var pcm = (short)Math.Round(mono * 32767.0);
                        converted.Add((byte)(pcm & 0xff));
                        converted.Add((byte)((pcm >> 8) & 0xff));
                        _lastKeptSample = pcm;
                        _keepPhase -= 1.0;
                        copies++;
                    }
                }
            }
            if (converted.Count == 0 && frameCount > 0)
            {
                converted.Add((byte)(_lastKeptSample & 0xff));
                converted.Add((byte)((_lastKeptSample >> 8) & 0xff));
            }

            var bytes = converted.ToArray();
            List<byte[]>? emit = null;
            double level;
            lock (_lock)
            {
                if (!_active) return;
                _pending.Write(bytes, 0, bytes.Length);
                if (_pending.Length >= ChunkBytes)
                {
                    emit = new List<byte[]>();
                    var all = _pending.ToArray();
                    var offset = 0;
                    while (all.Length - offset >= ChunkBytes)
                    {
                        var chunk = new byte[ChunkBytes];
                        Buffer.BlockCopy(all, offset, chunk, 0, ChunkBytes);
                        emit.Add(chunk);
                        offset += ChunkBytes;
                    }
                    _pending.SetLength(0);
                    if (offset < all.Length) _pending.Write(all, offset, all.Length - offset);
                }
                level = ComputeLevel(bytes);
            }

            _level = _level * 0.6 + level * 0.4;
            if (level > _peakLevel) _peakLevel = level;
            if (level > 0.015 && !_heardSignal)
            {
                _heardSignal = true;
                StartupLog.Note("mic", $"signal detected device='{DeviceName}' level={level:F3}");
            }
            if (emit != null)
            {
                var handler = ChunkReady;
                if (handler != null)
                {
                    foreach (var chunk in emit)
                    {
                        try { handler(chunk); } catch { }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _conversionFailed = true;
            StartupLog.Write("mic frame", ex);
        }
    }

    private void OnUnrecoverableErrorOccurred(AudioGraph sender, AudioGraphUnrecoverableErrorOccurredEventArgs args)
    {
        _active = false;
        StartupLog.Note("mic", $"graph error device='{DeviceName}' error={args.Error}");
    }

    private static double ComputeLevel(byte[] pcm16)
    {
        var sum = 0.0;
        var count = 0;
        for (var i = 0; i + 1 < pcm16.Length; i += 2)
        {
            var f = BitConverter.ToInt16(pcm16, i) / 32768.0;
            sum += f * f;
            count++;
        }
        if (count == 0) return 0;
        var rms = Math.Sqrt(sum / count);
        if (rms <= 0) return 0;
        var db = 20 * Math.Log10(rms);
        return Math.Min(1, Math.Max(0, (db + 50) / 50));
    }

    public void Stop()
    {
        _active = false;
        var graph = _graph;
        _graph = null;
        _output = null;
        if (graph == null) return;
        try { graph.QuantumStarted -= OnQuantumStarted; } catch { }
        try { graph.UnrecoverableErrorOccurred -= OnUnrecoverableErrorOccurred; } catch { }
        try { graph.Stop(); } catch { }
        try { graph.Dispose(); } catch { }
    }

    public void Dispose() => Stop();
}
