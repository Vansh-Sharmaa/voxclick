using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using global::Windows.Media.Playback;
using global::Windows.Media.SpeechSynthesis;

namespace VoxClick.Windows;

/// <summary>
/// Spoken replies on this PC: every say line is spoken as it arrives, in order.
/// The agent's own voice (the engine's audio.out) is separate and plays through
/// <see cref="VoicePlayer"/>.
/// </summary>
public sealed class SystemSpeech : IDisposable
{
    private readonly SpeechSynthesizer _synth = new();
    private readonly MediaPlayer _player = new() { AudioCategory = MediaPlayerAudioCategory.Speech };
    private readonly Queue<string> _lines = new();
    private readonly object _lock = new();
    private TaskCompletionSource<bool>? _ended;
    private bool _draining;
    private bool _disposed;

    public SystemSpeech()
    {
        _player.MediaEnded += (_, _) => _ended?.TrySetResult(true);
    }

    /// <summary>The installed voice to speak with; null is the system default.</summary>
    public VoiceInformation? Voice { get; set; }

    /// <summary>0...1, 0.5 is normal speed.</summary>
    public double Rate { get; set; } = 0.5;

    /// <summary>True while a spoken reply is queued or playing.</summary>
    public bool IsSpeaking
    {
        get
        {
            lock (_lock)
            {
                return _draining;
            }
        }
    }

    public void Speak(string text)
    {
        var line = text?.Trim();
        if (string.IsNullOrEmpty(line) || _disposed)
        {
            return;
        }

        lock (_lock)
        {
            _lines.Enqueue(line);
            if (_draining)
            {
                return;
            }

            _draining = true;
        }

        _ = DrainAsync();
    }

    /// <summary>Silences the current line and drops everything queued.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _lines.Clear();
        }

        _player.Pause();
        _ended?.TrySetResult(true);
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            string line;
            lock (_lock)
            {
                if (_lines.Count == 0)
                {
                    _draining = false;
                    return;
                }

                line = _lines.Dequeue();
            }

            try
            {
                if (Voice != null)
                {
                    _synth.Voice = Voice;
                }

                // 0.5 -> 1x; 0 -> 0.5x; 1 -> 2x, the same curve the Mac app uses.
                _synth.Options.SpeakingRate = Math.Pow(2, (Math.Clamp(Rate, 0, 1) - 0.5) * 2);

                using var stream = await _synth.SynthesizeTextToStreamAsync(line);
                var ended = new TaskCompletionSource<bool>();
                _ended = ended;
                _player.SetStreamSource(stream);
                _player.Play();
                await ended.Task;
            }
            catch
            {
                // A voice that cannot speak is reported by the settings test reply;
                // here the line is simply dropped rather than retried forever.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _player.Dispose();
        _synth.Dispose();
    }
}
