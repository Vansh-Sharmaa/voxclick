using System;
using System.Collections.Generic;
using Windows.Graphics;

namespace VoxClick.Windows;

/// <summary>
/// Coordinate math and one-shot state for "Ask about an area" and
/// "Circle while talking".
/// </summary>
public static class RegionMath
{
    public static RectInt32? DipStrokeToPhysicalBox(
        IReadOnlyList<(double X, double Y)> dipPoints,
        RectInt32 displayBounds,
        double scale,
        int minSizePx = 12,
        int paddingPx = 8)
    {
        if (dipPoints == null || dipPoints.Count < 3 || scale <= 0)
            return null;

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (x, y) in dipPoints)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        int pxLeft = displayBounds.X + (int)Math.Round(minX * scale) - paddingPx;
        int pxTop = displayBounds.Y + (int)Math.Round(minY * scale) - paddingPx;
        int pxRight = displayBounds.X + (int)Math.Round(maxX * scale) + paddingPx;
        int pxBottom = displayBounds.Y + (int)Math.Round(maxY * scale) + paddingPx;

        int clampedLeft = Math.Max(displayBounds.X, pxLeft);
        int clampedTop = Math.Max(displayBounds.Y, pxTop);
        int clampedRight = Math.Min(displayBounds.X + displayBounds.Width, pxRight);
        int clampedBottom = Math.Min(displayBounds.Y + displayBounds.Height, pxBottom);

        int w = clampedRight - clampedLeft;
        int h = clampedBottom - clampedTop;
        if (w < minSizePx || h < minSizePx)
            return null;

        return new RectInt32(clampedLeft, clampedTop, w, h);
    }
}

public sealed class AreaCropController
{
    public bool IsAreaModeActive { get; private set; }
    public RectInt32? ActiveRegion { get; private set; }

    public void SetRegion(RectInt32? rect)
    {
        if (rect is { Width: > 0, Height: > 0 } r)
        {
            ActiveRegion = r;
            IsAreaModeActive = true;
        }
        else
        {
            Cancel();
        }
    }

    public double[]? AttachCropIfActive(RectInt32 displayBounds)
    {
        if (!IsAreaModeActive || ActiveRegion is not { Width: > 0, Height: > 0 } r)
            return null;
        double x = Math.Max(0, r.X - displayBounds.X);
        double y = Math.Max(0, r.Y - displayBounds.Y);
        return new[] { x, y, (double)r.Width, (double)r.Height };
    }

    public void ConsumeAfterSend() => Cancel();

    public void Cancel()
    {
        ActiveRegion = null;
        IsAreaModeActive = false;
    }
}
