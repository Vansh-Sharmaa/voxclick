using System;
using System.Collections.Generic;
using System.IO;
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
                    await SynthesizeStreamAsync(
                        sentence,
                        line.Rate,
                        line.Language,
                        key,
                        region,
                        async pcm =>
                        {
                            if (cts.IsCancellationRequested) return;
                            played = true;
                            await _play(pcm).ConfigureAwait(false);
                        },
                        cts.Token).ConfigureAwait(false);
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

    private static async Task SynthesizeStreamAsync(
        string text,
        double rate,
        string? language,
        string key,
        string region,
        Func<byte[], Task> onPcm,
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

        // ResponseHeadersRead lets audio start flowing before the full sentence
        // body is downloaded; the WAV container is parsed chunk by chunk.
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            throw new InvalidOperationException($"Azure speech {(int)response.StatusCode}: {detail}");
        }

        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var reader = new WavPcmStreamReader();
        var buffer = new byte[8192];
        byte[]? pending = null;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
            if (read <= 0) break;
            var pcm = reader.Feed(buffer, 0, read);
            if (pcm.Length == 0) continue;

            byte[] aligned;
            if (pending != null)
            {
                aligned = new byte[pending.Length + pcm.Length];
                Buffer.BlockCopy(pending, 0, aligned, 0, pending.Length);
                Buffer.BlockCopy(pcm, 0, aligned, pending.Length, pcm.Length);
                pending = null;
            }
            else
            {
                aligned = pcm;
            }
            if ((aligned.Length & 1) != 0)
            {
                pending = new[] { aligned[^1] };
                Array.Resize(ref aligned, aligned.Length - 1);
            }
            if (aligned.Length > 0)
            {
                await onPcm(aligned).ConfigureAwait(false);
            }
        }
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

/// <summary>
/// Incremental RIFF/WAVE reader: strips the container and emits PCM payload
/// bytes as network chunks arrive, so the first audio plays before the whole
/// response has downloaded. Non-WAV input is passed through untouched.
/// </summary>
public sealed class WavPcmStreamReader
{
    private const int StateRiff = 0;
    private const int StateChunk = 1;
    private const int StateSkip = 2;
    private const int StateData = 3;
    private const int StateRaw = 4;
    private const int StateEnd = 5;

    private readonly List<byte> _header = new();
    private int _state = StateRiff;
    private long _skipRemaining;
    private long _dataRemaining;

    public bool SawDataChunk { get; private set; }

    public byte[] Feed(byte[]? data) => Feed(data, 0, data?.Length ?? 0);

    public byte[] Feed(byte[]? data, int offset, int count)
    {
        if (data == null || count <= 0) return Array.Empty<byte>();
        if (_state == StateRaw) return Copy(data, offset, count);
        if (_state == StateEnd) return Array.Empty<byte>();

        var output = new MemoryStream(count);
        var pos = offset;
        var end = offset + count;

        while (pos < end)
        {
            if (_state == StateRaw)
            {
                output.Write(data, pos, end - pos);
                break;
            }
            if (_state == StateEnd) break;

            if (_state == StateSkip)
            {
                var skip = (int)Math.Min(end - pos, _skipRemaining);
                pos += skip;
                _skipRemaining -= skip;
                if (_skipRemaining > 0) break;
                _state = StateChunk;
                continue;
            }

            if (_state == StateData)
            {
                var available = end - pos;
                var take = _dataRemaining < 0 ? available : (int)Math.Min(available, _dataRemaining);
                if (take > 0)
                {
                    output.Write(data, pos, take);
                    pos += take;
                    if (_dataRemaining >= 0) _dataRemaining -= take;
                }
                if (_dataRemaining == 0)
                {
                    _state = StateEnd;
                    break;
                }
                if (take == 0) break;
                continue;
            }

            if (_state == StateRiff)
            {
                AppendHeader(data, ref pos, end, 12);
                if (_header.Count < 12) break;
                var header = _header.ToArray();
                _header.Clear();
                if (!IsRiffWave(header))
                {
                    output.Write(header, 0, header.Length);
                    _state = StateRaw;
                    continue;
                }
                _state = StateChunk;
                continue;
            }

            // StateChunk: 8-byte chunk id + little-endian size.
            AppendHeader(data, ref pos, end, 8);
            if (_header.Count < 8) break;
            var chunkHeader = _header.ToArray();
            _header.Clear();
            var id = Encoding.ASCII.GetString(chunkHeader, 0, 4);
            var size = BitConverter.ToInt32(chunkHeader, 4);
            if (id == "data")
            {
                SawDataChunk = true;
                _dataRemaining = size > 0 ? size : -1; // 0 / negative: stream until EOF
                _state = StateData;
            }
            else if (size > 0)
            {
                _skipRemaining = size + (size & 1); // RIFF chunks are word-aligned
                _state = StateSkip;
            }
        }

        return output.Length == 0 ? Array.Empty<byte>() : output.ToArray();
    }

    private void AppendHeader(byte[] data, ref int pos, int end, int need)
    {
        var take = Math.Min(need - _header.Count, end - pos);
        for (var i = 0; i < take; i++) _header.Add(data[pos + i]);
        pos += take;
    }

    private static bool IsRiffWave(byte[] header) =>
        header.Length >= 12 &&
        header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F' &&
        header[8] == (byte)'W' && header[9] == (byte)'A' && header[10] == (byte)'V' && header[11] == (byte)'E';

    private static byte[] Copy(byte[] data, int offset, int count)
    {
        var result = new byte[count];
        Buffer.BlockCopy(data, offset, result, 0, count);
        return result;
    }
}
