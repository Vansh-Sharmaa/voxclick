using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Freefall.Windows;

/// <summary>
/// Azure Speech REST neural TTS with automatic script-matched voices. Returns
/// 24 kHz mono PCM16 for <see cref="VoicePlayer"/> and falls back to the local
/// Windows voice when no key/region is configured or the request fails.
/// </summary>
public sealed class AzureSpeech : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private static readonly Dictionary<string, string> LanguageVoices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "en-IN-NeerjaNeural",
        ["hi"] = "hi-IN-SwaraNeural",
        ["bn"] = "bn-IN-TanishaaNeural",
        ["gu"] = "gu-IN-DhwaniNeural",
        ["kn"] = "kn-IN-SapnaNeural",
        ["ml"] = "ml-IN-SobhanaNeural",
        ["mr"] = "mr-IN-AarohiNeural",
        ["ne"] = "hi-IN-SwaraNeural",
        ["or"] = "or-IN-SubhasiniNeural",
        ["pa"] = "pa-IN-OjasNeural",
        ["ta"] = "ta-IN-PallaviNeural",
        ["te"] = "te-IN-ShrutiNeural",
        ["ur"] = "ur-PK-UzmaNeural",
        ["ar"] = "ar-SA-ZariyahNeural",
        ["es"] = "es-ES-ElviraNeural",
        ["fr"] = "fr-FR-DeniseNeural",
        ["de"] = "de-DE-KatjaNeural",
        ["pt"] = "pt-BR-FranciscaNeural",
        ["ru"] = "ru-RU-SvetlanaNeural",
        ["ja"] = "ja-JP-NanamiNeural",
        ["ko"] = "ko-KR-SunHiNeural",
        ["zh"] = "zh-CN-XiaoxiaoNeural",
    };

    private static readonly (int Start, int End, string Voice)[] ScriptRanges =
    {
        (0x0900, 0x097F, "hi-IN-SwaraNeural"),
        (0x0980, 0x09FF, "bn-IN-TanishaaNeural"),
        (0x0A00, 0x0A7F, "pa-IN-OjasNeural"),
        (0x0A80, 0x0AFF, "gu-IN-DhwaniNeural"),
        (0x0B80, 0x0BFF, "ta-IN-PallaviNeural"),
        (0x0C00, 0x0C7F, "te-IN-ShrutiNeural"),
        (0x0C80, 0x0CFF, "kn-IN-SapnaNeural"),
        (0x0D00, 0x0D7F, "ml-IN-SobhanaNeural"),
        (0x0600, 0x06FF, "ar-SA-ZariyahNeural"),
        (0x0400, 0x04FF, "ru-RU-SvetlanaNeural"),
        (0x3040, 0x30FF, "ja-JP-NanamiNeural"),
        (0xAC00, 0xD7AF, "ko-KR-SunHiNeural"),
        (0x4E00, 0x9FFF, "zh-CN-XiaoxiaoNeural"),
    };

    private readonly Func<byte[], Task> _play;
    private readonly Func<string> _key;
    private readonly Func<string> _region;
    private readonly Action<string>? _fallback;
    private readonly object _gate = new();
    private readonly Queue<(string Text, double Rate, string? Language)> _lines = new();
    private CancellationTokenSource? _currentCts;
    private bool _draining;
    private bool _disposed;

    public AzureSpeech(
        Func<byte[], Task> play,
        Func<string> key,
        Func<string> region,
        Action<string>? fallback = null)
    {
        _play = play;
        _key = key;
        _region = region;
        _fallback = fallback;
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_key()) && !string.IsNullOrWhiteSpace(_region());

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

    public string? LastError { get; private set; }

    public void Speak(string text, double rate, string? language = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) return;
        lock (_gate)
        {
            _lines.Enqueue((text, rate, language));
            if (_draining) return;
            _draining = true;
        }
        _ = DrainAsync();
    }

    public void Stop()
    {
        lock (_gate)
        {
            _lines.Clear();
            try { _currentCts?.Cancel(); } catch { }
        }
    }

    public static string VoiceFor(string text, string? languageHint = null)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var ch in text ?? "")
        {
            var code = (int)ch;
            if (code < 0x0400) continue;
            foreach (var (start, end, voice) in ScriptRanges)
            {
                if (code < start || code > end) continue;
                counts[voice] = counts.TryGetValue(voice, out var count) ? count + 1 : 1;
                break;
            }
        }

        var best = "";
        var bestCount = 0;
        foreach (var (voice, count) in counts)
        {
            if (count > bestCount)
            {
                best = voice;
                bestCount = count;
            }
        }
        if (bestCount > 0) return best;

        var hint = (languageHint ?? "").Trim().ToLowerInvariant();
        if (hint.Contains('-')) hint = hint.Split('-')[0];
        if (hint.Length > 0 && LanguageVoices.TryGetValue(hint, out var mapped)) return mapped;
        return "en-IN-NeerjaNeural";
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            (string Text, double Rate, string? Language) line;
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
                var key = _key().Trim();
                var region = _region().Trim();
                if (key.Length == 0 || region.Length == 0)
                {
                    _fallback?.Invoke(line.Text);
                    continue;
                }

                var sentences = SpeechText.SplitSentences(SpeechText.Clean(line.Text));
                var played = false;
                foreach (var sentence in sentences)
                {
                    if (cts.IsCancellationRequested) break;
                    if (string.IsNullOrWhiteSpace(sentence)) continue;
                    var pcm = await SynthesizeAsync(sentence, line.Rate, line.Language, key, region, cts.Token)
                        .ConfigureAwait(false);
                    if (cts.IsCancellationRequested) break;
                    if (pcm.Length == 0) continue;
                    played = true;
                    await _play(pcm).ConfigureAwait(false);
                }

                if (!played && !cts.IsCancellationRequested)
                {
                    _fallback?.Invoke(line.Text);
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped by the user or a newer reply.
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                StartupLog.Write("azure speak failed", ex);
                if (!cts.IsCancellationRequested) _fallback?.Invoke(line.Text);
            }
        }
    }

    private static async Task<byte[]> SynthesizeAsync(
        string text,
        double rate,
        string? language,
        string key,
        string region,
        CancellationToken token)
    {
        var voice = VoiceFor(text, language);
        var lang = LanguageOf(voice);
        var body = EscapeXml(text);
        var percent = (int)Math.Round((rate - 0.5) * 100);
        percent = Math.Clamp(percent, -50, 100);
        if (percent != 0)
        {
            var sign = percent > 0 ? "+" : "";
            body = $"<prosody rate=\"{sign}{percent}%\">{body}</prosody>";
        }

        var ssml = $"<speak version='1.0' xml:lang='{lang}'><voice name='{voice}'>{body}</voice></speak>";
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://{region}.tts.speech.microsoft.com/cognitiveservices/v1");
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", key);
        request.Headers.TryAddWithoutValidation("X-Microsoft-OutputFormat", "riff-24khz-16bit-mono-pcm");
        request.Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml");

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            throw new InvalidOperationException($"Azure speech {(int)response.StatusCode}: {detail}");
        }

        var audio = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        return StripWavHeader(audio);
    }

    private static string LanguageOf(string voice)
    {
        var parts = voice.Split('-');
        return parts.Length >= 2 ? parts[0] + "-" + parts[1] : "en-IN";
    }

    private static string EscapeXml(string text) =>
        text.Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&apos;");

    private static byte[] StripWavHeader(byte[] data)
    {
        if (data.Length < 44
            || data[0] != (byte)'R' || data[1] != (byte)'I' || data[2] != (byte)'F' || data[3] != (byte)'F'
            || data[8] != (byte)'W' || data[9] != (byte)'A' || data[10] != (byte)'V' || data[11] != (byte)'E')
        {
            return data;
        }

        var pos = 12;
        while (pos + 8 <= data.Length)
        {
            var id = Encoding.ASCII.GetString(data, pos, 4);
            var size = BitConverter.ToInt32(data, pos + 4);
            if (id == "data")
            {
                var start = pos + 8;
                var length = size > 0 && start + size <= data.Length ? size : data.Length - start;
                var pcm = new byte[length];
                Buffer.BlockCopy(data, start, pcm, 0, length);
                return pcm;
            }
            if (size < 0) break;
            pos += 8 + size + (size % 2);
        }
        return data;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
