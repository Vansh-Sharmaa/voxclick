using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace VoxClick.Windows;

public sealed record LyricWord(double StartSec, double EndSec, string Text, bool TrailingSpace = true);

public sealed record LyricLine(
    double StartSec,
    double EndSec,
    string Text,
    IReadOnlyList<LyricWord>? Words = null,
    bool IsInstrumental = false);

/// <summary>
/// Fetches, caches, and parses synced LRC lyrics via LRCLIB (no API key required)
/// with title/artist normalization and smooth playback timeline estimation.
/// </summary>
public static class LyricsService
{
    private const int CachePickVersion = 2;
    private const long EmptyCacheTtlSeconds = 3 * 24 * 3600;
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly Regex NoiseParenRegex = new(
        @"\s*[\(\[](?:official\s*(?:music\s*)?video|official\s*audio|lyric\s*video|lyrics?|audio|hd|4k|remaster(?:ed)?(?:\s*\d{4})?|feat\.?[^\)\]]*|ft\.?[^\)\]]*|explicit|live)[\)\]]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DashNoiseRegex = new(
        @"\s*-\s*(?:remaster(?:ed)?(?:\s*\d{4})?|radio\s*edit|single\s*version|album\s*version|official\s*(?:audio|video)|explicit)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LrcTagRegex = new(
        @"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]",
        RegexOptions.Compiled);

    private static readonly Regex InlineWordTagRegex = new(
        @"<(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?>",
        RegexOptions.Compiled);

    private static readonly Regex YrcLineRegex = new(
        @"^\[(\d+),(\d+)\](.+)$",
        RegexOptions.Compiled);

    private static readonly Regex YrcWordRegex = new(
        @"\((\d+),(\d+)(?:,\d+)?\)([^\(\)]*)",
        RegexOptions.Compiled);

    private static readonly Regex OffsetTagRegex = new(
        @"\[offset:\s*([+-]?\d+)\s*\]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] RejectVariants =
    {
        "karaoke", "instrumental", "tribute", "sped up", "slowed", "nightcore", "8d audio", "cover"
    };

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "VoxClick (https://github.com/Vansh-Sharmaa/voxclick)");
        return client;
    }

    public static string CleanTitle(string? raw)
    {
        var t = (raw ?? string.Empty).Trim();
        if (t.Length == 0) return string.Empty;
        t = NoiseParenRegex.Replace(t, string.Empty);
        t = DashNoiseRegex.Replace(t, string.Empty);
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    public static (string Title, string Artist) SplitVideoTitle(string? rawTitle, string? rawArtist)
    {
        var title = CleanTitle(rawTitle);
        var artist = (rawArtist ?? string.Empty).Trim();
        var sep = title.IndexOf(" - ", StringComparison.Ordinal);
        if (sep > 0 && sep + 3 < title.Length)
        {
            var left = title[..sep].Trim();
            var right = title[(sep + 3)..].Trim();
            if (string.IsNullOrEmpty(artist) ||
                artist.EndsWith("VEVO", StringComparison.OrdinalIgnoreCase) ||
                artist.EndsWith("Topic", StringComparison.OrdinalIgnoreCase) ||
                artist.Equals("YouTube", StringComparison.OrdinalIgnoreCase))
            {
                return (right, left);
            }
        }
        return (title, artist);
    }

    public static IReadOnlyList<LyricLine> ParseLrc(string? rawLrc)
    {
        if (string.IsNullOrWhiteSpace(rawLrc)) return Array.Empty<LyricLine>();

        var trimmed = rawLrc.TrimStart();
        if (trimmed.StartsWith("<", StringComparison.Ordinal) &&
            (trimmed.Contains("<tt", StringComparison.OrdinalIgnoreCase) || trimmed.Contains("<p ", StringComparison.OrdinalIgnoreCase)))
        {
            var ttml = ParseTtml(rawLrc);
            if (ttml.Count > 0) return FinalizeLines(ttml);
        }

        double offsetSec = 0;
        var offMatch = OffsetTagRegex.Match(rawLrc);
        if (offMatch.Success && double.TryParse(offMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var offMs))
        {
            offsetSec = offMs / 1000.0;
        }

        var rawEntries = new List<(double Start, double? ExplicitEnd, string Text, IReadOnlyList<LyricWord>? Words)>();
        foreach (var rawLine in rawLrc.Replace("\r", "").Split('\n'))
        {
            // YRC / QRC word-timed format: [startMs,durMs](wordStartMs,wordDurMs,0)word...
            var yrcMatch = YrcLineRegex.Match(rawLine);
            if (yrcMatch.Success &&
                double.TryParse(yrcMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lineMs) &&
                double.TryParse(yrcMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var durMs))
            {
                var lineStart = Math.Max(0, lineMs / 1000.0 - offsetSec);
                var lineEnd = lineStart + Math.Max(0.4, durMs / 1000.0);
                var body = yrcMatch.Groups[3].Value;
                var yWords = new List<LyricWord>();
                var sb = new StringBuilder();
                foreach (Match wm in YrcWordRegex.Matches(body))
                {
                    var wStart = Math.Max(0, double.Parse(wm.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0 - offsetSec);
                    var wDur = Math.Max(0.08, double.Parse(wm.Groups[2].Value, CultureInfo.InvariantCulture) / 1000.0);
                    var rawToken = wm.Groups[3].Value;
                    var trailingSpace = rawToken.EndsWith(" ", StringComparison.Ordinal);
                    var cleanToken = rawToken.Trim();
                    if (cleanToken.Length > 0)
                    {
                        yWords.Add(new LyricWord(wStart, wStart + wDur, cleanToken, trailingSpace));
                        sb.Append(cleanToken);
                        if (trailingSpace) sb.Append(' ');
                    }
                }
                var fullText = sb.ToString().Trim();
                if (fullText.Length == 0) fullText = "♪";
                rawEntries.Add((lineStart, lineEnd, fullText, yWords.Count > 0 ? yWords : null));
                continue;
            }

            var matches = LrcTagRegex.Matches(rawLine);
            if (matches.Count == 0) continue;

            var bodyAfterTags = LrcTagRegex.Replace(rawLine, string.Empty).Trim();
            var inlineMatches = InlineWordTagRegex.Matches(bodyAfterTags);

            if (inlineMatches.Count > 0)
            {
                var parsedWords = ParseEnhancedInlineWords(bodyAfterTags, inlineMatches, offsetSec);
                var plainText = InlineWordTagRegex.Replace(bodyAfterTags, string.Empty).Trim();
                if (plainText.Length == 0) plainText = "♪";

                foreach (Match m in matches)
                {
                    var t = ParseTimestampGroup(m, offsetSec);
                    rawEntries.Add((t, null, plainText, parsedWords.Count > 0 ? parsedWords : null));
                }
            }
            else
            {
                var text = bodyAfterTags.Length == 0 ? "♪" : bodyAfterTags;
                foreach (Match m in matches)
                {
                    var t = ParseTimestampGroup(m, offsetSec);
                    rawEntries.Add((t, null, text, null));
                }
            }
        }

        rawEntries.Sort((a, b) => a.Start.CompareTo(b.Start));
        return FinalizeLines(rawEntries);
    }

    private static double ParseTimestampGroup(Match m, double offsetSec)
    {
        var min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        double frac = 0;
        if (m.Groups[3].Success)
        {
            var fStr = m.Groups[3].Value;
            frac = int.Parse(fStr, CultureInfo.InvariantCulture) / Math.Pow(10, fStr.Length);
        }
        return Math.Max(0, min * 60.0 + sec + frac - offsetSec);
    }

    private static List<LyricWord> ParseEnhancedInlineWords(string body, MatchCollection inlineMatches, double offsetSec)
    {
        var tokens = new List<(double Time, string Text, bool TrailingSpace)>();
        for (var i = 0; i < inlineMatches.Count; i++)
        {
            var m = inlineMatches[i];
            var t = ParseTimestampGroup(m, offsetSec);
            var startIdx = m.Index + m.Length;
            var endIdx = i + 1 < inlineMatches.Count ? inlineMatches[i + 1].Index : body.Length;
            var slice = body[startIdx..endIdx];
            var trailing = slice.EndsWith(" ", StringComparison.Ordinal) || slice.EndsWith("\t", StringComparison.Ordinal);
            var clean = slice.Trim();
            if (clean.Length > 0)
            {
                tokens.Add((t, clean, trailing));
            }
        }

        var words = new List<LyricWord>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var start = tokens[i].Time;
            var end = i + 1 < tokens.Count ? Math.Max(start + 0.08, tokens[i + 1].Time) : start + 0.45;
            words.Add(new LyricWord(start, end, tokens[i].Text, tokens[i].TrailingSpace || i + 1 < tokens.Count));
        }
        return words;
    }

    private static List<(double Start, double? ExplicitEnd, string Text, IReadOnlyList<LyricWord>? Words)> ParseTtml(string xml)
    {
        var list = new List<(double, double?, string, IReadOnlyList<LyricWord>?)>();
        try
        {
            var doc = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            foreach (var p in doc.Descendants().Where(e => e.Name.LocalName.Equals("p", StringComparison.OrdinalIgnoreCase)))
            {
                var pBegin = ParseTtmlTime(p.Attribute("begin")?.Value);
                var pEnd = ParseTtmlTime(p.Attribute("end")?.Value);
                var words = new List<LyricWord>();
                var sb = new StringBuilder();

                foreach (var node in p.Nodes())
                {
                    if (node is XElement span && span.Name.LocalName.Equals("span", StringComparison.OrdinalIgnoreCase))
                    {
                        var sBegin = ParseTtmlTime(span.Attribute("begin")?.Value) ?? pBegin ?? 0;
                        var sEnd = ParseTtmlTime(span.Attribute("end")?.Value) ?? (sBegin + 0.35);
                        var raw = span.Value;
                        var trailing = raw.EndsWith(" ", StringComparison.Ordinal);
                        var clean = raw.Trim();
                        if (clean.Length > 0)
                        {
                            words.Add(new LyricWord(sBegin, Math.Max(sBegin + 0.06, sEnd), clean, trailing));
                            sb.Append(clean);
                            if (trailing) sb.Append(' ');
                        }
                    }
                    else if (node is XText txt)
                    {
                        sb.Append(txt.Value);
                    }
                }

                var fullText = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
                if (fullText.Length == 0) continue;
                var start = pBegin ?? (words.Count > 0 ? words[0].StartSec : 0);
                var end = pEnd ?? (words.Count > 0 ? words[^1].EndSec : start + 3.5);
                list.Add((start, end, fullText, words.Count > 0 ? words : null));
            }
        }
        catch { }
        return list;
    }

    private static double? ParseTtmlTime(string? val)
    {
        if (string.IsNullOrWhiteSpace(val)) return null;
        var s = val.Trim();
        if (s.EndsWith("ms", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(s[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
            return Math.Max(0, ms / 1000.0);
        if (s.EndsWith("s", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(s[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec))
            return Math.Max(0, sec);

        var parts = s.Split(':');
        if (parts.Length == 3 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var m) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s3))
            return Math.Max(0, h * 3600 + m * 60 + s3);
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var m2) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s2))
            return Math.Max(0, m2 * 60 + s2);
        return null;
    }

    private static IReadOnlyList<LyricLine> FinalizeLines(
        List<(double Start, double? ExplicitEnd, string Text, IReadOnlyList<LyricWord>? Words)> rawEntries)
    {
        if (rawEntries.Count == 0) return Array.Empty<LyricLine>();

        var result = new List<LyricLine>(rawEntries.Count);
        for (var i = 0; i < rawEntries.Count; i++)
        {
            var start = rawEntries[i].Start;
            var nextStart = i + 1 < rawEntries.Count ? rawEntries[i + 1].Start : start + 4.5;
            var end = rawEntries[i].ExplicitEnd ?? Math.Max(start + 0.4, nextStart);
            var text = rawEntries[i].Text;
            var isInstr = text == "♪" || text == "•••";

            IReadOnlyList<LyricWord>? words = rawEntries[i].Words;
            if (!isInstr && (words == null || words.Count == 0))
            {
                words = InterpolateWords(text, start, end);
            }

            result.Add(new LyricLine(start, end, text, words, isInstr));
        }
        return result;
    }

    public static bool IsInInstrumentalGap(IReadOnlyList<LyricLine> lines, int activeIdx, double posSec)
    {
        if (lines == null || lines.Count == 0) return false;
        if (activeIdx < 0) return lines[0].StartSec >= 4.0 && posSec >= 0.3;
        var cur = lines[activeIdx];
        if (cur.IsInstrumental) return true;
        if (activeIdx + 1 >= lines.Count) return false;
        var nextStart = lines[activeIdx + 1].StartSec;
        var sungEnd = cur.Words != null && cur.Words.Count > 0 ? cur.Words[^1].EndSec : Math.Min(cur.EndSec, cur.StartSec + 4.2);
        return (nextStart - sungEnd) >= 5.5 && posSec > sungEnd + 0.45 && posSec < nextStart - 0.35;
    }

    private static IReadOnlyList<LyricWord> InterpolateWords(string text, double startSec, double endSec)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return Array.Empty<LyricWord>();

        // Cap natural sung span so a huge interlude gap doesn't stretch the last line unnaturally
        var maxNaturalSpan = Math.Max(1.6, tokens.Length * 0.58);
        var span = Math.Min(Math.Max(0.45, endSec - startSec), maxNaturalSpan);

        var weights = new double[tokens.Length];
        double totalWeight = 0;
        for (var i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            var hasPunct = tok.EndsWith(',') || tok.EndsWith('.') || tok.EndsWith('!') || tok.EndsWith('?');
            var w = Math.Max(1.0, tok.Length * 0.85 + (hasPunct ? 1.3 : 0.0));
            weights[i] = w;
            totalWeight += w;
        }

        var words = new List<LyricWord>(tokens.Length);
        var cursor = startSec;
        for (var i = 0; i < tokens.Length; i++)
        {
            var dur = span * (weights[i] / totalWeight);
            var wEnd = cursor + Math.Max(0.08, dur);
            words.Add(new LyricWord(cursor, wEnd, tokens[i], i + 1 < tokens.Length));
            cursor = wEnd;
        }
        return words;
    }

    public static int ActiveLineIndex(IReadOnlyList<LyricLine> lines, double positionSec)
    {
        if (lines == null || lines.Count == 0) return -1;
        var lo = 0;
        var hi = lines.Count - 1;
        var best = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (lines[mid].StartSec <= positionSec)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return best;
    }

    public static double LineProgress(LyricLine line, double positionSec)
    {
        var span = Math.Max(0.35, line.EndSec - line.StartSec);
        return Math.Clamp((positionSec - line.StartSec) / span, 0.0, 1.0);
    }

    public static double WordProgress(LyricWord word, double positionSec)
    {
        if (positionSec <= word.StartSec) return 0.0;
        if (positionSec >= word.EndSec) return 1.0;
        var span = Math.Max(0.06, word.EndSec - word.StartSec);
        var t = Math.Clamp((positionSec - word.StartSec) / span, 0.0, 1.0);
        // Smoothstep-like gentle easing for fluid karaoke sweep
        return t * t * (3.0 - 2.0 * t);
    }

    public static int ActiveWordIndex(LyricLine line, double positionSec)
    {
        if (line.Words == null || line.Words.Count == 0) return -1;
        for (var i = 0; i < line.Words.Count; i++)
        {
            if (positionSec < line.Words[i].EndSec) return i;
        }
        return line.Words.Count - 1;
    }

    public static double EstimatePosition(NowPlayingInfo info, DateTimeOffset nowUtc)
    {
        var pos = Math.Max(0, info.PositionSeconds);
        if (info.IsPlaying && info.TimelineUpdatedAt.HasValue)
        {
            var elapsed = Math.Max(0, (nowUtc - info.TimelineUpdatedAt.Value.ToUniversalTime()).TotalSeconds);
            if (elapsed < 30.0)
            {
                pos += elapsed;
            }
        }
        if (info.DurationSeconds > 0)
        {
            pos = Math.Min(pos, info.DurationSeconds);
        }
        return pos;
    }

    public static async Task<string?> GetSyncedLrcAsync(
        string rawTitle,
        string rawArtist,
        string album,
        double durationSec,
        CancellationToken ct = default)
    {
        var (title, artist) = SplitVideoTitle(rawTitle, rawArtist);
        if (title.Length == 0) return null;

        var cachePath = CachePathFor(title, artist);
        var cached = TryReadCache(cachePath);
        if (cached.Hit)
        {
            return string.IsNullOrEmpty(cached.Lrc) ? null : cached.Lrc;
        }

        string? lrc = null;
        if (!string.IsNullOrEmpty(artist))
        {
            lrc = await TryGetExactAsync(title, artist, album, durationSec, ct);
        }
        if (string.IsNullOrEmpty(lrc))
        {
            lrc = await TrySearchNearestAsync(title, artist, durationSec, ct);
        }

        TryWriteCache(cachePath, lrc ?? string.Empty);
        return string.IsNullOrEmpty(lrc) ? null : lrc;
    }

    private static async Task<string?> TryGetExactAsync(string title, string artist, string album, double durationSec, CancellationToken ct)
    {
        try
        {
            var sb = new StringBuilder("https://lrclib.net/api/get?track_name=")
                .Append(Uri.EscapeDataString(title))
                .Append("&artist_name=")
                .Append(Uri.EscapeDataString(artist));
            if (!string.IsNullOrWhiteSpace(album))
                sb.Append("&album_name=").Append(Uri.EscapeDataString(album));
            if (durationSec > 1)
                sb.Append("&duration=").Append((int)Math.Round(durationSec));

            using var resp = await Http.GetAsync(sb.ToString(), ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return ExtractSynced(doc.RootElement);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> TrySearchNearestAsync(string title, string artist, double durationSec, CancellationToken ct)
    {
        try
        {
            var q = string.IsNullOrEmpty(artist) ? title : $"{artist} {title}";
            var url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

            string? bestLrc = null;
            var bestScore = double.MaxValue;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var lrc = ExtractSynced(item);
                if (string.IsNullOrEmpty(lrc)) continue;

                var trackName = item.TryGetProperty("trackName", out var tn) ? (tn.GetString() ?? "") : "";
                var lower = trackName.ToLowerInvariant();
                var rejected = false;
                foreach (var bad in RejectVariants)
                {
                    if (lower.Contains(bad) && !title.Contains(bad, StringComparison.OrdinalIgnoreCase))
                    {
                        rejected = true;
                        break;
                    }
                }
                if (rejected) continue;

                var itemDur = item.TryGetProperty("duration", out var dEl) && dEl.TryGetDouble(out var dVal) ? dVal : 0;
                var diff = durationSec > 1 && itemDur > 1 ? Math.Abs(durationSec - itemDur) : 0;
                if (diff < bestScore)
                {
                    bestScore = diff;
                    bestLrc = lrc;
                }
            }
            return bestLrc;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractSynced(JsonElement el)
    {
        if (el.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String)
        {
            var s = synced.GetString();
            if (!string.IsNullOrWhiteSpace(s)) return s;
        }
        return null;
    }

    private static string CachePathFor(string title, string artist)
    {
        var raw = $"{artist.ToLowerInvariant()}|{title.ToLowerInvariant()}";
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(raw));
        var hex = Convert.ToHexString(hash)[..20].ToLowerInvariant();
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxClick", "lyrics");
        return Path.Combine(dir, $"{hex}.json");
    }

    private static (bool Hit, string Lrc) TryReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return (false, string.Empty);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var pick = root.TryGetProperty("pick", out var p) ? p.GetInt32() : 0;
            if (pick < CachePickVersion) return (false, string.Empty);

            var lrc = root.TryGetProperty("lrc", out var l) ? (l.GetString() ?? string.Empty) : string.Empty;
            if (lrc.Length == 0 && root.TryGetProperty("checked", out var c) && c.TryGetInt64(out var ts))
            {
                var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts;
                if (age > EmptyCacheTtlSeconds) return (false, string.Empty);
            }
            return (true, lrc);
        }
        catch
        {
            return (false, string.Empty);
        }
    }

    private static void TryWriteCache(string path, string lrc)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var payload = JsonSerializer.Serialize(new
            {
                lrc,
                checked_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                @checked = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                pick = CachePickVersion,
            });
            File.WriteAllText(path, payload);
        }
        catch
        {
            // Cache write failures are non-fatal.
        }
    }
}
