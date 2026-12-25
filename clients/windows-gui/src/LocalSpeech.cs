using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Speech.Recognition;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>Result of an on-device transcription attempt.</summary>
public sealed class LocalTranscript
{
    public string Text { get; init; } = "";
    public double Confidence { get; init; }
    public string Source { get; init; } = "";
    public bool Ok => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>
/// On-device speech-to-text helpers. Live command listening streams microphone
/// audio to Gemini Live (see <see cref="StreamingMicCapture"/> and
/// <see cref="GeminiLiveTranscriber"/>); this class keeps the batch fallback
/// that talks to a local Whisper-compatible server (127.0.0.1:8178) when one
/// is running, plus the shared transcript cleanup and phrase building.
/// </summary>
internal static class LocalSpeech
{
    private static readonly string DefaultWhisperServerUrl =
        BrainLaunch.BaseUrlForProvider("whisper-local").TrimEnd('/') + "/audio/transcriptions";

    private static readonly string WhisperServerUrl =
        Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_URL") is { Length: > 0 } configuredUrl
            ? configuredUrl
            : DefaultWhisperServerUrl;

    private static readonly string WhisperModel =
        Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_MODEL") is { Length: > 0 } configuredModel
            ? configuredModel
            : "whisper-1";

    private static readonly int WhisperTimeoutMs =
        int.TryParse(Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_TIMEOUT_MS"), out var configuredTimeout)
        && configuredTimeout >= 200
            ? configuredTimeout
            : 25000;

    private static readonly int SystemSpeechTimeoutMs =
        int.TryParse(Environment.GetEnvironmentVariable("VOXCLICK_SYSTEM_SPEECH_TIMEOUT_MS"), out var configuredSpeechTimeout)
        && configuredSpeechTimeout >= 500
            ? configuredSpeechTimeout
            : 8000;

    private static readonly string WhisperHealthUrl = BuildHealthUrl(WhisperServerUrl);

    private static readonly HttpClient LocalHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly object SpeechGate = new();
    private static SpeechRecognitionEngine? _dictationEngine;
    private static long _whisperRetryAfterTicks;

    private static readonly Regex NoiseTagPattern = new(
        @"\[[^\]]*\]|\((?:blank audio|coughing|laughter|music|silence|inaudible|noise|sigh|breathing)\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] CommandVerbs = { "open", "launch", "start", "focus", "switch to" };

    private static readonly string[] FixedCommands =
    {
        "stop", "cancel", "stop everything",
        "show numbers", "hide numbers", "clear region", "click here", "read screen", "read window text",
        "scroll up", "scroll down", "scroll down a lot", "scroll up a lot",
        "press enter", "press tab", "press escape", "press space", "press backspace", "press delete",
        "play", "pause", "next track", "previous track", "mute",
        "volume up", "volume down", "maximize", "minimize", "show desktop",
        "snap left", "snap right", "close window", "switch window", "new tab", "reload",
        "search for", "go to youtube", "go to gmail",
    };

    /// <summary>
    /// Opens the connection to a local Whisper sidecar (if one is running) so
    /// the zero-network batch fallback does not pay TCP setup on the first turn.
    /// </summary>
    public static void Warm()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (await IsWhisperServerHealthyAsync(400).ConfigureAwait(false))
                {
                    Volatile.Write(ref _whisperRetryAfterTicks, 0);
                    return;
                }

                // No server yet: start the local faster-whisper sidecar when its
                // Python runtime is installed under AppData\VoxClick.
                if (LocalWhisperServer.IsInstalled)
                {
                    var started = await LocalWhisperServer.EnsureStartedAsync().ConfigureAwait(false);
                    if (started || await IsWhisperServerHealthyAsync(500).ConfigureAwait(false))
                    {
                        Volatile.Write(ref _whisperRetryAfterTicks, 0);
                        return;
                    }
                }

                Volatile.Write(ref _whisperRetryAfterTicks, Environment.TickCount64 + 15_000);
            }
            catch
            {
                // No local sidecar: don't pay a failed TCP connect on every turn.
                Volatile.Write(ref _whisperRetryAfterTicks, Environment.TickCount64 + 15_000);
            }
        });
    }

    public static async Task<bool> IsWhisperServerHealthyAsync(int timeoutMs)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            using var request = new HttpRequestMessage(HttpMethod.Get, WhisperHealthUrl);
            using var response = await LocalHttp.SendAsync(request, cts.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public static Task<LocalTranscript> TranscribeWhisperPcmAsync(byte[] pcm16Mono16k, CancellationToken token = default)
    {
        if (pcm16Mono16k == null || pcm16Mono16k.Length == 0)
        {
            return Task.FromResult(new LocalTranscript { Source = "whisper-local-empty" });
        }
        var wav = BuildWav16kMono(pcm16Mono16k);
        return TryWhisperServerAsync(wav, token);
    }

    private static byte[] BuildWav16kMono(byte[] pcm)
    {
        var wav = new byte[44 + pcm.Length];
        System.Text.Encoding.ASCII.GetBytes("RIFF", 0, 4, wav, 0);
        BitConverter.GetBytes(36 + pcm.Length).CopyTo(wav, 4);
        System.Text.Encoding.ASCII.GetBytes("WAVEfmt ", 0, 8, wav, 8);
        BitConverter.GetBytes(16).CopyTo(wav, 16);
        BitConverter.GetBytes((short)1).CopyTo(wav, 20);
        BitConverter.GetBytes((short)1).CopyTo(wav, 22);
        BitConverter.GetBytes(16000).CopyTo(wav, 24);
        BitConverter.GetBytes(32000).CopyTo(wav, 28);
        BitConverter.GetBytes((short)2).CopyTo(wav, 32);
        BitConverter.GetBytes((short)16).CopyTo(wav, 34);
        System.Text.Encoding.ASCII.GetBytes("data", 0, 4, wav, 36);
        BitConverter.GetBytes(pcm.Length).CopyTo(wav, 40);
        Buffer.BlockCopy(pcm, 0, wav, 44, pcm.Length);
        return wav;
    }

    internal static string BuildHealthUrl(string transcriptionUrl)
    {
        try
        {
            if (Uri.TryCreate(transcriptionUrl, UriKind.Absolute, out var uri))
            {
                var path = uri.AbsolutePath.TrimEnd('/');
                const string suffix = "/audio/transcriptions";
                if (path.EndsWith("/v1" + suffix, StringComparison.OrdinalIgnoreCase))
                {
                    path = path[..^suffix.Length] + "/models";
                }
                else if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                {
                    path += "/models";
                }
                else
                {
                    path += "/v1/models";
                }
                if (path.Length == 0 || path[0] != '/') path = "/" + path;
                return $"{uri.Scheme}://{uri.Authority}{path}";
            }
        }
        catch { }
        return DefaultWhisperServerUrl;
    }

    public static async Task<LocalTranscript> TranscribeAsync(byte[] wav, CancellationToken token = default)
    {
        if (wav == null || wav.Length <= 44) return new LocalTranscript { Source = "empty" };

        // Local Whisper server, if the user runs one (fast, accurate, free).
        var server = await TryWhisperServerAsync(wav, token).ConfigureAwait(false);
        if (server.Ok) return server;

        token.ThrowIfCancellationRequested();
        // Windows' built-in recognizer keeps the batch fallback working when no
        // Whisper sidecar is installed. It is less accurate but needs no setup.
        var local = await Task.Run(() => TrySystemSpeech(wav, token), token).ConfigureAwait(false);
        return local;
    }

    private static async Task<LocalTranscript> TryWhisperServerAsync(byte[] wav, CancellationToken token)
    {
        if (Environment.TickCount64 < Volatile.Read(ref _whisperRetryAfterTicks))
        {
            if (!await IsWhisperServerHealthyAsync(400).ConfigureAwait(false))
            {
                return new LocalTranscript { Source = "whisper-local-off" };
            }
            Volatile.Write(ref _whisperRetryAfterTicks, 0);
        }
        try
        {
            using var content = new MultipartFormDataContent();
            var audio = new ByteArrayContent(wav);
            audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            content.Add(audio, "file", "voxclick.wav");
            content.Add(new StringContent(WhisperModel), "model");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(WhisperTimeoutMs);
            using var resp = await LocalHttp.PostAsync(WhisperServerUrl, content, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new LocalTranscript { Source = "whisper-local-miss" };

            var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var text = CleanTranscript(ExtractServerText(body));
            return new LocalTranscript
            {
                Text = text,
                Confidence = text.Length > 0 ? 0.95 : 0,
                Source = "whisper-local",
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // This one request exceeded WhisperTimeoutMs, but the sidecar is
            // still alive: don't trip the 15 s offline breaker for the next turn.
            return new LocalTranscript { Source = "whisper-local-timeout" };
        }
        catch
        {
            // No local server: fall through and skip the failed connect for a while.
            Volatile.Write(ref _whisperRetryAfterTicks, Environment.TickCount64 + 15_000);
            return new LocalTranscript { Source = "whisper-local-off" };
        }
    }

    private static LocalTranscript TrySystemSpeech(byte[] wav, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return new LocalTranscript { Source = "system-speech-off" };
        lock (SpeechGate)
        {
            token.ThrowIfCancellationRequested();
            SpeechRecognitionEngine? engine = null;
            try
            {
                engine = _dictationEngine ??= CreateDictationEngine();
                if (engine == null) return new LocalTranscript { Source = "system-speech-off" };

                using var stream = new MemoryStream(wav, writable: false);
                engine.SetInputToWaveStream(stream);
                using var completed = new ManualResetEventSlim(false);
                RecognizeCompletedEventArgs? args = null;
                var pieces = new List<string>();
                var confidences = new List<double>();
                void OnRecognized(object? sender, SpeechRecognizedEventArgs e)
                {
                    var piece = CleanTranscript(e.Result?.Text);
                    if (piece.Length == 0) return;
                    lock (pieces)
                    {
                        pieces.Add(piece);
                        confidences.Add(e.Result?.Confidence ?? 0);
                    }
                }
                void OnCompleted(object? sender, RecognizeCompletedEventArgs e)
                {
                    args = e;
                    completed.Set();
                }

                engine.SpeechRecognized += OnRecognized;
                engine.RecognizeCompleted += OnCompleted;
                try
                {
                    engine.RecognizeAsync(RecognizeMode.Multiple);
                    bool finished;
                    try
                    {
                        finished = completed.Wait(SystemSpeechTimeoutMs, token);
                    }
                    catch (OperationCanceledException)
                    {
                        try { engine.RecognizeAsyncCancel(); } catch { }
                        throw;
                    }
                    if (!finished)
                    {
                        try { engine.RecognizeAsyncCancel(); } catch { }
                        return new LocalTranscript { Source = "system-speech-timeout" };
                    }
                }
                finally
                {
                    engine.SpeechRecognized -= OnRecognized;
                    engine.RecognizeCompleted -= OnCompleted;
                }

                string text;
                double confidence;
                lock (pieces)
                {
                    text = CleanTranscript(string.Join(" ", pieces));
                    confidence = confidences.Count > 0 ? confidences.Average() : 0;
                }
                if (text.Length == 0)
                {
                    text = CleanTranscript(args?.Result?.Text);
                    confidence = args?.Result?.Confidence ?? 0;
                }
                if (text.Length == 0) return new LocalTranscript { Source = "system-speech-miss" };
                return new LocalTranscript
                {
                    Text = text,
                    Confidence = confidence,
                    Source = "system-speech",
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                try { engine?.Dispose(); } catch { }
                _dictationEngine = null;
                return new LocalTranscript { Source = "system-speech-off" };
            }
        }
    }

    private static SpeechRecognitionEngine? CreateDictationEngine()
    {
        var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
        if (recognizers.Count == 0) return null;
        // Prefer the recognizer matching the user's Windows display language,
        // then en-US, then any English recognizer, then whatever is installed.
        var ui = System.Globalization.CultureInfo.CurrentUICulture;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var info = recognizers.FirstOrDefault(r => r.Culture.Name.Equals(ui.Name, StringComparison.OrdinalIgnoreCase))
                   ?? recognizers.FirstOrDefault(r => r.Culture.Name.Equals(culture.Name, StringComparison.OrdinalIgnoreCase))
                   ?? recognizers.FirstOrDefault(r => r.Culture.Name.Equals("en-US", StringComparison.OrdinalIgnoreCase))
                   ?? recognizers.FirstOrDefault(r =>
                       r.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase))
                   ?? recognizers[0];
        var engine = new SpeechRecognitionEngine(info);
        engine.LoadGrammar(new DictationGrammar());
        try
        {
            var phrases = BuildCommandPhrases(AppIndex.GetAppNames(60));
            if (phrases.Count > 0)
            {
                var choices = new Choices();
                foreach (var phrase in phrases) choices.Add(phrase);
                engine.LoadGrammar(new Grammar(new GrammarBuilder(choices)) { Name = "VoxClickCommands" });
                StartupLog.Note("voice grammar", $"loaded culture={info.Culture.Name} phrases={phrases.Count}");
            }
        }
        catch (Exception ex)
        {
            StartupLog.Note("voice grammar", $"failed: {ex.GetType().Name}: {ex.Message}");
            // Command grammar is an accuracy boost; dictation alone still works.
        }
        return engine;
    }

    internal static string ExtractServerText(string? body)
    {
        var raw = (body ?? string.Empty).Trim();
        if (raw.Length == 0) return "";
        if (raw.StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    return text.GetString() ?? "";
                }
            }
            catch
            {
                // Plain text fallback below.
            }
        }
        return raw;
    }

    /// <summary>
    /// Builds the command phrases for the live recognizer's list constraint
    /// from the live app index (dynamic, no hardcoded app list) plus the fixed
    /// VoxClick commands.
    /// </summary>
    internal static List<string> BuildCommandPhrases(IEnumerable<string>? appNames)
    {
        var phrases = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string phrase)
        {
            var trimmed = (phrase ?? string.Empty).Trim();
            if (trimmed.Length == 0) return;
            if (seen.Add(trimmed)) phrases.Add(trimmed);
        }

        foreach (var command in FixedCommands) Add(command);

        if (appNames != null)
        {
            foreach (var raw in appNames)
            {
                var name = (raw ?? string.Empty).Trim();
                if (name.Length == 0) continue;
                foreach (var verb in CommandVerbs) Add(verb + " " + name);
            }
        }

        return phrases;
    }

    /// <summary>Removes speech tags like "[BLANK_AUDIO]" and extra whitespace.</summary>
    internal static string CleanTranscript(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return "";
        text = NoiseTagPattern.Replace(text, " ");
        text = Regex.Replace(text, @"\s{2,}", " ").Trim();
        return text;
    }

    /// <summary>
    /// True when the local transcript is trustworthy enough to act on without
    /// a cloud transcription round trip. Low-confidence free-form speech falls
    /// back to the single-call audio pipeline when a Gemini key is present.
    /// </summary>
    public static bool ShouldUseTranscript(LocalTranscript? transcript, bool hasGeminiKey, bool preferLocalOnly = false)
    {
        if (transcript == null || !transcript.Ok) return false;
        // With a non-Gemini vision endpoint there is no cloud transcription /
        // audio fallback: trust the local server or a confident local
        // transcript, but reject low-confidence recognizer hallucinations
        // (Windows dictation readily invents a long sentence from room noise).
        if (preferLocalOnly)
        {
            if (transcript.Source == "whisper-local") return true;
            if (transcript.Confidence >= 0.20) return true;
            var localDecision = CommandRouter.Route(transcript.Text, hasGeminiKey: false);
            return localDecision.Kind == RouteKind.Local;
        }
        if (transcript.Source == "whisper-local") return true;
        if (transcript.Confidence >= 0.55) return true;
        // A clear local command ("open notepad", "scroll down", ...) is safe to
        // run even when the recognizer's confidence is modest.
        var decision = CommandRouter.Route(transcript.Text, hasGeminiKey);
        return decision.Kind == RouteKind.Local;
    }
}
