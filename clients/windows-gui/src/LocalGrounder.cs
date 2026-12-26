using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>Configuration for an optional local vision grounding/parser endpoint.</summary>
internal sealed class LocalGrounderConfig
{
    public string Url { get; init; } = "";
    public string Model { get; init; } = "ui-tars";
    public int TimeoutMs { get; init; } = 1500;

    public bool Enabled => Url.Length > 0;

    public static LocalGrounderConfig FromSettings(string? url, string? model = null, int timeoutMs = 1500)
    {
        return new LocalGrounderConfig
        {
            Url = NormalizeUrl(url),
            Model = string.IsNullOrWhiteSpace(model) ? "ui-tars" : model.Trim(),
            TimeoutMs = Math.Clamp(timeoutMs, 200, 5000),
        };
    }

    /// <summary>
    /// Accepts a full chat-completions URL, a "/v1" base, or a host root and
    /// returns the OpenAI-compatible chat-completions endpoint; other HTTP(S)
    /// endpoints are kept as-is. Empty/invalid/non-HTTP values disable the option.
    /// </summary>
    public static string NormalizeUrl(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "";
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";

        var builder = new UriBuilder(uri);
        var path = builder.Path.TrimEnd('/');
        if (path.Length == 0 || path.Equals("/v1", StringComparison.OrdinalIgnoreCase))
        {
            builder.Path = path + "/chat/completions";
        }
        return builder.Uri.ToString();
    }
}

/// <summary>
/// Optional low-latency local grounding/parser fallback (OmniParser-style or
/// UI-TARS-style) called only when UIA and local OCR both miss a target. The
/// endpoint is any OpenAI-compatible chat-completions server running on the
/// user's machine; failures/timeouts are silent so the remote vision model
/// still handles the step.
/// </summary>
internal static class LocalGrounder
{
    private static readonly HttpClient SharedClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly Regex BoxStartRegex = new(
        @"<\|\s*box_start\s*\|>\s*\(\s*([+-]?\d+(?:\.\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?)\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ClickRegex = new(
        @"\b(?:click|tap)\s*\([^)]*?([+-]?\d+(?:\.\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?)(?:\s*,\s*([+-]?\d+(?:\.\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?))?[^)]*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PointTextRegex = new(
        @"\bpoint\s*[:=]\s*\(?\s*([+-]?\d+(?:\.\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string BuildRequestPayload(string model, string? target, string imageBase64, string mime = "image/jpeg")
    {
        var prompt =
            "You are a local GUI grounding parser. Locate the target described below in the screenshot. " +
            $"Target: {target}. " +
            "Reply with JSON only: {\"found\":true,\"point\":[x,y],\"space\":\"pixel\"} using coordinates in the attached image, " +
            "or {\"found\":false} when the target is absent.";
        var payload = new
        {
            model = string.IsNullOrWhiteSpace(model) ? "ui-tars" : model,
            temperature = 0,
            max_tokens = 128,
            stream = false,
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = prompt },
                        new
                        {
                            type = "image_url",
                            image_url = new { url = $"data:{mime};base64,{imageBase64}" },
                        },
                    },
                },
            },
        };
        return JsonSerializer.Serialize(payload);
    }

    public static async Task<GroundingResult?> TryGroundAsync(
        LocalGrounderConfig? config,
        string? target,
        string? imageBase64,
        int imageWidth,
        int imageHeight,
        global::Windows.Graphics.RectInt32 bounds,
        CancellationToken token,
        HttpMessageHandler? handler = null)
    {
        if (config == null || !config.Enabled) return null;
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(imageBase64)) return null;
        if (imageWidth <= 0 || imageHeight <= 0) return null;

        var payload = BuildRequestPayload(config.Model, target, imageBase64!);
        var client = handler != null ? new HttpClient(handler, disposeHandler: false) : SharedClient;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(config.TimeoutMs);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, config.Url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            using var response = await client.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return ParseChatResponse(body, imageWidth, imageHeight, bounds, target);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (handler != null) client.Dispose();
        }
    }

    public static GroundingResult? ParseChatResponse(
        string? raw,
        int imageWidth,
        int imageHeight,
        global::Windows.Graphics.RectInt32 bounds,
        string? target = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var content = ExtractContent(raw!);
        if (string.IsNullOrWhiteSpace(content)) return null;
        content = StripFences(content);

        var json = FindJsonObject(content);
        if (json != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var rootSpace = ReadString(root, "space") ?? ReadString(root, "coordinate_space");
                    foreach (var name in new[] { "elements", "candidates", "objects", "parsed" })
                    {
                        if (TryGetProperty(root, name, out var array) && array.ValueKind == JsonValueKind.Array)
                        {
                            var matched = ParseElementArray(array, target, rootSpace, imageWidth, imageHeight, bounds);
                            if (matched != null) return matched;
                        }
                    }

                    var grounding = Grounding.Parse(
                        json, imageWidth, imageHeight,
                        bounds.X, bounds.Y, bounds.Width, bounds.Height);
                    if (grounding != null) return grounding;
                }
            }
            catch (JsonException)
            {
                // Fall through to text-action parsing below.
            }
        }

        return ParseTextAction(content, imageWidth, imageHeight, bounds);
    }

    private static GroundingResult? ParseElementArray(
        JsonElement array,
        string? target,
        string? rootSpace,
        int imageWidth,
        int imageHeight,
        global::Windows.Graphics.RectInt32 bounds)
    {
        GroundingResult? best = null;
        var bestScore = 0.0;
        var bestArea = long.MaxValue;

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var label = ReadString(item, "label") ?? ReadString(item, "name") ?? ReadString(item, "text") ??
                        ReadString(item, "content") ?? ReadString(item, "caption") ?? ReadString(item, "description") ?? "";
            double score;
            if (string.IsNullOrWhiteSpace(target))
            {
                score = 1.0;
            }
            else
            {
                score = LocalOcr.Score(target, label);
                if (score <= 0 && label.Contains(target, StringComparison.OrdinalIgnoreCase)) score = 0.8;
            }
            if (score <= 0) continue;

            var space = ReadString(item, "space") ?? rootSpace;
            var parsed = ParseElementPoint(item, space, imageWidth, imageHeight, bounds, out var area);
            if (parsed == null) continue;
            if (score > bestScore + 0.0001 ||
                (Math.Abs(score - bestScore) <= 0.0001 && area < bestArea))
            {
                best = parsed;
                bestScore = score;
                bestArea = area;
            }
        }
        return best;
    }

    private static GroundingResult? ParseElementPoint(
        JsonElement item,
        string? explicitSpace,
        int imageWidth,
        int imageHeight,
        global::Windows.Graphics.RectInt32 bounds,
        out long area)
    {
        area = long.MaxValue;
        double? px = null, py = null;
        double? bx0 = null, by0 = null, bx1 = null, by1 = null;

        if (TryGetAny(item, out var point, "point", "center", "centre") &&
            (point.ValueKind == JsonValueKind.Object || point.ValueKind == JsonValueKind.Array))
        {
            if (point.ValueKind == JsonValueKind.Object)
            {
                px = ReadNumber(point, "x");
                py = ReadNumber(point, "y");
            }
            else if (point.GetArrayLength() >= 2)
            {
                px = ReadNumberAt(point, 0);
                py = ReadNumberAt(point, 1);
            }
        }

        if (TryGetAny(item, out var box, "bbox", "bounds", "box", "rect"))
        {
            if (box.ValueKind == JsonValueKind.Array && box.GetArrayLength() >= 4)
            {
                bx0 = ReadNumberAt(box, 0);
                by0 = ReadNumberAt(box, 1);
                bx1 = ReadNumberAt(box, 2);
                by1 = ReadNumberAt(box, 3);
                if (bx0 != null && by0 != null && bx1 != null && by1 != null)
                {
                    area = (long)Math.Abs((bx1.Value - bx0.Value) * (by1.Value - by0.Value));
                }
            }
            else if (box.ValueKind == JsonValueKind.Object)
            {
                var x = ReadNumber(box, "x");
                var y = ReadNumber(box, "y");
                var w = ReadNumber(box, "width") ?? ReadNumber(box, "w");
                var h = ReadNumber(box, "height") ?? ReadNumber(box, "h");
                if (x != null && y != null && w != null && h != null)
                {
                    bx0 = x;
                    by0 = y;
                    bx1 = x + w;
                    by1 = y + h;
                    area = (long)Math.Abs(w.Value * h.Value);
                }
            }
        }

        if (px == null || py == null)
        {
            px = ReadNumber(item, "x");
            py = ReadNumber(item, "y");
        }
        if (px == null || py == null)
        {
            if (bx0 != null && by0 != null && bx1 != null && by1 != null)
            {
                px = (bx0 + bx1) / 2.0;
                py = (by0 + by1) / 2.0;
                area = (long)Math.Abs((bx1.Value - bx0.Value) * (by1.Value - by0.Value));
            }
            else
            {
                return null;
            }
        }

        return ResolvePoint(px.Value, py.Value, explicitSpace, imageWidth, imageHeight, bounds);
    }

    private static GroundingResult? ParseTextAction(
        string content,
        int imageWidth,
        int imageHeight,
        global::Windows.Graphics.RectInt32 bounds)
    {
        var boxMatches = BoxStartRegex.Matches(content);
        if (boxMatches.Count > 0)
        {
            double sumX = 0, sumY = 0;
            var count = boxMatches.Count >= 2 ? 2 : 1;
            for (var i = 0; i < count; i++)
            {
                if (!TryParseDouble(boxMatches[i].Groups[1].Value, out var x) ||
                    !TryParseDouble(boxMatches[i].Groups[2].Value, out var y))
                {
                    return null;
                }
                sumX += x;
                sumY += y;
            }
            var space = sumX / count <= 1 && sumY / count <= 1 ? "normalized" : "norm1000";
            return ResolvePoint(sumX / count, sumY / count, space, imageWidth, imageHeight, bounds);
        }

        var click = ClickRegex.Match(content);
        if (click.Success)
        {
            if (!TryParseDouble(click.Groups[1].Value, out var x1) ||
                !TryParseDouble(click.Groups[2].Value, out var y1))
            {
                return null;
            }
            if (click.Groups[3].Success && click.Groups[4].Success &&
                TryParseDouble(click.Groups[3].Value, out var x2) &&
                TryParseDouble(click.Groups[4].Value, out var y2))
            {
                x1 = (x1 + x2) / 2.0;
                y1 = (y1 + y2) / 2.0;
            }
            var space = x1 <= 1 && y1 <= 1
                ? "normalized"
                : (Math.Max(Math.Abs(x1), Math.Abs(y1)) > 1000 ? "pixel" : "norm1000");
            return ResolvePoint(x1, y1, space, imageWidth, imageHeight, bounds);
        }

        var pointMatch = PointTextRegex.Match(content);
        if (pointMatch.Success &&
            TryParseDouble(pointMatch.Groups[1].Value, out var px) &&
            TryParseDouble(pointMatch.Groups[2].Value, out var py))
        {
            var space = px <= 1 && py <= 1
                ? "normalized"
                : (Math.Max(Math.Abs(px), Math.Abs(py)) > 1000 ? "pixel" : "norm1000");
            return ResolvePoint(px, py, space, imageWidth, imageHeight, bounds);
        }

        return null;
    }

    private static GroundingResult? ResolvePoint(
        double x,
        double y,
        string? explicitSpace,
        int imageWidth,
        int imageHeight,
        global::Windows.Graphics.RectInt32 bounds)
    {
        var space = Grounding.ResolveSpace(explicitSpace, x, y);
        if (!InRange(x, y, space, imageWidth, imageHeight)) return null;
        var (sx, sy) = Grounding.ResolvePoint(
            x, y, space, imageWidth, imageHeight,
            bounds.X, bounds.Y, bounds.Width, bounds.Height);
        return new GroundingResult { Found = true, ScreenX = sx, ScreenY = sy, Space = space };
    }

    private static bool InRange(double x, double y, string space, int imageWidth, int imageHeight)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) return false;
        return space switch
        {
            "norm1000" => x >= 0 && x <= 1000 && y >= 0 && y <= 1000,
            "normalized" => x >= 0 && x <= 1 && y >= 0 && y <= 1,
            _ => x >= 0 && (imageWidth <= 0 || x <= imageWidth) &&
                 y >= 0 && (imageHeight <= 0 || y <= imageHeight),
        };
    }

    private static string ExtractContent(string raw)
    {
        var text = raw.Trim();
        var json = FindJsonObject(text);
        if (json == null) return text;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return text;

            if (TryGetProperty(root, "choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                var first = choices[0];
                if (first.ValueKind == JsonValueKind.Object &&
                    TryGetProperty(first, "message", out var message) &&
                    message.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetProperty(message, "content", out var content) &&
                        TryReadContentString(content, out var value))
                    {
                        return value;
                    }
                    if (TryGetProperty(message, "reasoning_content", out var reasoning) &&
                        TryReadContentString(reasoning, out var reasoningText))
                    {
                        return reasoningText;
                    }
                }
                if (TryGetProperty(first, "text", out var textEl) &&
                    TryReadContentString(textEl, out var directText))
                {
                    return directText;
                }
            }

            if (TryGetProperty(root, "response", out var response) &&
                TryReadContentString(response, out var responseText))
            {
                return responseText;
            }
            if (TryGetProperty(root, "responseText", out var responseText2) &&
                TryReadContentString(responseText2, out var responseTextValue))
            {
                return responseTextValue;
            }
        }
        catch (JsonException)
        {
            // Not an envelope; treat the payload itself as grounding content.
        }
        return text;
    }

    private static bool TryReadContentString(JsonElement element, out string value)
    {
        value = string.Empty;
        if (element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString() ?? string.Empty;
            return value.Length > 0;
        }
        if (element.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in element.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.String)
                {
                    sb.Append(part.GetString());
                }
                else if (part.ValueKind == JsonValueKind.Object)
                {
                    var partText = ReadString(part, "text") ?? ReadString(part, "content");
                    if (!string.IsNullOrEmpty(partText)) sb.Append(partText);
                }
            }
            value = sb.ToString();
            return value.Length > 0;
        }
        return false;
    }

    private static string StripFences(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return trimmed;
        var kept = trimmed.Replace("\r\n", "\n")
            .Split('\n')
            .Where(line => !line.StartsWith("```", StringComparison.Ordinal));
        return string.Join("\n", kept).Trim();
    }

    private static string? FindJsonObject(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0) return null;
        var depth = 0;
        var inString = false;
        var escape = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape) { escape = false; continue; }
                if (c == '\\') { escape = true; continue; }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return text.Substring(start, i - start + 1);
            }
        }
        return null;
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryGetAny(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
        {
            if (TryGetProperty(obj, name, out value)) return true;
        }
        value = default;
        return false;
    }

    private static string? ReadString(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static double? ReadNumber(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var value)) return null;
        return ReadNumberElement(value);
    }

    private static double? ReadNumberAt(JsonElement array, int index)
    {
        if (array.ValueKind != JsonValueKind.Array || index >= array.GetArrayLength()) return null;
        return ReadNumberElement(array[index]);
    }

    private static double? ReadNumberElement(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && TryParseDouble(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static bool TryParseDouble(string? raw, out double value)
        => double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
