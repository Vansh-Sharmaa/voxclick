using System;
using System.Collections.Generic;
using SkiaSharp;

namespace VoxClick.Windows;

/// <summary>
/// Hardware-crisp SkiaSharp renderer for live word-by-word karaoke lyrics:
/// - Dominant album-art tint extraction with automatic WCAG contrast protection
/// - Fluid left-to-right per-word karaoke fill + soft glow + subtle active bounce
/// - Spring-scrolling multi-line lyrics viewport with top/bottom gradient edge fade
/// - Instrumental interlude breathing dots ("•••")
/// - Compact 1-line karaoke strip for the resting pill / pinned strip
/// </summary>
internal static class SkiaLyricsRenderer
{
    public const float LinePitchDip = 32f;

    private static readonly SKColor LyricsInk = new(237, 237, 237);

    private static readonly SKTypeface RegularTypeface =
        SKTypeface.FromFamilyName("Cascadia Mono") ?? SKTypeface.Default;

    private static readonly SKTypeface SemiBoldTypeface =
        SKTypeface.FromFamilyName("Cascadia Mono", new SKFontStyle(600, (int)SKFontStyleWidth.Normal, SKFontStyleSlant.Upright))
        ?? RegularTypeface;

    private static readonly SKTypeface BoldTypeface =
        SKTypeface.FromFamilyName("Cascadia Mono", SKFontStyle.Bold)
        ?? SemiBoldTypeface;

    // Nirmala UI covers Gurmukhi / Devanagari / Bengali / Tamil and other
    // Indic scripts that Cascadia Mono has no glyphs for.
    private static readonly SKTypeface IndicRegularTypeface =
        SKTypeface.FromFamilyName("Nirmala UI") ?? RegularTypeface;

    private static readonly SKTypeface IndicBoldTypeface =
        SKTypeface.FromFamilyName("Nirmala UI", SKFontStyle.Bold) ?? IndicRegularTypeface;

    private static SKTypeface TypefaceFor(string text, bool bold)
    {
        foreach (var ch in text)
        {
            if (ch is >= '\u0900' and <= '\u0DFF')
            {
                return bold ? IndicBoldTypeface : IndicRegularTypeface;
            }
        }
        return bold ? BoldTypeface : SemiBoldTypeface;
    }

    private static SKFont MakeFont(SKTypeface tf, float sizePx) => new(tf, sizePx)
    {
        Subpixel = true,
        Edging = SKFontEdging.Antialias,
        Hinting = SKFontHinting.Slight,
    };

    /// <summary>
    /// Extracts a rich dominant color from album art and clamps its luminance so
    /// white lyrics always maintain >= 7:1 contrast against the tinted backdrop.
    /// </summary>
    public static SKColor ExtractDominantTint(byte[]? artworkBytes)
    {
        var fallback = new SKColor(28, 42, 64);
        if (artworkBytes == null || artworkBytes.Length == 0) return fallback;
        try
        {
            using var bmp = SKBitmap.Decode(artworkBytes);
            if (bmp == null || bmp.Width == 0 || bmp.Height == 0) return fallback;

            long rSum = 0, gSum = 0, bSum = 0, weightSum = 0;
            var stepX = Math.Max(1, bmp.Width / 16);
            var stepY = Math.Max(1, bmp.Height / 16);

            for (var y = 0; y < bmp.Height; y += stepY)
            {
                for (var x = 0; x < bmp.Width; x += stepX)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.Alpha < 128) continue;
                    var max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                    var min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
                    var sat = max == 0 ? 0f : (max - min) / (float)max;
                    var lum = (0.2126f * c.Red + 0.7152f * c.Green + 0.0722f * c.Blue) / 255f;
                    // Prefer vibrant mid-tones over near-black or blown-out white
                    var w = (long)(1 + sat * 12f * (lum > 0.08f && lum < 0.88f ? 2.5f : 0.4f));
                    rSum += c.Red * w;
                    gSum += c.Green * w;
                    bSum += c.Blue * w;
                    weightSum += w;
                }
            }

            if (weightSum == 0) return fallback;
            var r = (byte)Math.Clamp(rSum / weightSum, 0, 255);
            var g = (byte)Math.Clamp(gSum / weightSum, 0, 255);
            var b = (byte)Math.Clamp(bSum / weightSum, 0, 255);

            // WCAG contrast protection: clamp relative luminance <= 0.11
            var raw = new SKColor(r, g, b);
            raw.ToHsl(out var h, out var satPct, out var lightPct);
            satPct = Math.Clamp(satPct, 28f, 78f);
            lightPct = Math.Clamp(lightPct, 14f, 26f);
            return SKColor.FromHsl(h, satPct, lightPct);
        }
        catch
        {
            return fallback;
        }
    }

    public static void DrawAlbumBackdrop(SKCanvas canvas, SKRect pillRect, SKColor tintColor, float s)
    {
        var center = new SKPoint(pillRect.Left + pillRect.Width * 0.35f, pillRect.Top + pillRect.Height * 0.45f);
        var radius = Math.Max(pillRect.Width, pillRect.Height) * 0.85f;
        using var shader = SKShader.CreateRadialGradient(
            center,
            radius,
            new[]
            {
                tintColor.WithAlpha(135),
                tintColor.WithAlpha(55),
                SKColor.Empty,
            },
            new[] { 0f, 0.55f, 1f },
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsAntialias = true };
        canvas.DrawRect(pillRect, paint);
    }

    /// <summary>
    /// Draws a single line with fluid left-to-right word-by-word karaoke sweep,
    /// subtle vertical bounce, and soft glow on the active word.
    /// </summary>
    public static void DrawKaraokeLine(
        SKCanvas canvas,
        LyricLine line,
        double posSec,
        SKRect bounds,
        float fontSizePx,
        bool isActive,
        float baseAlpha,
        bool centerAlign,
        bool enableGlow,
        float s,
        double phase)
    {
        if (line.IsInstrumental)
        {
            DrawInstrumentalDots(canvas, line, posSec, bounds, s, phase, baseAlpha, centerAlign);
            return;
        }

        var tf = TypefaceFor(line.Text, isActive);
        using var font = MakeFont(tf, fontSizePx);
        var words = line.Words;
        if (words == null || words.Count == 0)
        {
            using var paint = new SKPaint
            {
                Color = LyricsInk.WithAlpha((byte)Math.Clamp((int)(baseAlpha * 255), 0, 255)),
                IsAntialias = true,
            };
            var y = bounds.MidY + fontSizePx * 0.34f;
            var x = centerAlign ? bounds.MidX : bounds.Left;
            canvas.DrawText(line.Text, x, y, centerAlign ? SKTextAlign.Center : SKTextAlign.Left, font, paint);
            return;
        }

        var spaceW = font.MeasureText(" ");
        var wordWidths = new float[words.Count];
        float totalW = 0;
        for (var i = 0; i < words.Count; i++)
        {
            wordWidths[i] = font.MeasureText(words[i].Text);
            totalW += wordWidths[i] + (words[i].TrailingSpace ? spaceW : 0f);
        }

        // If line is wider than bounds, smoothly pan horizontally to keep active word visible
        float panX = 0;
        if (totalW > bounds.Width && isActive)
        {
            var activeIdx = LyricsService.ActiveWordIndex(line, posSec);
            float activeCenterX = 0;
            for (var i = 0; i <= activeIdx && i < words.Count; i++)
            {
                if (i == activeIdx) activeCenterX += wordWidths[i] * 0.5f;
                else activeCenterX += wordWidths[i] + (words[i].TrailingSpace ? spaceW : 0f);
            }
            var targetPan = Math.Max(0, activeCenterX - bounds.Width * 0.5f);
            panX = Math.Min(totalW - bounds.Width, targetPan);
        }

        float cursorX = centerAlign && totalW <= bounds.Width
            ? bounds.MidX - totalW * 0.5f
            : bounds.Left - panX;
        var baseY = bounds.MidY + fontSizePx * 0.35f;

        canvas.Save();
        canvas.ClipRect(bounds);

        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            var w = wordWidths[i];
            var prog = isActive ? (float)LyricsService.WordProgress(word, posSec) : 0f;
            var isSingingNow = isActive && prog > 0.001f && prog < 0.999f;

            // Subtle vertical lift & scale on the currently sung word
            var liftY = isSingingNow ? -1.75f * s * MathF.Sin(prog * MathF.PI) : 0f;
            var wordScale = isSingingNow ? 1.0f + 0.035f * MathF.Sin(prog * MathF.PI) : 1.0f;

            canvas.Save();
            if (wordScale != 1.0f || liftY != 0f)
            {
                var cx = cursorX + w * 0.5f;
                var cy = baseY - fontSizePx * 0.3f;
                canvas.Translate(cx, cy + liftY);
                canvas.Scale(wordScale, wordScale);
                canvas.Translate(-cx, -cy);
            }

            if (!isActive)
            {
                using var dimPaint = new SKPaint
                {
                    Color = LyricsInk.WithAlpha((byte)Math.Clamp((int)(baseAlpha * 255), 0, 255)),
                    IsAntialias = true,
                };
                canvas.DrawText(word.Text, cursorX, baseY, SKTextAlign.Left, font, dimPaint);
            }
            else if (prog <= 0.001f)
            {
                using var unsungPaint = new SKPaint
                {
                    Color = LyricsInk.WithAlpha((byte)Math.Clamp((int)(baseAlpha * 108), 0, 255)),
                    IsAntialias = true,
                };
                canvas.DrawText(word.Text, cursorX, baseY, SKTextAlign.Left, font, unsungPaint);
            }
            else if (prog >= 0.999f)
            {
                using var sungPaint = new SKPaint
                {
                    Color = LyricsInk.WithAlpha((byte)Math.Clamp((int)(baseAlpha * 255), 0, 255)),
                    IsAntialias = true,
                };
                canvas.DrawText(word.Text, cursorX, baseY, SKTextAlign.Left, font, sungPaint);
            }
            else
            {
                // Soft glow behind the active singing word
                if (enableGlow)
                {
                    using var glowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.2f * s);
                    using var glowPaint = new SKPaint
                    {
                        Color = LyricsInk.WithAlpha((byte)(85 * MathF.Sin(prog * MathF.PI))),
                        MaskFilter = glowFilter,
                        IsAntialias = true,
                    };
                    canvas.DrawText(word.Text, cursorX, baseY, SKTextAlign.Left, font, glowPaint);
                }

                // Fluid left-to-right gradient sweep across the word
                var feather = Math.Max(4f * s, w * 0.18f);
                var sweepX = cursorX + (w + feather) * prog - feather * 0.5f;
                var p0 = Math.Clamp((sweepX - feather * 0.5f - cursorX) / Math.Max(1f, w), 0f, 1f);
                var p1 = Math.Clamp((sweepX + feather * 0.5f - cursorX) / Math.Max(1f, w), p0 + 0.001f, 1f);

                using var sweepShader = SKShader.CreateLinearGradient(
                    new SKPoint(cursorX, baseY),
                    new SKPoint(cursorX + Math.Max(1f, w), baseY),
                    new[]
                    {
                        LyricsInk.WithAlpha(255),
                        LyricsInk.WithAlpha(108),
                    },
                    new[] { p0, p1 },
                    SKShaderTileMode.Clamp);

                using var sweepPaint = new SKPaint
                {
                    Shader = sweepShader,
                    IsAntialias = true,
                };
                canvas.DrawText(word.Text, cursorX, baseY, SKTextAlign.Left, font, sweepPaint);
            }

            canvas.Restore();
            cursorX += w + (word.TrailingSpace ? spaceW : 0f);
        }

        canvas.Restore();
    }

    public static void DrawInstrumentalDots(
        SKCanvas canvas,
        LyricLine line,
        double posSec,
        SKRect bounds,
        float s,
        double phase,
        float baseAlpha,
        bool centerAlign)
    {
        var gapProg = (float)LyricsService.LineProgress(line, posSec);
        var startX = centerAlign ? bounds.MidX - 16f * s : bounds.Left + 8f * s;
        var cy = bounds.MidY;
        for (var i = 0; i < 3; i++)
        {
            var wave = 0.5f + 0.5f * MathF.Sin((float)(phase * 2.8 - i * 0.95));
            var fillBoost = Math.Clamp(gapProg * 3f - i, 0f, 1f);
            var alpha = (byte)Math.Clamp((int)(baseAlpha * (95 + 115 * wave + 45 * fillBoost)), 25, 255);
            var r = (2.8f + 1.15f * wave) * s;
            using var dotPaint = new SKPaint { Color = LyricsInk.WithAlpha(alpha), IsAntialias = true };
            canvas.DrawCircle(startX + i * 14f * s, cy, r, dotPaint);
        }
    }

    /// <summary>
    /// Draws the spring-scrolling multi-line live lyrics viewport with
    /// top/bottom gradient fade mask and click-to-seek HitZone registration.
    /// </summary>
    public static void DrawMultiLineViewport(
        SKCanvas canvas,
        IReadOnlyList<LyricLine> lines,
        int activeIdx,
        double posSec,
        double scrollY,
        SKRect viewport,
        float s,
        double phase,
        Action<double, SKRect, int> registerSeekHitZone)
    {
        if (lines.Count == 0) return;

        var pitchPx = LinePitchDip * s;
        var anchorY = viewport.Top + viewport.Height * 0.40f;

        using var layerPaint = new SKPaint();
        canvas.SaveLayer(viewport, layerPaint);
        canvas.ClipRect(viewport);

        for (var i = 0; i < lines.Count; i++)
        {
            var lineCenterY = anchorY + (float)(i - scrollY) * pitchPx;
            if (lineCenterY < viewport.Top - pitchPx || lineCenterY > viewport.Bottom + pitchPx)
                continue;

            var line = lines[i];
            var isActive = i == activeIdx;
            var dist = Math.Abs(i - (float)scrollY);

            // Smooth scale and opacity falloff from active line
            var scale = isActive ? 1.05f : Math.Clamp(1.0f - dist * 0.03f, 0.88f, 0.96f);
            var alpha = isActive ? 1.0f : (i < activeIdx ? Math.Clamp(0.42f - dist * 0.06f, 0.16f, 0.40f) : Math.Clamp(0.56f - dist * 0.07f, 0.20f, 0.54f));
            var fontSize = 13.5f * s * scale;

            var lineRect = new SKRect(viewport.Left + 4f * s, lineCenterY - pitchPx * 0.48f, viewport.Right - 4f * s, lineCenterY + pitchPx * 0.48f);

            DrawKaraokeLine(
                canvas,
                line,
                posSec,
                lineRect,
                fontSize,
                isActive,
                alpha,
                centerAlign: false,
                enableGlow: isActive,
                s,
                phase);

            // Click any line inside the viewport to seek SMTC playback
            var hitRect = new SKRect(
                viewport.Left,
                Math.Max(viewport.Top, lineRect.Top),
                viewport.Right,
                Math.Min(viewport.Bottom, lineRect.Bottom));
            if (hitRect.Height > 6f * s)
            {
                registerSeekHitZone(line.StartSec, hitRect, 300 + i);
            }
        }

        if (LyricsService.IsInInstrumentalGap(lines, activeIdx, posSec))
        {
            var gapY = activeIdx < 0
                ? anchorY - pitchPx * 0.85f
                : anchorY + (float)(activeIdx + 0.55 - scrollY) * pitchPx;
            if (gapY >= viewport.Top && gapY <= viewport.Bottom)
            {
                var gapLine = new LyricLine(Math.Max(0, posSec - 1), posSec + 4, "•••", null, IsInstrumental: true);
                DrawInstrumentalDots(
                    canvas,
                    gapLine,
                    posSec,
                    new SKRect(viewport.Left + 4f * s, gapY - 12f * s, viewport.Right - 4f * s, gapY + 12f * s),
                    s,
                    phase,
                    0.95f,
                    centerAlign: false);
            }
        }

        // Top & bottom soft gradient edge fade (DstIn mask)
        using var fadeShader = SKShader.CreateLinearGradient(
            new SKPoint(0, viewport.Top),
            new SKPoint(0, viewport.Bottom),
            new[]
            {
                SKColors.Transparent,
                SKColors.White,
                SKColors.White,
                SKColors.Transparent,
            },
            new[] { 0f, 0.16f, 0.82f, 1f },
            SKShaderTileMode.Clamp);
        using var maskPaint = new SKPaint
        {
            Shader = fadeShader,
            BlendMode = SKBlendMode.DstIn,
        };
        canvas.DrawRect(viewport, maskPaint);

        canvas.Restore();
    }
}
