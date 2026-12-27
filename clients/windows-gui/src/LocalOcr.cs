using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace VoxClick.Windows;

/// <summary>A single OCR word in physical screen coordinates.</summary>
public sealed class OcrWordBox
{
    public string Text { get; init; } = "";
    public int Left { get; init; }
    public int Top { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

/// <summary>One OCR line with its bounding box in physical screen coordinates.</summary>
public sealed class OcrLineResult
{
    public string Text { get; init; } = "";
    public int Left { get; init; }
    public int Top { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int FirstWordX { get; init; }
    public int FirstWordY { get; init; }
    public IReadOnlyList<OcrWordBox> Words { get; init; } = Array.Empty<OcrWordBox>();
}

/// <summary>A located on-screen text target and how confident the local matcher is.</summary>
public sealed class OcrMatch
{
    public string Text { get; init; } = "";
    public double Confidence { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Left { get; init; }
    public int Top { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Area => Width * Height;
}

/// <summary>
/// Pre-warmed local pointing/OCR fast path (Windows.Media.Ocr). Screen text is
/// recognized on-device with zero network calls; a match scoring at or above
/// <see cref="ClickConfidence"/> (0.78) clicks immediately instead of waiting
/// for a vision-model round trip, and lower-confidence results hand off to the
/// model. The OCR engine is created once and reused.
/// </summary>
public static class LocalOcr
{
    /// <summary>Matches at or above this confidence are clicked locally.</summary>
    public const double ClickConfidence = 0.78;

    private static readonly object Gate = new();
    private static OcrEngine? _engine;
    private static bool _engineTried;
    private static bool _prewarmed;

    private static OcrEngine? Engine
    {
        get
        {
            lock (Gate)
            {
                if (_engineTried) return _engine;
                _engineTried = true;
                try { _engine = OcrEngine.TryCreateFromUserProfileLanguages(); }
                catch { _engine = null; }
                return _engine;
            }
        }
    }

    /// <summary>Creates the OCR engine in the background so the first click avoids setup cost.</summary>
    public static void Prewarm()
    {
        lock (Gate)
        {
            if (_prewarmed) return;
            _prewarmed = true;
        }
        _ = Task.Run(() => { _ = Engine; });
    }

    /// <summary>
    /// Similarity of a spoken/typed label to a piece of recognized text,
    /// 0..1. Exact normalized matches score 1.0, token-boundary prefixes 0.94,
    /// token-boundary mentions 0.88, and typo-tolerant fuzzy matches score by
    /// Levenshtein similarity. Scores below <see cref="ClickConfidence"/> are
    /// rejected (0) so weak matches fall through to the vision model.
    /// </summary>
    public static double Score(string? label, string? text)
    {
        var l = Normalize(label);
        var t = Normalize(text);
        if (l.Length == 0 || t.Length == 0) return 0;

        if (l == t) return 1.0;
        if (t.StartsWith(l + " ", StringComparison.Ordinal) ||
            t.EndsWith(" " + l, StringComparison.Ordinal))
        {
            return 0.94;
        }
        if (t.Contains(" " + l + " ", StringComparison.Ordinal))
        {
            return 0.88;
        }

        var labelTokens = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var textTokens = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (labelTokens.Length > 1)
        {
            var hits = labelTokens.Count(tok => textTokens.Any(x => TokenMatches(tok, x)));
            if (hits > 0)
            {
                var ratio = hits / (double)labelTokens.Length;
                var overlapScore = 0.55 + 0.42 * ratio;
                return overlapScore >= ClickConfidence ? overlapScore : 0;
            }
        }

        var whole = IsExtension(l, t)
            ? 0
            : 1.0 - Levenshtein(l, t) / (double)Math.Max(l.Length, t.Length);
        var bestWord = 0.0;
        foreach (var word in textTokens)
        {
            // "Save" must not click a "Saved"/"Saving" status label on a fuzzy hit.
            if (IsExtension(l, word)) continue;
            var sim = 1.0 - Levenshtein(l, word) / (double)Math.Max(l.Length, word.Length);
            if (sim > bestWord) bestWord = sim;
        }
        var fuzzy = Math.Max(whole, bestWord);
        return fuzzy >= ClickConfidence ? fuzzy : 0;
    }

    private static bool TokenMatches(string labelToken, string textToken)
    {
        if (labelToken == textToken) return true;
        if (IsExtension(labelToken, textToken) || IsExtension(textToken, labelToken)) return false;
        if (labelToken.Length < 4 || textToken.Length < 4) return false;
        var maxLen = Math.Max(labelToken.Length, textToken.Length);
        var distance = Levenshtein(labelToken, textToken);
        return distance <= 1 || (maxLen >= 8 && distance <= 2);
    }

    private static bool IsExtension(string shorter, string longer) =>
        shorter.Length >= 3 &&
        longer.Length > shorter.Length &&
        longer.StartsWith(shorter, StringComparison.Ordinal);

    /// <summary>Recognizes all screen lines inside <paramref name="bounds"/> (physical pixels).</summary>
    public static async Task<List<OcrLineResult>> RecognizeLinesAsync(RectInt32 bounds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var results = new List<OcrLineResult>();
        var engine = Engine;
        if (engine == null || bounds.Width <= 0 || bounds.Height <= 0) return results;

        var (result, scale) = await RecognizeRawAsync(engine, bounds, token).ConfigureAwait(false);
        if (result == null) return results;
        if (scale <= 0) scale = 1;

        foreach (var line in result.Lines)
        {
            token.ThrowIfCancellationRequested();
            var words = new List<OcrWordBox>();
            var left = int.MaxValue;
            var top = int.MaxValue;
            var right = 0;
            var bottom = 0;
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                var box = MapOcrRectToScreen(bounds.X, bounds.Y, scale, word.Text, r.X, r.Y, r.Width, r.Height);
                words.Add(box);
                if (box.Left < left) left = box.Left;
                if (box.Top < top) top = box.Top;
                if (box.Left + box.Width > right) right = box.Left + box.Width;
                if (box.Top + box.Height > bottom) bottom = box.Top + box.Height;
            }
            if (words.Count == 0) continue;

            var first = words[0];
            results.Add(new OcrLineResult
            {
                Text = line.Text ?? string.Empty,
                Left = left,
                Top = top,
                Width = right - left,
                Height = bottom - top,
                FirstWordX = first.Left + first.Width / 2,
                FirstWordY = first.Top + first.Height / 2,
                Words = words,
            });
        }

        return results;
    }

    /// <summary>
    /// Finds the best on-screen match for a label with confidence at or above
    /// <paramref name="minConfidence"/>. Returns null when nothing matches well
    /// enough, so the caller can hand off to the vision model.
    /// </summary>
    public static async Task<OcrMatch?> TryFindAsync(
        string? label,
        RectInt32 bounds,
        CancellationToken token = default,
        double minConfidence = ClickConfidence)
    {
        token.ThrowIfCancellationRequested();
        var wanted = UiaMatch.NormalizeLabel(label);
        if (wanted.Length == 0) return null;

        var lines = await RecognizeLinesAsync(bounds, token).ConfigureAwait(false);
        if (lines.Count == 0) return null;

        OcrMatch? best = null;
        void Consider(OcrMatch candidate)
        {
            if (candidate.Confidence < minConfidence) return;
            if (best == null ||
                candidate.Confidence > best.Confidence + 0.0001 ||
                (Math.Abs(candidate.Confidence - best.Confidence) <= 0.0001 && candidate.Area < best.Area))
            {
                best = candidate;
            }
        }

        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            var lineScore = Score(wanted, line.Text);
            if (lineScore >= minConfidence && line.Words.Count > 0)
            {
                Consider(new OcrMatch
                {
                    Text = line.Text,
                    Confidence = lineScore,
                    Left = line.Left,
                    Top = line.Top,
                    Width = line.Width,
                    Height = line.Height,
                    X = line.Left + line.Width / 2,
                    Y = line.Top + line.Height / 2,
                });
            }

            foreach (var word in line.Words)
            {
                var score = Score(wanted, word.Text);
                if (score < minConfidence) continue;
                Consider(new OcrMatch
                {
                    Text = word.Text,
                    Confidence = score,
                    Left = word.Left,
                    Top = word.Top,
                    Width = word.Width,
                    Height = word.Height,
                    X = word.Left + word.Width / 2,
                    Y = word.Top + word.Height / 2,
                });
            }
        }

        return best;
    }

    internal static double ComputeCaptureScale(int width, int height, int maxDimension)
    {
        if (width <= 0 || height <= 0) return 0;
        var longest = Math.Max(width, height);
        if (maxDimension <= 0 || longest <= maxDimension) return 1;
        return maxDimension / (double)longest;
    }

    /// <summary>Maps one OCR word rectangle from downscaled capture pixels back to physical screen pixels.</summary>
    internal static OcrWordBox MapOcrRectToScreen(
        int boundsX,
        int boundsY,
        double scale,
        string? text,
        double x,
        double y,
        double width,
        double height)
    {
        if (scale <= 0) scale = 1;
        return new OcrWordBox
        {
            Text = text ?? string.Empty,
            Left = boundsX + (int)Math.Round(x / scale),
            Top = boundsY + (int)Math.Round(y / scale),
            Width = Math.Max(1, (int)Math.Round(width / scale)),
            Height = Math.Max(1, (int)Math.Round(height / scale)),
        };
    }

    private static async Task<(OcrResult? Result, double Scale)> RecognizeRawAsync(
        OcrEngine engine,
        RectInt32 bounds,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var maxDimension = (int)OcrEngine.MaxImageDimension;
            var scale = ComputeCaptureScale(bounds.Width, bounds.Height, maxDimension);
            if (scale <= 0) return (null, 1);

            var full = new System.Drawing.Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = System.Drawing.Graphics.FromImage(full))
            {
                g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, new System.Drawing.Size(bounds.Width, bounds.Height));
            }
            var targetBmp = full;
            System.Drawing.Bitmap? scaled = null;
            try
            {
                if (scale < 1)
                {
                    var dw = Math.Max(1, (int)Math.Round(bounds.Width * scale));
                    var dh = Math.Max(1, (int)Math.Round(bounds.Height * scale));
                    scaled = new System.Drawing.Bitmap(dw, dh, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var g = System.Drawing.Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(full, 0, 0, dw, dh);
                    }
                    targetBmp = scaled;
                }

                token.ThrowIfCancellationRequested();
                var w = targetBmp.Width;
                var h = targetBmp.Height;
                var rect = new System.Drawing.Rectangle(0, 0, w, h);
                var bmpData = targetBmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                byte[] pixels;
                try
                {
                    var stride = bmpData.Stride;
                    var rowBytes = w * 4;
                    pixels = new byte[rowBytes * h];
                    if (stride == rowBytes)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(bmpData.Scan0, pixels, 0, pixels.Length);
                    }
                    else
                    {
                        for (var y = 0; y < h; y++)
                        {
                            System.Runtime.InteropServices.Marshal.Copy(bmpData.Scan0 + y * stride, pixels, y * rowBytes, rowBytes);
                        }
                    }
                }
                finally
                {
                    targetBmp.UnlockBits(bmpData);
                }

                token.ThrowIfCancellationRequested();
                using var softBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
                softBitmap.CopyFromBuffer(pixels.AsBuffer());
                var result = await engine.RecognizeAsync(softBitmap).AsTask(token).ConfigureAwait(false);
                return (result, scale);
            }
            finally
            {
                scaled?.Dispose();
                full.Dispose();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (null, 1);
        }
    }

    private static string Normalize(string? raw)
    {
        var text = (raw ?? string.Empty).ToLowerInvariant();
        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (pendingSpace && sb.Length > 0) sb.Append(' ');
                sb.Append(ch);
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }
        return sb.ToString();
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(
                    Math.Min(cur[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
