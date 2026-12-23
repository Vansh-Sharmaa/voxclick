using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Live push-to-talk voice session. Microphone audio is captured with
/// <see cref="StreamingMicCapture"/> (device-aware AudioGraph PCM, so the
/// Windows default input and plugged-in headsets both work) and streamed to
/// <see cref="GeminiLiveTranscriber"/> (Gemini Live transcribe model), which
/// returns a growing transcript snapshot about twice a second while the user
/// is still talking.
///
/// Each snapshot is treated like a hypothesis: closed clauses
/// ("open notepad and …") and complete app opens whose target already resolves
/// to an indexed app fire immediately, in spoken order, without waiting for
/// the end of the sentence. The final transcript fires whatever is left.
/// </summary>
public sealed class StreamingVoiceSession : IDisposable
{
    private const int StableHypothesisHits = 2;

    /// <summary>App match score that fires an "open &lt;app&gt;" on the very first snapshot.</summary>
    private const int InstantAppMatchScore = 95;

    /// <summary>
    /// Trailing silence after confirmed speech that ends the voice turn
    /// automatically. Short enough to feel instant, long enough to ride over
    /// a natural mid-sentence pause; the stream flush still emits final words.
    /// </summary>
    public const int SilenceAutoStopMs = 450;

    /// <summary>Idle time with no speech at all before the session gives up.</summary>
    public const int NoSpeechAutoStopMs = 5000;

    private readonly Func<string, bool>? _hasPersonalCommand;
    private readonly IReadOnlyList<string>? _personalPhrases;
    private readonly LatencyTrace? _trace;
    private readonly bool _useWarmMic;
    private readonly bool _usePreRoll;
    private readonly bool _allowGeminiLive;
    private volatile string _lastPartial = "";
    private readonly object _gate = new();
    private readonly string _utteranceId = Guid.NewGuid().ToString("N");
    private readonly List<string> _executed = new();
    private readonly List<byte[]> _preReady = new();
    private readonly Channel<byte[]> _audio = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(60)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

    private StreamingMicCapture? _mic;
    private GeminiLiveTranscriber? _live;
    private Task? _sendPump;
    private volatile bool _stopped;
    private volatile bool _disposed;
    private volatile bool _started;
    private volatile bool _completed;
    private volatile bool _heardSpeech;
    private volatile bool _vadDetected;
    private volatile bool _warmSubscribed;
    private volatile bool _usingWarmMic;
    private volatile bool _recovering;
    private int _recoveryGuard;
    private IDisposable? _warmSubscription;
    private volatile bool _liveStarted;
    private volatile bool _firstChunkMarked;
    private volatile bool _firstHypMarked;
    private volatile bool _finalMarked;
    private VoiceActivityDetector? _vad;
    private string _apiKey = "";
    private bool _liveReady;
    private long _lastSpeechTick;
    private string _pendingChunk = "";
    private int _pendingHits;
    private string _lastSpeculative = "";
    private int _signalRevision;
    private string _lastLoggedHyp = "";
    private int _chunksSent;
    private long _sentBytes;
    private double _maxLevel;
    private bool _micSignal;

    /// <summary>Raised on a transcriber thread with the growing transcript.</summary>
    public event Action<string>? PartialTranscript;

    /// <summary>Raised on a transcriber thread for each command segment, in spoken order.</summary>
    public event Action<string>? CommandReady;

    /// <summary>
    /// Structured signals for the scheduler/planner: concrete commands,
    /// growing non-local remainders (speculative), and the final model task.
    /// </summary>
    public event Action<VoicePlanSignal>? PlanSignal;

    /// <summary>Raised when the streaming session ends on its own (network error / close).</summary>
    public event Action? Completed;

    public bool IsRunning =>
        _live != null && _live.IsOpen && !_stopped && !_completed &&
        (_mic != null || _warmSubscribed || _recovering);

    /// <summary>Why the session ended on its own ("server-closed", "error", "mic-lost"), or empty.</summary>
    public string EndedReason { get; private set; } = "";

    /// <summary>True once any speech text has been seen in this session.</summary>
    public bool HeardSpeech => _heardSpeech;

    /// <summary>True once the voice-activity detector confirmed speech.</summary>
    public bool VoiceDetected => _vadDetected;

    /// <summary>Speech detected either as text or by the audio-level VAD.</summary>
    public bool HasSpeech => _heardSpeech || _vadDetected;

    /// <summary>Capture device that was opened for this session (e.g. "Headset (EarPods)").</summary>
    public string DeviceName { get; private set; } = "";

    /// <summary>Current input level 0..1 for UI metering.</summary>
    public double Level => _usingWarmMic ? WarmMic.Level : (_mic?.Level ?? 0);

    /// <summary>True when the microphone saw audible input in this session.</summary>
    public bool MicHeardSignal => _micSignal;

    /// <summary>Highest mic level observed in this session.</summary>
    public double MicPeakLevel => _maxLevel;

    /// <summary>How much real-time audio was sent to the transcriber.</summary>
    public double AudioSecondsSent => _sentBytes / (double)(StreamingMicCapture.SampleRate * 2);

    /// <summary>
    /// Milliseconds since the last speech activity, or since listening started
    /// when nothing has been heard yet. Drives the automatic end-of-turn.
    /// </summary>
    public int MsSinceSpeech => (int)Math.Max(0, Environment.TickCount64 - Interlocked.Read(ref _lastSpeechTick));

    /// <summary>
    /// Adaptive trailing-silence threshold from the current partial and the
    /// detected room noise floor (see <see cref="EndpointPolicy"/>).
    /// </summary>
    public int EndpointSilenceMs => EndpointPolicy.SilenceMs(_lastPartial, _vad?.NoiseFloor ?? 0);

    private void MarkSpeechActivity()
    {
        _heardSpeech = true;
        Interlocked.Exchange(ref _lastSpeechTick, Environment.TickCount64);
    }

    public StreamingVoiceSession(
        Func<string, bool>? hasPersonalCommand = null,
        IReadOnlyList<string>? personalPhrases = null,
        LatencyTrace? trace = null,
        bool useWarmMic = true,
        bool usePreRoll = true,
        bool allowGeminiLive = true)
    {
        _hasPersonalCommand = hasPersonalCommand;
        _personalPhrases = personalPhrases;
        _trace = trace;
        _useWarmMic = useWarmMic;
        _usePreRoll = usePreRoll;
        _allowGeminiLive = allowGeminiLive;
    }

    private RouteDecision Route(string text) =>
        CommandRouter.Route(text, hasGeminiKey: true, _hasPersonalCommand);

    /// <summary>Opens the microphone and starts live transcription.</summary>
    public async Task<bool> StartAsync()
    {
        if (_disposed) return false;
        try
        {
            // Gemini Live transcription is only for a Gemini endpoint. For
            // 9Router/any OpenAI-compatible model, decline so the caller runs
            // local STT + the configured vision loop (no Gemini quota).
            if (!_allowGeminiLive)
            {
                StartupLog.Note("stream voice", "active endpoint is not Gemini; using local STT");
                return false;
            }
            var apiKey = CredentialManager.Read("GEMINI_API_KEY")
                         ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                StartupLog.Note("stream voice", "no GEMINI_API_KEY for live transcription");
                return false;
            }
            _apiKey = apiKey!.Trim();

            _vad = new VoiceActivityDetector
            {
                SilenceStopMs = SilenceAutoStopMs,
                StartTimeoutMs = NoSpeechAutoStopMs,
                MaxDurationMs = 60000,
                MinSpeechMs = 120,
            };
            Interlocked.Exchange(ref _lastSpeechTick, Environment.TickCount64);
            _lastPartial = "";

            if (_useWarmMic && await WarmMic.EnsureStartedAsync())
            {
                _usingWarmMic = true;
                DeviceName = WarmMic.DeviceName;
                _trace?.Mark("mic");
                _warmSubscribed = true;
                _warmSubscription = WarmMic.Subscribe(OnMicChunk, replay: _usePreRoll);
                WarmMic.CaptureLost += OnWarmCaptureLost;
            }
            else
            {
                var mic = await StartFreshMicAsync(null, OnMicChunk).ConfigureAwait(false);
                if (mic == null) return false;
                _mic = mic;
                DeviceName = mic.DeviceName;
                _trace?.Mark("mic");
            }

            var live = await WarmLiveRecognizer.TakeAsync(_apiKey);
            if (live == null)
            {
                StartupLog.Note("stream voice", "live transcription unavailable");
                Cleanup();
                return false;
            }
            live.Interim += OnInterim;
            live.Final += OnFinal;
            live.Closed += OnLiveClosed;
            _live = live;
            _liveStarted = true;
            _trace?.Mark("recog");

            lock (_gate)
            {
                _liveReady = true;
                foreach (var chunk in _preReady) _audio.Writer.TryWrite(chunk);
                _preReady.Clear();
            }
            _sendPump = Task.Run(PumpAudioAsync);
            _started = true;

            StartupLog.Note("stream voice",
                $"started device='{DeviceName}' model={GeminiLiveTranscriber.DefaultModel}");
            return true;
        }
        catch (Exception ex)
        {
            StartupLog.Write("stream voice start", ex);
            Cleanup();
            return false;
        }
    }

    private static async Task<StreamingMicCapture?> StartFreshMicAsync(string? preferred, Action<byte[]> handler)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var mic = new StreamingMicCapture();
            mic.ChunkReady += handler;
            var ok = false;
            try { ok = await mic.StartAsync(attempt == 0 ? preferred : null).ConfigureAwait(false); }
            catch { ok = false; }
            if (ok) return mic;
            try { mic.ChunkReady -= handler; } catch { }
            try { mic.Dispose(); } catch { }
            if (attempt == 0) await Task.Delay(50).ConfigureAwait(false);
        }
        return null;
    }

    private void DetachWarmSubscription()
    {
        WarmMic.CaptureLost -= OnWarmCaptureLost;
        if (!_warmSubscribed && _warmSubscription == null) return;
        _warmSubscribed = false;
        var subscription = Interlocked.Exchange(ref _warmSubscription, null);
        if (subscription != null)
        {
            try { subscription.Dispose(); } catch { }
        }
        else
        {
            try { WarmMic.Unsubscribe(OnMicChunk); } catch { }
        }
    }

    private void OnWarmCaptureLost()
    {
        if (!MicRecoveryPolicy.ShouldRecover(_stopped, _disposed, _completed, _usingWarmMic)) return;
        if (Interlocked.Exchange(ref _recoveryGuard, 1) != 0) return;
        _recovering = true;
        _ = Task.Run(RecoverMicAsync);
    }

    private async Task RecoverMicAsync()
    {
        try
        {
            DetachWarmSubscription();
            if (_stopped || _disposed || _completed) return;
            _trace?.Mark("mic-recover");
            StartupLog.Note("stream voice", "shared microphone lost; switching to fresh capture");
            var mic = await StartFreshMicAsync(DeviceName, OnMicChunk).ConfigureAwait(false);
            var action = MicRecoveryPolicy.DecideAfterCapture(_stopped, _disposed, _completed, mic != null);
            if (action == MicRecoveryAction.Ignore)
            {
                if (mic != null) DisposeFreshMic(mic);
                return;
            }
            if (action == MicRecoveryAction.EndMicLost)
            {
                EndedReason = MicRecoveryPolicy.LostReason;
                _completed = true;
                StartupLog.Note("stream voice", "microphone lost; recovery failed");
                try { Completed?.Invoke(); } catch { }
                return;
            }
            _mic = mic!;
            _usingWarmMic = false;
            DeviceName = mic!.DeviceName;
            StartupLog.Note("stream voice", $"recovered microphone device='{DeviceName}'");
        }
        catch (Exception ex)
        {
            StartupLog.Write("stream voice recover", ex);
            var reason = MicRecoveryPolicy.FailureReason(_stopped, _disposed, _completed);
            if (reason.Length > 0)
            {
                EndedReason = reason;
                _completed = true;
                try { Completed?.Invoke(); } catch { }
            }
        }
        finally
        {
            _recovering = false;
            Interlocked.Exchange(ref _recoveryGuard, 0);
        }
    }

    private void DisposeFreshMic(StreamingMicCapture mic)
    {
        try { mic.ChunkReady -= OnMicChunk; } catch { }
        try { mic.Stop(); } catch { }
        try { mic.Dispose(); } catch { }
    }

    private void Cleanup()
    {
        DetachWarmSubscription();
        var mic = _mic;
        _mic = null;
        if (mic != null)
        {
            try { mic.ChunkReady -= OnMicChunk; } catch { }
            try { mic.Stop(); } catch { }
            try { mic.Dispose(); } catch { }
        }
        var live = _live;
        _live = null;
        if (live != null)
        {
            try { live.Interim -= OnInterim; } catch { }
            try { live.Final -= OnFinal; } catch { }
            try { live.Closed -= OnLiveClosed; } catch { }
            try { live.Dispose(); } catch { }
        }
        try { _audio.Writer.TryComplete(); } catch { }
    }

    private void OnMicChunk(byte[] pcm)
    {
        if (_stopped || _disposed || pcm == null || pcm.Length == 0) return;
        if (!_firstChunkMarked)
        {
            _firstChunkMarked = true;
            _trace?.Mark("audio");
        }
        var chunkLevel = AudioLevel.LevelPcm16(pcm);
        var level = Math.Max(chunkLevel, _usingWarmMic ? WarmMic.Level : (_mic?.Level ?? 0));
        if (level > _maxLevel) _maxLevel = level;
        if (level > 0.015) _micSignal = true;

        var vad = _vad;
        if (vad != null)
        {
            var frameMs = (int)Math.Round(pcm.Length / 2 * 1000.0 / StreamingMicCapture.SampleRate);
            if (frameMs <= 0) frameMs = 80;
            vad.AddFrame(chunkLevel, frameMs);
            if (vad.HasSpeech)
            {
                _vadDetected = true;
                // Only voiced frames refresh the endpoint timer; trailing
                // silence must let MsSinceSpeech grow so the turn can end.
                if (chunkLevel >= vad.Threshold)
                {
                    Interlocked.Exchange(ref _lastSpeechTick, Environment.TickCount64);
                }
            }
        }

        lock (_gate)
        {
            if (!_liveReady)
            {
                // Buffer the first ~1s of speech while the socket is still
                // connecting, so pressing the key and talking immediately
                // never loses the first words.
                if (_preReady.Count < 40) _preReady.Add(pcm);
                return;
            }
            _chunksSent++;
            _sentBytes += pcm.Length;
            _audio.Writer.TryWrite(pcm);
        }
    }

    private async Task PumpAudioAsync()
    {
        try
        {
            await foreach (var chunk in _audio.Reader.ReadAllAsync())
            {
                var live = _live;
                if (live == null) break;
                await live.SendAudioAsync(chunk).ConfigureAwait(false);
            }
        }
        catch
        {
            // Socket closed mid-stream.
        }
    }

    private void OnInterim(string raw)
    {
        if (_stopped || _disposed) return;
        var text = LocalSpeech.CleanTranscript(raw);
        if (text.Length == 0) return;
        _lastPartial = text;
        MarkSpeechActivity();
        if (!_firstHypMarked)
        {
            _firstHypMarked = true;
            _trace?.Mark("partial");
        }

        if (!string.Equals(text, _lastLoggedHyp, StringComparison.Ordinal))
        {
            _lastLoggedHyp = text;
            StartupLog.Transcript("voice hyp", text);
        }
        try { PartialTranscript?.Invoke(text); } catch { }

        List<string>? fire = null;
        string? speculative = null;
        var speculativeRevision = 0;
        lock (_gate)
        {
            var candidates = StreamingCommandExtractor.CommandsFromHypothesis(text, _executed, Route);
            string? instant = null;
            if (candidates.Count == 0)
            {
                // A complete app-open whose target already resolves to an
                // indexed app ("open brave" → Brave Browser): fire without
                // waiting for the rest of the sentence. An exact/strong match
                // fires on the first snapshot; a looser prefix match waits for
                // one more snapshot so "open note" cannot beat "open notepad".
                var ready = StreamingCommandExtractor.ReadyAppOpen(text, AppIndex.BestMatchScore);
                if (ready != null && !_executed.Contains(ready, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(ready);
                    var space = ready.IndexOf(' ');
                    var target = space >= 0 ? ready.Substring(space + 1).Trim() : ready;
                    if (AppIndex.BestMatchScore(target) >= InstantAppMatchScore) instant = ready;
                }
            }

            if (instant != null)
            {
                _executed.Add(instant);
                _pendingChunk = "";
                _pendingHits = 0;
                fire = new List<string> { instant };
            }
            else if (candidates.Count > 0)
            {
                if (candidates[0] == _pendingChunk)
                {
                    _pendingHits++;
                }
                else
                {
                    _pendingChunk = candidates[0];
                    _pendingHits = 1;
                }

                if (_pendingHits >= StableHypothesisHits)
                {
                    _pendingChunk = "";
                    _pendingHits = 0;
                    fire = new List<string>();
                    foreach (var command in candidates)
                    {
                        if (_executed.Contains(command, StringComparer.OrdinalIgnoreCase)) continue;
                        _executed.Add(command);
                        fire.Add(command);
                    }
                }
            }
            else
            {
                _pendingChunk = "";
                _pendingHits = 0;
            }

            // Any non-local tail after the executed local chunks can start a
            // speculative model plan while the user is still speaking.
            var remaining = StreamingCommandExtractor.RemainingTaskFromHypothesis(text, _executed, Route);
            if (!string.Equals(remaining, _lastSpeculative, StringComparison.Ordinal))
            {
                _lastSpeculative = remaining ?? "";
                speculative = remaining ?? "";
                speculativeRevision = Interlocked.Increment(ref _signalRevision);
            }
        }

        if (fire != null)
        {
            foreach (var command in fire) EmitCommand(command, isFinal: false, modelTask: false);
        }
        if (speculative != null)
        {
            EmitSignal(new VoicePlanSignal
            {
                UtteranceId = _utteranceId,
                Kind = VoiceSignalKind.Speculative,
                Text = speculative,
                Revision = speculativeRevision,
                IsFinal = false,
            });
        }
    }

    private void OnFinal(string raw)
    {
        // Accepted even while Stop() is flushing, so the last words still act.
        if (_disposed) return;
        var text = LocalSpeech.CleanTranscript(raw);
        if (text.Length == 0) return;
        MarkSpeechActivity();
        if (!_finalMarked)
        {
            _finalMarked = true;
            _trace?.Mark("final");
        }
        _lastLoggedHyp = "";
        StartupLog.Transcript("voice result", "conf=final " + text);

        List<VoiceSegment> segments;
        lock (_gate)
        {
            // Keep the executed list across repeated final snapshots from the
            // same utterance so a late cumulative final never re-fires work.
            segments = StreamingCommandExtractor.SegmentsFromFinal(text, _executed.ToList(), Route);
            foreach (var segment in segments)
            {
                _executed.Add(segment.Text);
            }
            if (segments.Count > 0)
            {
                _pendingChunk = "";
                _pendingHits = 0;
            }
            _lastSpeculative = "";
            Interlocked.Increment(ref _signalRevision);
        }

        // Final result supersedes any still-in-flight speculative plan.
        EmitSignal(new VoicePlanSignal
        {
            UtteranceId = _utteranceId,
            Kind = VoiceSignalKind.Speculative,
            Text = "",
            Revision = Volatile.Read(ref _signalRevision),
            IsFinal = true,
        });

        foreach (var segment in segments)
        {
            EmitCommand(segment.Text, isFinal: true, modelTask: !segment.Local);
        }
    }

    private void EmitCommand(string command, bool isFinal, bool modelTask)
    {
        _trace?.Mark("fire");
        StartupLog.Transcript("voice cmd", command);
        try { CommandReady?.Invoke(command); } catch { }
        EmitSignal(new VoicePlanSignal
        {
            UtteranceId = _utteranceId,
            Kind = modelTask ? VoiceSignalKind.FinalTask : VoiceSignalKind.Command,
            Text = command,
            Revision = Interlocked.Increment(ref _signalRevision),
            IsFinal = isFinal,
        });
    }

    private void EmitSignal(VoicePlanSignal signal)
    {
        try { PlanSignal?.Invoke(signal); } catch { }
    }

    private void OnLiveClosed(string reason)
    {
        if (_stopped || _disposed) return;
        if (string.IsNullOrEmpty(EndedReason)) EndedReason = reason;
        _completed = true;
        StartupLog.Note("voice completed", $"reason={reason} heard={_heardSpeech}");
        try { Completed?.Invoke(); } catch { }
    }

    /// <summary>
    /// Ends the turn gracefully: stops the microphone, drains the remaining
    /// audio, flushes the stream so the final transcript still fires, then
    /// releases the device and socket. Safe to call more than once.
    /// </summary>
    public void Stop(int finalizeTimeoutMs = 650)
    {
        if (!_started)
        {
            _stopped = true;
            return;
        }
        if (_stopped && _mic == null && _live == null) return;
        _stopped = true;
        DetachWarmSubscription();
        var mic = _mic;
        _mic = null;
        var micRate = mic?.ClockRate ?? 1;
        if (mic != null)
        {
            try { mic.ChunkReady -= OnMicChunk; } catch { }
            try { mic.Stop(); } catch { }
            try { mic.Dispose(); } catch { }
        }

        StartupLog.Note("voice input",
            $"device='{DeviceName}' chunks={_chunksSent} audioSeconds={AudioSecondsSent:F2} " +
            $"peak={_maxLevel:F3} micSignal={_micSignal} heardSpeech={_heardSpeech} rate={micRate:F2}");

        // Drain audio that was already captured before flushing the stream.
        try { _audio.Writer.TryComplete(); } catch { }
        try { _sendPump?.Wait(300); } catch { }
        _sendPump = null;

        var live = _live;
        _live = null;
        if (live != null)
        {
            try { live.Interim -= OnInterim; } catch { }
            try { live.Closed -= OnLiveClosed; } catch { }
            _trace?.Mark("finalize");
            try { live.Finish(finalizeTimeoutMs); } catch { }
            try { live.Final -= OnFinal; } catch { }
            try { live.Dispose(); } catch { }
        }
        if (_liveStarted && !_disposed)
        {
            WarmLiveRecognizer.Prewarm(_apiKey);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop(400);
    }
}

public enum MicRecoveryAction
{
    Ignore,
    UseFreshCapture,
    EndMicLost
}

/// <summary>Pure decision rules for mid-turn microphone loss and fresh-capture fallback.</summary>
public static class MicRecoveryPolicy
{
    public const string LostReason = "mic-lost";

    public static bool ShouldRecover(bool stopped, bool disposed, bool completed, bool usingWarmMic) =>
        !stopped && !disposed && !completed && usingWarmMic;

    public static MicRecoveryAction DecideAfterCapture(bool stopped, bool disposed, bool completed, bool captured)
    {
        if (stopped || disposed || completed) return MicRecoveryAction.Ignore;
        return captured ? MicRecoveryAction.UseFreshCapture : MicRecoveryAction.EndMicLost;
    }

    public static string FailureReason(bool stopped, bool disposed, bool completed) =>
        stopped || disposed || completed ? "" : LostReason;
}
