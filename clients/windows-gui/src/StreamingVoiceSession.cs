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

    /// <summary>
    /// How long Stop() waits for the local Whisper sidecar to finish its final
    /// pass. CPU Whisper costs ~1.5-2 s per pass for "base" and ~6-7 s for
    /// "small" on a laptop CPU, and the final pass can queue behind one
    /// in-flight partial. The old fixed 2.5 s budget silently dropped every
    /// transcript slower than that, so the mic looked dead.
    /// </summary>
    public const int LocalFinalizeTimeoutMs = 12000;

    /// <summary>Idle gap between local partial requests once the previous one returned.</summary>
    private const int LocalPartialIntervalMs = 150;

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
    private Task? _localPump;
    private CancellationTokenSource? _localCts;
    private readonly System.IO.MemoryStream _localPcm = new();
    private readonly TaskCompletionSource<bool> _localFinalDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _localFinalize;
    private int _localResultBytes;
    private string _localResultText = "";
    private volatile bool _localMode;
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
        (_localMode || (_live != null && _live.IsOpen)) && !_stopped && !_completed &&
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
    public int EndpointSilenceMs =>
        EndpointPolicy.SilenceMs(_lastPartial, _vad?.NoiseFloor ?? 0, IsCompleteLocalCommand(_lastPartial));

    private bool IsCompleteLocalCommand(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (StreamingCommandExtractor.ReadyLocalCommand(text, Array.Empty<string>(), Route) != null) return true;
        var ready = StreamingCommandExtractor.ReadyAppOpen(text, AppIndex.BestMatchScore);
        if (ready == null) return false;
        var space = ready.IndexOf(' ');
        var target = space >= 0 ? ready.Substring(space + 1).Trim() : ready;
        return AppIndex.BestMatchScore(target) >= InstantAppMatchScore;
    }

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
        CommandRouter.Route(text, hasGeminiKey: _allowGeminiLive && !string.IsNullOrEmpty(_apiKey), _hasPersonalCommand);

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
                if (!await LocalSpeech.IsWhisperServerHealthyAsync(250).ConfigureAwait(false))
                {
                    StartupLog.Note("stream voice", "active endpoint is not Gemini and local Whisper sidecar is unavailable; using batch");
                    return false;
                }
                _localMode = true;
                // Same sensitivity as the batch recorder (MinThreshold 0.07):
                // the old 0.15 default missed quiet and distant speakers, so
                // no partial ever ran and the turn was dropped on release.
                _vad = StreamingVadPolicy.Create(SilenceAutoStopMs);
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
                _localCts = new CancellationTokenSource();
                _localPump = Task.Run(() => PumpLocalWhisperAsync(_localCts.Token));
                _started = true;
                _trace?.Mark("recog");
                StartupLog.Note("stream voice", $"started local-whisper streaming device='{DeviceName}'");
                return true;
            }
            var apiKey = CredentialManager.Read("GEMINI_API_KEY")
                         ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                StartupLog.Note("stream voice", "no GEMINI_API_KEY for live transcription");
                return false;
            }
            _apiKey = apiKey!.Trim();

            _vad = StreamingVadPolicy.Create(SilenceAutoStopMs);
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
                foreach (var chunk in _preReady)
                {
                    if (_audio.Writer.TryWrite(chunk))
                    {
                        _chunksSent++;
                        _sentBytes += chunk.Length;
                    }
                }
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
        CleanupLocalResources();
    }

    private void CleanupLocalResources()
    {
        try { _localCts?.Cancel(); } catch { }
        try { _localCts?.Dispose(); } catch { }
        _localCts = null;
        // _localPcm is intentionally left to the GC: a timed-out pump thread
        // may still touch it, and disposing it under that thread would throw.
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
            if (_localMode)
            {
                _localPcm.Write(pcm, 0, pcm.Length);
                // Keep the last 12 s whatever the VAD said. The old 300 ms cap
                // before VAD confirmation truncated quiet speech to nothing, so
                // the final pass had no words to transcribe.
                const int maxBytes = 16000 * 2 * 15;
                const int keepBytes = 16000 * 2 * 12;
                if (_localPcm.Length > maxBytes)
                {
                    var buf = _localPcm.GetBuffer();
                    var offset = (int)_localPcm.Length - keepBytes;
                    Buffer.BlockCopy(buf, offset, buf, 0, keepBytes);
                    _localPcm.SetLength(keepBytes);
                    _localResultBytes = Math.Max(0, _localResultBytes - offset);
                }
                _chunksSent++;
                _sentBytes += pcm.Length;
                return;
            }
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

    private async Task PumpLocalWhisperAsync(CancellationToken token)
    {
        long lastSentBytes = 0;
        while (!token.IsCancellationRequested && !_disposed)
        {
            bool finalizing;
            lock (_gate) finalizing = _localFinalize;

            if (!finalizing)
            {
                try
                {
                    await Task.Delay(LocalPartialIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                if (token.IsCancellationRequested || _disposed) break;
                lock (_gate) finalizing = _localFinalize;
                if (!finalizing && !_vadDetected) continue;
            }

            // One serial request at a time: the sidecar transcribes under a
            // single lock, so firing the final pass while a partial is still
            // running only makes it queue behind an abandoned request.
            byte[]? snapshot = null;
            int snapshotBytes = 0;
            string? reuse = null;
            try
            {
                lock (_gate)
                {
                    if (_localPcm.Length == 0)
                    {
                        if (finalizing)
                        {
                            _localFinalDone.TrySetResult(true);
                            return;
                        }
                        continue;
                    }
                    if (finalizing && (LocalFinalizePolicy.CanReusePartial(_localResultBytes, _localPcm.Length, _localResultText.Length) ||
                        LocalFinalizePolicy.CanReusePartialForStop(
                            _localResultBytes, _localPcm.Length, _localResultText.Length, MsSinceSpeech)))
                    {
                        // The last completed pass already covered the whole
                        // buffer, or only trailing silence arrived since it
                        // finished: a second full Whisper pass would add
                        // seconds to the turn and change nothing.
                        reuse = _localResultText;
                    }
                    else if (finalizing || _sentBytes > lastSentBytes)
                    {
                        if (!finalizing && _localPcm.Length < 16000 * 2 / 4)
                        {
                            continue;
                        }
                        lastSentBytes = _sentBytes;
                        snapshot = _localPcm.ToArray();
                        snapshotBytes = snapshot.Length;
                    }
                    else
                    {
                        continue;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (reuse != null)
            {
                StartupLog.Note("stream voice",
                    $"local final reused partial chars={reuse.Length} coveredBytes={Volatile.Read(ref _localResultBytes)} silenceMs={MsSinceSpeech}");
                OnFinal(reuse);
                _localFinalDone.TrySetResult(true);
                return;
            }
            if (snapshot == null) continue;

            var started = Environment.TickCount64;
            var text = "";
            var source = "";
            try
            {
                var res = await LocalSpeech.TranscribeWhisperPcmAsync(snapshot, token).ConfigureAwait(false);
                text = res.Text ?? "";
                source = res.Source ?? "";
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) break;
            }
            catch (Exception ex)
            {
                source = "error";
                StartupLog.Note("stream voice", $"local transcribe failed: {ex.GetType().Name}: {ex.Message}");
            }
            var elapsed = Environment.TickCount64 - started;

            string lastGood;
            lock (_gate)
            {
                if (text.Length > 0)
                {
                    _localResultBytes = snapshotBytes;
                    _localResultText = text;
                }
                else
                {
                    // An empty pass proves nothing: never let an older, shorter
                    // pass look like it covers this audio.
                    _localResultBytes = 0;
                }
                lastGood = _localResultText;
            }

            if (finalizing)
            {
                var finalText = text.Length > 0 ? text : _lastPartial;
                if (finalText.Length == 0) finalText = lastGood;
                StartupLog.Note("stream voice",
                    $"local final ms={elapsed} chars={finalText.Length} source={source} audioMs={snapshotBytes / 32}");
                if (!string.IsNullOrWhiteSpace(finalText)) OnFinal(finalText);
                _localFinalDone.TrySetResult(true);
                return;
            }

            if (text.Length > 0)
            {
                StartupLog.Note("stream voice", $"local partial ms={elapsed} chars={text.Length} audioMs={snapshotBytes / 32}");
                if (!string.Equals(text, _lastPartial, StringComparison.Ordinal)) OnInterim(text);
            }
            else if (source is not "" and not "whisper-local" and not "whisper-local-off")
            {
                StartupLog.Note("stream voice", $"local partial ms={elapsed} empty source={source}");
            }
        }
        // The loop ended without a final pass (cancelled / disposed): release any waiter.
        _localFinalDone.TrySetResult(false);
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
        // A transcript proves speech was heard, but it must not refresh the
        // end-of-turn timer: partials keep arriving while the room is silent
        // (the buffer is re-read), and that kept the turn open forever. Only
        // voiced microphone frames move _lastSpeechTick (OnMicChunk).
        _heardSpeech = true;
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

            if (candidates.Count == 0)
            {
                // A single safe local command ("scroll down", "mute", "next
                // track") is not followed by a separator while the user is
                // still speaking. It goes through the same stable-hits gate
                // below, never firing on the first snapshot.
                var readyLocal = StreamingCommandExtractor.ReadyLocalCommand(text, _executed, Route);
                if (readyLocal != null && !_executed.Contains(readyLocal, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(readyLocal);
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
    public void Stop(int finalizeTimeoutMs = 650, bool waitForFinal = true)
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
            $"peak={_maxLevel:F3} micSignal={_micSignal} vad={_vadDetected} heardSpeech={_heardSpeech} rate={micRate:F2}");

        // Drain audio that was already captured before flushing the stream.
        if (_localMode)
        {
            long buffered;
            lock (_gate) buffered = _localPcm.Length;
            if (!LocalFinalizePolicy.ShouldFinalize(waitForFinal, _vadDetected, _heardSpeech, _maxLevel, buffered))
            {
                StartupLog.Note("stream voice",
                    $"local final skipped vad={_vadDetected} heard={_heardSpeech} peak={_maxLevel:F3} bytes={buffered}");
                try { _localCts?.Cancel(); } catch { }
                try { _localPump?.Wait(200); } catch { }
                _localPump = null;
                CleanupLocalResources();
                return;
            }

            // Let the pump finish the pass it is running and then transcribe
            // the whole buffer once, instead of cancelling the in-flight
            // request (the sidecar keeps transcribing it anyway and the final
            // request would queue behind it) and timing out after 2.5 s.
            _trace?.Mark("finalize");
            lock (_gate) _localFinalize = true;
            var waitMs = LocalFinalizePolicy.WaitMs(
                finalizeTimeoutMs,
                LocalFinalizePolicy.LocalTimeoutMsFor(LocalWhisperServer.ActiveModel));
            var finished = false;
            try { finished = _localFinalDone.Task.Wait(waitMs); } catch { }
            if (!finished)
            {
                StartupLog.Note("stream voice",
                    $"local final timeout ms={waitMs} partialChars={_lastPartial.Length}");
                try { _localCts?.Cancel(); } catch { }
                var fallback = _lastPartial;
                if (string.IsNullOrWhiteSpace(fallback))
                {
                    lock (_gate) fallback = _localResultText;
                }
                if (!string.IsNullOrWhiteSpace(fallback)) OnFinal(fallback);
            }
            try { _localPump?.Wait(300); } catch { }
            _localPump = null;
            CleanupLocalResources();
            return;
        }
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

    /// <summary>
    /// Same as <see cref="Stop"/>, without blocking the caller. The local
    /// Whisper final pass can take several seconds on a CPU; a UI handler must
    /// await this instead of freezing on Stop().
    /// </summary>
    public Task StopAsync(int finalizeTimeoutMs = 650, bool waitForFinal = true) =>
        Task.Run(() => Stop(finalizeTimeoutMs, waitForFinal));

    /// <summary>
    /// Stops recognition immediately without flushing a final transcript or
    /// waiting for the local Whisper pass. Used by spoken "stop"/"cancel" and
    /// barge-in, where the turn must end now rather than finish gracefully.
    /// </summary>
    public void Abort()
    {
        if (_disposed) return;
        _disposed = true;
        _stopped = true;
        Cleanup();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop(400, waitForFinal: false);
    }
}

/// <summary>Pure rules for finalizing a local Whisper turn.</summary>
public static class LocalFinalizePolicy
{
    /// <summary>
    /// Stop() must give the sidecar at least the local slow-model budget, no
    /// matter how short the streaming finalize timeout is. The old fixed 2.5 s
    /// cut off every Whisper pass (base ~1.7 s, small ~6.9 s on a laptop CPU).
    /// </summary>
    public static int WaitMs(int finalizeTimeoutMs, int localTimeoutMs = StreamingVoiceSession.LocalFinalizeTimeoutMs) =>
        Math.Max(localTimeoutMs, finalizeTimeoutMs);

    /// <summary>
    /// Budget for the local final pass, by model. A fixed 12 s froze the UI for
    /// 12 s whenever the sidecar hung, even with "base" (about 1.7 s a pass).
    ///
    /// base, tiny and turbo: 6 s, which is several passes of headroom.
    /// small and bigger: the long budget, because one pass is already ~7 s.
    /// </summary>
    public static int LocalTimeoutMsFor(string? model)
    {
        var m = (model ?? string.Empty).ToLowerInvariant();
        var slow = m.Contains("small") || m.Contains("medium") || m.Contains("large");
        return slow ? StreamingVoiceSession.LocalFinalizeTimeoutMs : BaseFinalizeTimeoutMs;
    }

    /// <summary>Final-pass budget for the fast local models on a CPU.</summary>
    public const int BaseFinalizeTimeoutMs = 6000;

    /// <summary>True when the last completed partial already covers the whole buffer.</summary>
    public static bool CanReusePartial(int resultBytes, long bufferBytes, int textLength) =>
        textLength > 0 && resultBytes > 0 && resultBytes >= bufferBytes;

    /// <summary>Peak level that counts as audible speech when the VAD missed it.</summary>
    public const double AudiblePeak = 0.07;

    /// <summary>
    /// True when Stop() must run the local final pass. A VAD that never
    /// confirmed speech used to skip the pass entirely, so a quiet or distant
    /// speaker was recorded and then thrown away. Audio still counts when the
    /// mic signal was audible: the VAD is a convenience, not the only ear.
    /// Pure noise (no VAD, no transcript, a peak under <see cref="AudiblePeak"/>
    /// or no audio) is still skipped, so Whisper is not asked to invent words.
    /// </summary>
    public static bool ShouldFinalize(
        bool waitForFinal,
        bool vadDetected,
        bool heardSpeech,
        double peakLevel,
        long bufferedBytes,
        int minAudioBytes = 16000 * 2 / 5) =>
        waitForFinal &&
        bufferedBytes >= minAudioBytes &&
        (vadDetected || heardSpeech || peakLevel >= AudiblePeak);

    /// <summary>
    /// At Stop(), a completed partial is a complete transcript when the audio
    /// added since it started is only trailing silence (plus 200 ms of slack).
    /// Reusing it saves a whole Whisper pass on the end of every turn.
    /// </summary>
    public static bool CanReusePartialForStop(
        int resultBytes,
        long bufferBytes,
        int textLength,
        int silenceMs,
        int sampleRate = 16000,
        int slackMs = 200)
    {
        if (textLength <= 0 || resultBytes <= 0 || bufferBytes < resultBytes) return false;
        var addedBytes = bufferBytes - resultBytes;
        var quietBytes = (long)(Math.Max(0, silenceMs) + slackMs) * sampleRate * 2 / 1000;
        return addedBytes <= quietBytes;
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
