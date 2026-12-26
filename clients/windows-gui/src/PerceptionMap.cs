using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace VoxClick.Windows;

/// <summary>One unified on-screen target from accessibility (UIA) or on-device OCR.</summary>
internal sealed class PerceptionElement
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Role { get; init; } = "";
    public string Source { get; init; } = PerceptionMap.SourceUia;
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string AutomationId { get; init; } = "";
    public string ClassName { get; init; } = "";
    public bool? Enabled { get; init; }
    public bool? Checked { get; init; }
    public bool? Selected { get; init; }
    public bool? Expanded { get; init; }
    public IReadOnlyList<OcrWordBox> Words { get; init; } = Array.Empty<OcrWordBox>();

    public int CenterX => X + Width / 2;
    public int CenterY => Y + Height / 2;

    public UiaElementInfo ToUiaInfo() => new()
    {
        Id = Id,
        Name = Name,
        Role = Role,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        AutomationId = AutomationId,
        ClassName = ClassName,
        Enabled = Enabled,
        Checked = Checked,
        Selected = Selected,
        Expanded = Expanded,
    };
}

/// <summary>
/// Fuses the UIA tree, on-device OCR lines and (when present) screenshot
/// candidates into one stable numbered element map. UIA wins on duplicate
/// controls; OCR text that is not already represented by an accessibility
/// control is kept so canvas apps and custom-drawn surfaces are still
/// addressable. Pure and COM-free so it can be unit-tested.
/// </summary>
internal static class PerceptionMap
{
    public const string SourceUia = "uia";
    public const string SourceOcr = "ocr";

    private const int MaxNameLength = 80;

    public static List<PerceptionElement> Fuse(
        IReadOnlyList<UiaElementInfo>? uia,
        IReadOnlyList<OcrLineResult>? ocr,
        int max = 96)
    {
        var result = new List<PerceptionElement>();
        if (max <= 0) return result;

        var uiaElements = new List<PerceptionElement>();
        var seenUia = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (uia != null)
        {
            foreach (var element in uia)
            {
                if (result.Count >= max) break;
                if (element == null) continue;
                var name = CleanName(element.Name);
                if (name.Length == 0 || element.Width < 2 || element.Height < 2) continue;
                var key = $"{name}|{element.Role}|{element.X},{element.Y},{element.Width},{element.Height}";
                if (!seenUia.Add(key)) continue;

                var candidate = new PerceptionElement
                {
                    Id = result.Count + 1,
                    Name = name,
                    Role = (element.Role ?? string.Empty).Trim(),
                    Source = SourceUia,
                    X = element.X,
                    Y = element.Y,
                    Width = element.Width,
                    Height = element.Height,
                    AutomationId = element.AutomationId ?? string.Empty,
                    ClassName = element.ClassName ?? string.Empty,
                    Enabled = element.Enabled,
                    Checked = element.Checked,
                    Selected = element.Selected,
                    Expanded = element.Expanded,
                };
                result.Add(candidate);
                uiaElements.Add(candidate);
            }
        }

        if (ocr != null)
        {
            foreach (var line in ocr)
            {
                if (result.Count >= max) break;
                if (line == null) continue;
                var text = CleanName(line.Text);
                if (text.Length < 2 || line.Width < 2 || line.Height < 2) continue;

                if (DuplicatesUia(text, line, uiaElements)) continue;
                if (DuplicatesOcr(text, line, result)) continue;

                result.Add(new PerceptionElement
                {
                    Id = result.Count + 1,
                    Name = text,
                    Role = "text",
                    Source = SourceOcr,
                    X = line.Left,
                    Y = line.Top,
                    Width = line.Width,
                    Height = line.Height,
                    Words = line.Words ?? Array.Empty<OcrWordBox>(),
                });
            }
        }

        return result;
    }

    /// <summary>
    /// Keeps the element map small by ranking candidates against the goal (and
    /// prior-turn context); ties keep UIA first and original reading order.
    /// </summary>
    public static List<PerceptionElement> Select(
        List<PerceptionElement> elements,
        string? goal,
        int max = 20,
        string? context = null)
    {
        if (elements == null || elements.Count == 0) return new List<PerceptionElement>();
        if (max <= 0) return new List<PerceptionElement>();
        if (elements.Count <= max) return elements;

        var query = string.IsNullOrWhiteSpace(context) ? goal : $"{goal} {context}";
        var tokens = (query ?? string.Empty).ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 3)
            .ToArray();
        if (tokens.Length == 0) return elements.Take(max).ToList();

        return elements
            .Select((e, i) => (e, i, score: tokens.Count(t => e.Name.Contains(t, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.i)
            .Take(max)
            .Select(x => x.e)
            .ToList();
    }

    public static string BuildJson(List<PerceptionElement> elements)
    {
        if (elements == null || elements.Count == 0) return string.Empty;
        var rows = new List<Dictionary<string, object?>>(elements.Count);
        foreach (var element in elements)
        {
            var row = new Dictionary<string, object?>
            {
                ["id"] = element.Id,
                ["name"] = element.Name,
                ["role"] = element.Role,
                ["source"] = element.Source,
                ["x"] = element.X,
                ["y"] = element.Y,
                ["w"] = element.Width,
                ["h"] = element.Height,
            };
            if (element.Enabled == false) row["enabled"] = false;
            if (element.Checked != null) row["checked"] = element.Checked;
            if (element.Selected != null) row["selected"] = element.Selected;
            if (element.Expanded != null) row["expanded"] = element.Expanded;
            if (element.AutomationId.Length > 0) row["automationId"] = element.AutomationId;
            rows.Add(row);
        }
        return JsonSerializer.Serialize(rows);
    }

    /// <summary>Finds the best OCR label match inside the fused map, checking words before lines.</summary>
    public static OcrMatch? MatchOcr(
        IReadOnlyList<PerceptionElement>? elements,
        string? label,
        double minConfidence = LocalOcr.ClickConfidence)
    {
        if (elements == null || elements.Count == 0) return null;
        var wanted = UiaMatch.NormalizeLabel(label);
        if (wanted.Length == 0) return null;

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

        foreach (var element in elements)
        {
            if (element.Source != SourceOcr) continue;

            var lineScore = LocalOcr.Score(wanted, element.Name);
            if (lineScore >= minConfidence)
            {
                Consider(new OcrMatch
                {
                    Text = element.Name,
                    Confidence = lineScore,
                    X = element.CenterX,
                    Y = element.CenterY,
                    Left = element.X,
                    Top = element.Y,
                    Width = element.Width,
                    Height = element.Height,
                });
            }

            foreach (var word in element.Words)
            {
                var score = LocalOcr.Score(wanted, word.Text);
                if (score < minConfidence) continue;
                Consider(new OcrMatch
                {
                    Text = word.Text,
                    Confidence = score,
                    X = word.Left + word.Width / 2,
                    Y = word.Top + word.Height / 2,
                    Left = word.Left,
                    Top = word.Top,
                    Width = word.Width,
                    Height = word.Height,
                });
            }
        }

        return best;
    }

    /// <summary>Best word box for a label inside one OCR candidate (falls back to the line box).</summary>
    public static OcrMatch? MatchInCandidate(
        PerceptionElement? candidate,
        string? label,
        double minConfidence = LocalOcr.ClickConfidence)
    {
        if (candidate == null) return null;
        var wanted = UiaMatch.NormalizeLabel(label);
        if (wanted.Length == 0) return null;

        OcrMatch? best = null;
        foreach (var word in candidate.Words)
        {
            var score = LocalOcr.Score(wanted, word.Text);
            if (score < minConfidence) continue;
            var match = new OcrMatch
            {
                Text = word.Text,
                Confidence = score,
                X = word.Left + word.Width / 2,
                Y = word.Top + word.Height / 2,
                Left = word.Left,
                Top = word.Top,
                Width = word.Width,
                Height = word.Height,
            };
            if (best == null ||
                match.Confidence > best.Confidence + 0.0001 ||
                (Math.Abs(match.Confidence - best.Confidence) <= 0.0001 && match.Area < best.Area))
            {
                best = match;
            }
        }
        if (best != null) return best;

        var lineScore = LocalOcr.Score(wanted, candidate.Name);
        if (lineScore < minConfidence) return null;
        return new OcrMatch
        {
            Text = candidate.Name,
            Confidence = lineScore,
            X = candidate.CenterX,
            Y = candidate.CenterY,
            Left = candidate.X,
            Top = candidate.Y,
            Width = candidate.Width,
            Height = candidate.Height,
        };
    }

    public static PerceptionElement? FindByName(
        IReadOnlyList<PerceptionElement>? elements,
        string? label,
        bool uiaOnly = false,
        bool ocrOnly = false)
    {
        if (elements == null || elements.Count == 0) return null;
        var wanted = UiaMatch.NormalizeLabel(label);
        if (wanted.Length == 0) return null;

        PerceptionElement? best = null;
        var bestScore = 0;
        foreach (var element in elements)
        {
            if (uiaOnly && element.Source != SourceUia) continue;
            if (ocrOnly && element.Source != SourceOcr) continue;
            var score = 0;
            if (element.Source == SourceUia)
            {
                score = UiaMatch.Score(element.Name, wanted, 0, offscreen: false);
            }
            else
            {
                var confidence = LocalOcr.Score(wanted, element.Name);
                if (confidence >= LocalOcr.ClickConfidence) score = (int)Math.Round(confidence * 100);
            }
            if (score > bestScore)
            {
                best = element;
                bestScore = score;
            }
        }
        return best;
    }

    private static bool DuplicatesUia(string text, OcrLineResult line, List<PerceptionElement> uia)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0) return false;
        foreach (var element in uia)
        {
            var name = Normalize(element.Name);
            if (name.Length < 2) continue;

            var sameText = normalized == name ||
                           (name.Length >= 3 && normalized.Length >= 3 &&
                            (normalized.StartsWith(name + " ", StringComparison.Ordinal) ||
                             normalized.EndsWith(" " + name, StringComparison.Ordinal))) ||
                           (normalized.Length >= 3 && name.Length >= 3 &&
                            (name.StartsWith(normalized + " ", StringComparison.Ordinal) ||
                             name.EndsWith(" " + normalized, StringComparison.Ordinal)));
            if (!sameText) continue;
            if (OverlapRatio(line.Left, line.Top, line.Width, line.Height,
                    element.X, element.Y, element.Width, element.Height) >= 0.35)
            {
                return true;
            }
        }
        return false;
    }

    private static bool DuplicatesOcr(string text, OcrLineResult line, List<PerceptionElement> existing)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0) return false;
        foreach (var element in existing)
        {
            if (element.Source != SourceOcr) continue;
            if (Normalize(element.Name) != normalized) continue;
            if (OverlapRatio(line.Left, line.Top, line.Width, line.Height,
                    element.X, element.Y, element.Width, element.Height) >= 0.5)
            {
                return true;
            }
        }
        return false;
    }

    private static double OverlapRatio(
        int ax, int ay, int aw, int ah,
        int bx, int by, int bw, int bh)
    {
        if (aw <= 0 || ah <= 0 || bw <= 0 || bh <= 0) return 0;
        var left = Math.Max(ax, bx);
        var top = Math.Max(ay, by);
        var right = Math.Min(ax + aw, bx + bw);
        var bottom = Math.Min(ay + ah, by + bh);
        if (right <= left || bottom <= top) return 0;
        var intersection = (right - left) * (bottom - top);
        var smaller = Math.Min(aw * ah, bw * bh);
        return smaller <= 0 ? 0 : intersection / (double)smaller;
    }

    private static string CleanName(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length > MaxNameLength) text = text[..MaxNameLength];
        return text;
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
}
