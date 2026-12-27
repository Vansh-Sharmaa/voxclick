using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KokoroSharp;
using KokoroSharp.Core;
using KokoroSharp.Processing;

namespace VoxClick.Windows;

/// <summary>
/// Turns a reply into speakable sentences: strips markdown and links the model
/// sometimes writes, then splits at sentence ends so the first sentence can
/// play while the next one is still being synthesized.
/// </summary>
public static class SpeechText
{
    public const int MaxSentenceChars = 240;

    private static readonly Regex CodeBlock = new(@"```[\s\S]*?```", RegexOptions.Compiled);
    private static readonly Regex Link = new(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);
    private static readonly Regex Url = new(@"\bhttps?://\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InlineCode = new(@"`([^`]*)`", RegexOptions.Compiled);
    private static readonly Regex Heading = new(@"(?m)^\s*#{1,6}\s*", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"(?m)^\s*(?:[-*•]|\d+[.)])\s+", RegexOptions.Compiled);
    private static readonly Regex Bold = new(@"(\*\*|__)(.*?)\1", RegexOptions.Compiled);
    private static readonly Regex Italic = new(@"(?<![\w*])\*(?!\s)([^*\n]+)\*", RegexOptions.Compiled);
    private static readonly Regex White = new(@"\s+", RegexOptions.Compiled);
    // A spaced dash is a written separator ("Done - opened"), not something to read out.
    private static readonly Regex DashSeparator = new(@"(?<=\S)\s+[–—-]\s+(?=\S)", RegexOptions.Compiled);

    /// <summary>Plain spoken text: no code fences, links, bullets or emphasis.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var value = CodeBlock.Replace(text, " ");
        value = Link.Replace(value, "$1");
        value = Url.Replace(value, "the link");
        value = InlineCode.Replace(value, "$1");
        value = Heading.Replace(value, "");
        value = Bullet.Replace(value, "");
        value = Bold.Replace(value, "$2");
        value = Italic.Replace(value, "$1");
        value = value
            .Replace("|", ", ")
            .Replace("→", " to ")
            .Replace("•", " ");
        value = DashSeparator.Replace(value, " ");
        return White.Replace(value, " ").Trim();
    }

    /// <summary>
    /// Sentences of a reply, in order. Ellipses and repeated punctuation stay
    /// together. Decimals such as "3.5" do not split. Very long sentences are
    /// cut at a comma or space near <see cref="MaxSentenceChars"/>.
    /// </summary>
    public static List<string> SplitSentences(string? text)
    {
        var result = new List<string>();
        var clean = Clean(text);
        if (clean.Length == 0) return result;

        var start = 0;
        for (var i = 0; i < clean.Length; i++)
        {
            var c = clean[i];
            if (c != '.' && c != '!' && c != '?' && c != '…') continue;
            var end = i + 1;
            while (end < clean.Length && "\"'”’".IndexOf(clean[end]) >= 0) end++;
            var next = end < clean.Length ? clean[end] : ' ';
            if (!char.IsWhiteSpace(next)) continue;
            // "3.5" is not the end of a sentence.
            if (c == '.' && i > 0 && i + 1 < clean.Length && char.IsDigit(clean[i - 1]) && char.IsDigit(clean[i + 1]))
            {
                continue;
            }
            AddChunk(result, clean[start..end]);
            start = end;
            i = end - 1;
        }
        if (start < clean.Length) AddChunk(result, clean[start..]);
        return result;
    }

    private static void AddChunk(List<string> result, string raw)
    {
        var chunk = raw.Trim();
        if (chunk.Length == 0) return;
        while (chunk.Length > MaxSentenceChars)
        {
            var limit = MaxSentenceChars;
            var cut = chunk.LastIndexOfAny(new[] { ',', ';', ':', ' ' }, limit);
            if (cut < 40) cut = limit;
            var head = chunk[..(cut + 1)].Trim();
            if (head.Length > 0) result.Add(head);
            chunk = chunk[(cut + 1)..].Trim();
        }
        if (chunk.Length > 0) result.Add(chunk);
    }

    /// <summary>Maximum length of the fast lead clause.</summary>
    public const int MaxLeadClauseChars = 70;
    private const int MinLeadClauseChars = 4;
    public const int SoftLeadClauseChars = 35;

    /// <summary>
    /// Splits a short lead clause off the front of a sentence so the first audio
    /// can start before a long sentence finishes synthesizing. Prefers the first
    /// comma / semicolon / colon within <see cref="MaxLeadClauseChars"/>, else
    /// the nearest word boundary around <see cref="SoftLeadClauseChars"/>.
    /// Returns (lead, rest); when the sentence is already short or has no clean
    /// break the whole sentence is the lead and rest is empty.
    /// </summary>
    public static (string Lead, string Tail) SplitFirstClause(string? sentence)
    {
        var s = (sentence ?? string.Empty).Trim();
        if (s.Length <= SoftLeadClauseChars) return (s, string.Empty);

        var window = Math.Min(s.Length, MaxLeadClauseChars);
        var sep = -1;
        for (var i = MinLeadClauseChars; i < window; i++)
        {
            if (s[i] is ',' or ';' or ':')
            {
                sep = i;
                break;
            }
        }
        int cut;
        if (sep >= 0)
        {
            cut = sep + 1; // keep the punctuation so Kokoro keeps natural prosody
        }
        else
        {
            cut = s.LastIndexOf(' ', SoftLeadClauseChars);
            if (cut < MinLeadClauseChars) return (s, string.Empty);
        }

        var lead = s[..cut].Trim();
        var tail = s[cut..].Trim();
        if (lead.Length < MinLeadClauseChars || tail.Length < MinLeadClauseChars)
            return (s, string.Empty);
        return (lead, tail);
    }
}

/// <summary>
/// Natural on-device voice: Kokoro-82M through KokoroSharp (ONNX on the CPU).
/// A reply is split into sentences, synthesized one by one and handed as
/// 24 kHz mono PCM16 to the shared <see cref="VoicePlayer"/> (the same player
/// Live mode uses), so the first sentence starts before the whole reply is
/// ready. The first sentence also yields a short lead clause first, so the very
/// first audio starts before a long sentence finishes synthesizing. The model
/// (about 325 MB) downloads once into the app data folder.
/// </summary>
public sealed class KokoroSpeech : IDisposable
{
    public const string DefaultVoiceId = "af_heart";
    public const string ModelFileName = "kokoro.onnx";
    private const string ModelUrl =
        "https://github.com/Lyrcaxis/KokoroSharpBinaries/releases/download/v2.0.0/kokoro.onnx";

    /// <summary>Kokoro voices offered in Settings, with a short description.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Voices = new (string Id, string Label)[]
    {
        ("af_heart", "Heart — US female, warm"),
        ("af_bella", "Bella — US female, bright"),
        ("af_nicole", "Nicole — US female, soft"),
        ("af_sarah", "Sarah — US female, clear"),
        ("af_sky", "Sky — US female, light"),
        ("af_nova", "Nova — US female, friendly"),
        ("af_alloy", "Alloy — US female, neutral"),
        ("am_adam", "Adam — US male, calm"),
        ("am_michael", "Michael — US male, warm"),
        ("am_onyx", "Onyx — US male, deep"),
        ("am_puck", "Puck — US male, upbeat"),
        ("am_echo", "Echo — US male"),
        ("bf_emma", "Emma — UK female"),
        ("bf_isabella", "Isabella — UK female"),
        ("bm_george", "George — UK male"),
        ("bm_lewis", "Lewis — UK male"),
    };

    // Old Settings stored the OpenAI voice names; map them to the nearest Kokoro voice.
    private static readonly Dictionary<string, string> LegacyVoiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System Default"] = DefaultVoiceId,
        ["Alloy"] = "af_alloy",
        ["Echo"] = "am_echo",
        ["Fable"] = "bm_george",
        ["Onyx"] = "am_onyx",
        ["Nova"] = "af_nova",
        ["Shimmer"] = "af_sky",
    };

    /// <summary>A valid Kokoro voice id for any saved value (old names included).</summary>
    public static string NormalizeVoice(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return DefaultVoiceId;
        var trimmed = name.Trim();
        if (LegacyVoiceNames.TryGetValue(trimmed, out var legacy)) return legacy;
        var known = Voices.FirstOrDefault(v => string.Equals(v.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        return known.Id ?? DefaultVoiceId;
    }

    /// <summary>Settings rate (0.5 = normal) as a Kokoro speed factor.</summary>
    public static float SpeedFromRate(double rate)
    {
        var normal = Math.Pow(2, (Math.Clamp(rate, 0.25, 2.0) - 0.5) * 2);
        return (float)Math.Clamp(normal, 0.6, 1.8);
    }

    private readonly Func<byte[], Task> _play;
    private readonly Func<string> _voiceId;
    private readonly Func<double> _rate;
    private readonly Action<string>? _fallback;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    private KokoroWavSynthesizer? _synth;
    private CancellationTokenSource? _currentCts;
    private bool _draining;
    private bool _disposed;

    /// <param name="play">Queues one PCM16 24 kHz mono chunk for playback.</param>
    /// <param name="voiceId">Current voice setting (any saved form).</param>
    /// <param name="rate">Current speech rate setting (0.5 = normal).</param>
    /// <param name="fallback">Speaks a line with the old voice when Kokoro cannot start.</param>
    public KokoroSpeech(
        Func<byte[], Task> play,
        Func<string> voiceId,
        Func<double> rate,
        Action<string>? fallback = null)
    {
        _play = play;
        _voiceId = voiceId;
        _rate = rate;
        _fallback = fallback;
    }

    /// <summary>The model is loaded and ready to synthesize.</summary>
    public bool IsReady => _synth != null;

    /// <summary>A line is queued or being synthesized or played.</summary>
    public bool IsSpeaking
    {
        get
        {
            lock (_gate)
            {
                return _draining;
            }
        }
    }

    /// <summary>Why the last load or synthesis failed, or null.</summary>
    public string? LastError { get; private set; }

    public string ModelPath => Path.Combine(AppPaths.DataDirectory, ModelFileName);

    /// <summary>
    /// Loads the model, downloading it to the app data folder on first use.
    /// Safe to call from several places at once; the work happens once.
    /// </summary>
    public async Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken token = default)
    {
        if (_synth != null) return true;
        await _loadGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_synth != null) return true;
            var path = ModelPath;
            if (!File.Exists(path))
            {
                await DownloadModelAsync(path, progress, token).ConfigureAwait(false);
            }
            StartupLog.Write("kokoro load");
            var synth = await Task.Run(() => KokoroWavSynthesizer.LoadModel(path), token).ConfigureAwait(false);
            LoadVoices();
            _synth = synth;
            LastError = null;
            StartupLog.Write("kokoro ready");
            return true;
        }
        catch (OperationCanceledException)
        {
            LastError = "cancelled";
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            StartupLog.Write("kokoro load failed", ex);
            return false;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>Queues a reply. Lines play in order; the first sentence starts as soon as it is ready.</summary>
    public void Speak(string text)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) return;
        lock (_gate)
        {
            _lines.Enqueue(text);
            if (_draining) return;
            _draining = true;
        }
        _ = DrainAsync();
    }

    /// <summary>Drops queued lines and stops the current one at the next sentence boundary.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _lines.Clear();
            try { _currentCts?.Cancel(); } catch { }
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            string line;
            CancellationTokenSource cts;
            lock (_gate)
            {
                if (_lines.Count == 0)
                {
                    _draining = false;
                    _currentCts?.Dispose();
                    _currentCts = null;
                    return;
                }
                line = _lines.Dequeue();
                _currentCts?.Dispose();
                cts = new CancellationTokenSource();
                _currentCts = cts;
            }

            try
            {
                if (!await EnsureReadyAsync(null, cts.Token).ConfigureAwait(false))
                {
                    // Offline or a broken model: keep replies audible with the old voice.
                    if (!cts.IsCancellationRequested) _fallback?.Invoke(line);
                    continue;
                }

                var synth = _synth;
                if (synth == null) continue;
                var voice = ResolveVoice(_voiceId());
                var sentences = SpeechText.SplitSentences(line);
                var first = true;
                foreach (var sentence in sentences)
                {
                    if (cts.IsCancellationRequested) break;
                    var config = new KokoroTTSPipelineConfig { Speed = SpeedFromRate(_rate()) };
                    // On the first sentence, cut a short lead clause so the first
                    // audio starts before a long sentence finishes synthesizing.
                    // _play only enqueues PCM, so synthesis of the next chunk
                    // overlaps playback of this one without concurrent inference
                    // on the single ONNX session.
                    var chunks = first ? LeadChunks(sentence) : new[] { sentence };
                    first = false;
                    foreach (var chunk in chunks)
                    {
                        if (cts.IsCancellationRequested) break;
                        var pcm = await synth.SynthesizeAsync(chunk, voice, config).ConfigureAwait(false);
                        if (cts.IsCancellationRequested) break;
                        if (pcm.Length == 0) continue;
                        await _play(pcm).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped by the user.
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                StartupLog.Write("kokoro speak failed", ex);
            }
        }
    }

    private static string[] LeadChunks(string sentence)
    {
        var (lead, tail) = SpeechText.SplitFirstClause(sentence);
        return tail.Length > 0 ? new[] { lead, tail } : new[] { sentence };
    }

    private static KokoroVoice ResolveVoice(string? id)
    {
        var wanted = NormalizeVoice(id);
        try
        {
            return KokoroVoiceManager.GetVoice(wanted)
                ?? KokoroVoiceManager.Voices.First();
        }
        catch
        {
            return KokoroVoiceManager.Voices.First();
        }
    }

    private static void LoadVoices()
    {
        if (KokoroVoiceManager.Voices.Count > 0) return;
        foreach (var dir in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "voices"),
                     Path.Combine(Environment.CurrentDirectory, "voices"),
                 })
        {
            if (!Directory.Exists(dir)) continue;
            KokoroVoiceManager.LoadVoicesFromPath(dir);
            if (KokoroVoiceManager.Voices.Count > 0) return;
        }
    }

    private static async Task DownloadModelAsync(string destination, IProgress<double>? progress, CancellationToken token)
    {
        var dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var part = destination + ".part";
        StartupLog.Write("kokoro download start");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var response = await http
            .GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            var buffer = new byte[1 << 16];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
            await output.FlushAsync(token).ConfigureAwait(false);
        }
        File.Move(part, destination, overwrite: true);
        StartupLog.Write("kokoro download done");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _synth?.Dispose(); } catch { }
        _synth = null;
    }
}
