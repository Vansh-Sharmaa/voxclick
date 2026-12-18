using System;
using System.Text.Json;

namespace Freefall.Windows;

/// <summary>A grounded point (and optional bounding box) in physical screen pixels.</summary>
public sealed class GroundingResult
{
    public bool Found { get; init; }
    public int ScreenX { get; init; }
    public int ScreenY { get; init; }
    public bool HasBounds { get; init; }
    public int Left { get; init; }
    public int Top { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string Space { get; init; } = "pixel";
}

/// <summary>
/// Motor grounding helpers (DeskDive-style): converts model grounding
/// coordinates from pixel, normalized (0..1) or norm1000 (0..1000) space into
/// physical screen pixels, supports point / bounds / bbox and a found=false
/// miss, and validates ranges so a bad reply never produces a misclick.
/// </summary>
public static class Grounding
{
    public static string ResolveSpace(string? space, double x = 0, double y = 0)
    {
        var s = (space ?? string.Empty).Trim().ToLowerInvariant();
        switch (s)
        {
            case "norm1000":
            case "thousand":
            case "0-1000":
                return "norm1000";
            case "normalized":
            case "norm":
                return "normalized";
            case "pixel":
            case "pixels":
                return "pixel";
            default:
                // Infer: values above 1 cannot be normalized, so treat as pixels.
                return Math.Abs(x) > 1 || Math.Abs(y) > 1 ? "pixel" : "normalized";
        }
    }

    /// <summary>
    /// Maps a point from the given coordinate space in a screenshot of
    /// (imageWidth x imageHeight) to physical screen pixels inside the capture
    /// bounds. The result is always clamped to the bounds.
    /// </summary>
    public static (int X, int Y) ResolvePoint(
        double x, double y, string? space,
        int imageWidth, int imageHeight,
        int boundsX, int boundsY, int boundsWidth, int boundsHeight)
    {
        var resolved = ResolveSpace(space, x, y);
        double nx, ny;
        switch (resolved)
        {
            case "norm1000":
                nx = x / 1000.0;
                ny = y / 1000.0;
                break;
            case "normalized":
                nx = x;
                ny = y;
                break;
            default:
                nx = imageWidth > 0 ? x / imageWidth : 0.0;
                ny = imageHeight > 0 ? y / imageHeight : 0.0;
                break;
        }

        var sx = boundsX + (int)Math.Round(nx * boundsWidth);
        var sy = boundsY + (int)Math.Round(ny * boundsHeight);
        sx = Math.Clamp(sx, boundsX, boundsX + Math.Max(0, boundsWidth - 1));
        sy = Math.Clamp(sy, boundsY, boundsY + Math.Max(0, boundsHeight - 1));
        return (sx, sy);
    }

    private static bool IsInRange(double x, double y, string space, int imageWidth, int imageHeight)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) return false;
        switch (space)
        {
            case "norm1000":
                return x >= 0 && x <= 1000 && y >= 0 && y <= 1000;
            case "normalized":
                return x >= 0 && x <= 1 && y >= 0 && y <= 1;
            default:
                return x >= 0 && (imageWidth <= 0 || x <= imageWidth) &&
                       y >= 0 && (imageHeight <= 0 || y <= imageHeight);
        }
    }

    /// <summary>
    /// Parses a grounding reply (JSON, optionally fenced) into screen pixels.
    /// Returns null when the reply is malformed or out of range; returns a
    /// result with Found=false when the model reported no match.
    /// </summary>
    public static GroundingResult? Parse(
        string? json,
        int imageWidth, int imageHeight,
        int boundsX, int boundsY, int boundsWidth, int boundsHeight)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        var text = json.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var kept = new System.Collections.Generic.List<string>();
            foreach (var line in lines)
            {
                if (!line.StartsWith("```", StringComparison.Ordinal)) kept.Add(line);
            }
            text = string.Join("\n", kept).Trim();
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;

        try
        {
            using var doc = JsonDocument.Parse(text.Substring(start, end - start + 1));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var explicitSpace = ReadString(root, "space") ?? ReadString(root, "coordinate_space");

            if (TryGet(root, "found", out var foundEl) && foundEl.ValueKind == JsonValueKind.False)
            {
                return new GroundingResult { Found = false, Space = ResolveSpace(explicitSpace) };
            }

            double? px = null;
            double? py = null;
            if (TryGet(root, "point", out var point) &&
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

            if ((px == null || py == null) &&
                TryGet(root, "x", out _) && TryGet(root, "y", out _))
            {
                px = ReadNumber(root, "x");
                py = ReadNumber(root, "y");
            }

            // Bounds: {x,y,width,height} or [x0,y0,x1,y1].
            double? bx0 = null, by0 = null, bx1 = null, by1 = null;
            var hasBounds = false;
            var boundsIsObject = false;
            if (TryGet(root, "bounds", out var bounds) &&
                (bounds.ValueKind == JsonValueKind.Object || bounds.ValueKind == JsonValueKind.Array))
            {
                hasBounds = true;
                boundsIsObject = bounds.ValueKind == JsonValueKind.Object;
            }
            else if (TryGet(root, "bbox", out var bbox) &&
                     (bbox.ValueKind == JsonValueKind.Object || bbox.ValueKind == JsonValueKind.Array))
            {
                bounds = bbox;
                hasBounds = true;
                boundsIsObject = bbox.ValueKind == JsonValueKind.Object;
            }

            if (hasBounds)
            {
                if (boundsIsObject)
                {
                    var x = ReadNumber(bounds, "x");
                    var y = ReadNumber(bounds, "y");
                    var w = ReadNumber(bounds, "width") ?? ReadNumber(bounds, "w");
                    var h = ReadNumber(bounds, "height") ?? ReadNumber(bounds, "h");
                    if (x != null && y != null && w != null && h != null && w > 0 && h > 0)
                    {
                        bx0 = x;
                        by0 = y;
                        bx1 = x + w;
                        by1 = y + h;
                    }
                }
                else if (bounds.GetArrayLength() >= 4)
                {
                    var x0 = ReadNumberAt(bounds, 0);
                    var y0 = ReadNumberAt(bounds, 1);
                    var x1 = ReadNumberAt(bounds, 2);
                    var y1 = ReadNumberAt(bounds, 3);
                    if (x0 != null && y0 != null && x1 != null && y1 != null && x1 > x0 && y1 > y0)
                    {
                        bx0 = x0;
                        by0 = y0;
                        bx1 = x1;
                        by1 = y1;
                    }
                }
            }

            // Only a box was returned: click its centre.
            if ((px == null || py == null) && bx0 != null && by0 != null && bx1 != null && by1 != null)
            {
                px = (bx0 + bx1) / 2.0;
                py = (by0 + by1) / 2.0;
            }

            if (px == null || py == null) return null;

            var space = ResolveSpace(explicitSpace, px.Value, py.Value);
            if (!IsInRange(px.Value, py.Value, space, imageWidth, imageHeight)) return null;

            var (sx, sy) = ResolvePoint(
                px.Value, py.Value, space,
                imageWidth, imageHeight,
                boundsX, boundsY, boundsWidth, boundsHeight);

            if (bx0 != null && by0 != null && bx1 != null && by1 != null &&
                IsInRange(bx0.Value, by0.Value, space, imageWidth, imageHeight) &&
                IsInRange(bx1.Value, by1.Value, space, imageWidth, imageHeight))
            {
                var (l, t) = ResolvePoint(
                    bx0.Value, by0.Value, space,
                    imageWidth, imageHeight,
                    boundsX, boundsY, boundsWidth, boundsHeight);
                var (r, b) = ResolvePoint(
                    bx1.Value, by1.Value, space,
                    imageWidth, imageHeight,
                    boundsX, boundsY, boundsWidth, boundsHeight);
                return new GroundingResult
                {
                    Found = true,
                    ScreenX = sx,
                    ScreenY = sy,
                    HasBounds = true,
                    Left = l,
                    Top = t,
                    Width = Math.Max(1, r - l),
                    Height = Math.Max(1, b - t),
                    Space = space,
                };
            }

            return new GroundingResult { Found = true, ScreenX = sx, ScreenY = sy, Space = space };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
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

    private static string? ReadString(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static double? ReadNumber(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return null;
    }

    private static double? ReadNumberAt(JsonElement array, int index)
    {
        if (array.ValueKind != JsonValueKind.Array || index >= array.GetArrayLength()) return null;
        var value = array[index];
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return null;
    }
}
