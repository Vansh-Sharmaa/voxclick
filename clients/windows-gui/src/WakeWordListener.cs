using System;
using System.Linq;
using System.Speech.Recognition;
using System.Threading;

namespace VoxClick.Windows;

/// <summary>
/// Always-on, in-process wake-word listener ("hi Vox", "hey Vox", "hi boxy",
/// "hey VoxClick", ...). It uses the built-in Windows speech recognizer
/// directly instead of spawning a PowerShell process every few seconds, so it
/// listens continuously with no blind gaps and no per-check startup latency.
/// <see cref="Pause"/> releases the microphone while VoxClick records a
/// command; <see cref="Resume"/> starts listening again afterwards.
/// </summary>
public sealed class WakeWordListener : IDisposable
{
    public static readonly string[] DefaultPhrases =
    {
        "hi vox", "hey vox",
        "hi box", "hey box",
        "hi boxy", "hey boxy",
        "hi voxclick", "hey voxclick",
        "hi vox click", "hey vox click",
        "hi box click", "hey box click",
        "voxclick", "vox click",
        "okay vox", "okay box",
        "hey jarvis", "hi jarvis",
    };

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _cancelDone = new(false);
    private SpeechRecognitionEngine? _engine;
    private Thread? _thread;
    private volatile bool _paused;
    private volatile bool _disposed;
    private volatile bool _listening;
    private long _resumeAtTick;
    private DateTime _lastWakeUtc = DateTime.MinValue;
    private long _lastInitLogTick;

    /// <summary>Raised on a background thread with the recognized wake phrase.</summary>
    public event Action<string>? WakeDetected;

    public double ConfidenceThreshold { get; set; } = 0.72;
    public int MinGapMs { get; set; } = 1200;

    /// <summary>Spoken wake phrases grammar; null or empty uses <see cref="DefaultPhrases"/>.</summary>
    public string[]? Phrases { get; set; }

    public static string[] ParsePhrases(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var parts = text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries);
        return NormalizePhrases(parts);
    }

    public static string[] NormalizePhrases(System.Collections.Generic.IEnumerable<string>? phrases)
    {
        var clean = new System.Collections.Generic.List<string>();
        if (phrases != null)
        {
            foreach (var raw in phrases)
            {
                if (raw == null) continue;
                var phrase = string.Join(" ", raw.Trim().ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
                if (phrase.Length < 2 || phrase.Length > 48) continue;
                if (!clean.Contains(phrase)) clean.Add(phrase);
                if (clean.Count >= 24) break;
            }
        }
        return clean.ToArray();
    }

    public bool IsListening => _listening;
    public bool IsPaused => _paused;
    public bool IsAvailable => _engine != null;

    public void Start()
    {
        if (_thread != null || _disposed) return;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "VoxClickWakeWord",
        };
        _thread.Start();
    }

    private void ThreadMain()
    {
        while (!_disposed)
        {
            try
            {
                if (_paused)
                {
                    Thread.Sleep(40);
                    continue;
                }

                if (_engine == null && !TryCreateEngine())
                {
                    Thread.Sleep(2000);
                    continue;
                }

                if (!_listening)
                {
                    if (Environment.TickCount64 < _resumeAtTick)
                    {
                        Thread.Sleep(30);
                        continue;
                    }

                    if (StartListening())
                    {
                        Thread.Sleep(60);
                    }
                    else
                    {
                        Thread.Sleep(400);
                    }
                    continue;
                }

                Thread.Sleep(50);
            }
            catch (Exception ex)
            {
                StartupLog.Write("wake word", ex);
                Thread.Sleep(1500);
            }
        }
    }

    private bool TryCreateEngine()
    {
        try
        {
            var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
            if (recognizers == null || recognizers.Count == 0)
            {
                StartupLog.Write("wake word", new InvalidOperationException("No speech recognizers installed"));
                return false;
            }

            var info = recognizers.FirstOrDefault(r =>
                           r.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase))
                       ?? recognizers[0];

            var engine = new SpeechRecognitionEngine(info);
            var configured = NormalizePhrases(Phrases);
            var phrases = configured.Length > 0 ? configured : DefaultPhrases;
            var choices = new Choices();
            foreach (var phrase in phrases) choices.Add(phrase);
            engine.LoadGrammar(new Grammar(new GrammarBuilder(choices)) { Name = "VoxClickWake" });
            engine.SpeechRecognized += OnSpeechRecognized;
            engine.RecognizeCompleted += OnRecognizeCompleted;

            _engine = engine;
            return true;
        }
        catch (Exception ex)
        {
            StartupLog.Write("wake word init", ex);
            _engine = null;
            return false;
        }
    }

    private bool StartListening()
    {
        lock (_gate)
        {
            var engine = _engine;
            if (engine == null || _paused || _disposed) return false;
            try
            {
                engine.SetInputToDefaultAudioDevice();
                engine.RecognizeAsync(RecognizeMode.Multiple);
                if (_paused || _disposed)
                {
                    try { engine.RecognizeAsyncCancel(); } catch { }
                    _listening = false;
                    return false;
                }
                _listening = true;
                return true;
            }
            catch (Exception ex)
            {
                StartupLog.Write("wake word listen", ex);
                _listening = false;
                return false;
            }
        }
    }

    private void OnSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (_paused || _disposed) return;
        var result = e.Result;
        if (result == null) return;
        if (result.Confidence < ConfidenceThreshold) return;

        var now = DateTime.UtcNow;
        if ((now - _lastWakeUtc).TotalMilliseconds < MinGapMs) return;
        _lastWakeUtc = now;

        try { WakeDetected?.Invoke(result.Text ?? string.Empty); } catch { }
    }

    private void OnRecognizeCompleted(object? sender, RecognizeCompletedEventArgs e)
    {
        _listening = false;
        try { _cancelDone.Set(); } catch { }
        if (e.Error != null && !_disposed && !_paused)
        {
            StartupLog.Write("wake word recognize", e.Error);
        }
    }

    /// <summary>Stops listening and releases the microphone for command capture.</summary>
    public void Pause(int waitMs = 250)
    {
        if (_disposed) return;
        bool wasListening;
        SpeechRecognitionEngine? engine;
        lock (_gate)
        {
            if (_disposed) return;
            wasListening = _listening;
            _cancelDone.Reset();
            _paused = true;
            _listening = false;
            engine = _engine;
            if (engine == null) return;
            try { engine.RecognizeAsyncCancel(); }
            catch { _cancelDone.Set(); return; }
        }
        if (wasListening && waitMs > 0)
        {
            try { _cancelDone.Wait(waitMs); } catch { }
        }
    }

    /// <summary>Resumes wake-word listening after the command capture ends.</summary>
    public void Resume()
    {
        if (_disposed) return;
        _resumeAtTick = Environment.TickCount64 + 120;
        _paused = false;
    }

    public void Dispose()
    {
        SpeechRecognitionEngine? engine;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _paused = true;
            _listening = false;
            engine = _engine;
            _engine = null;
        }
        if (engine != null)
        {
            try { engine.SpeechRecognized -= OnSpeechRecognized; } catch { }
            try { engine.RecognizeCompleted -= OnRecognizeCompleted; } catch { }
            try { engine.RecognizeAsyncCancel(); } catch { }
            try { engine.Dispose(); } catch { }
        }
        try { _cancelDone.Dispose(); } catch { }
    }
}
