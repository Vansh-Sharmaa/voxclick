using System;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

/// <summary>A tiny 32x18 screen sample (BGRA) used for change detection and diffing.</summary>
internal sealed class ScreenGrid
{
    public int Cols { get; init; }
    public int Rows { get; init; }
    public byte[] Pixels { get; init; } = Array.Empty<byte>();
    public long Hash { get; init; }
}

/// <summary>
/// Cheap screen capture and pure screen-diff verification. StretchBlt scales
/// the capture area into a 32x18 DIB in ~1-3 ms (GetPixel sampling took
/// seconds on this machine), then compares per-cell channel deltas so waits
/// can verify a real visual change instead of sleeping a fixed duration.
/// </summary>
internal static class ScreenDiff
{
    public const int GridCols = 32;
    public const int GridRows = 18;
    public const double DefaultChangedThreshold = 0.002;
    public const int DefaultPixelTolerance = 24;

    private const uint SrcCopy = 0x00CC0020;

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
        IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage,
        out IntPtr bits, IntPtr hSection, uint offset);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    public static ScreenGrid? Capture(global::Windows.Graphics.RectInt32 bounds)
    {
        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return null;
        var memDc = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(hdc);
            if (memDc == IntPtr.Zero) return null;
            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = GridCols,
                biHeight = -GridRows,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            };
            hBitmap = CreateDIBSection(hdc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero) return null;
            var old = SelectObject(memDc, hBitmap);
            SetStretchBltMode(memDc, 3); // COLORONCOLOR: fastest, good enough for change detection
            var ok = StretchBlt(memDc, 0, 0, GridCols, GridRows, hdc,
                bounds.X, bounds.Y, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), SrcCopy);
            GdiFlush();
            SelectObject(memDc, old);
            if (!ok) return null;

            var pixels = new byte[GridCols * GridRows * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new ScreenGrid
            {
                Cols = GridCols,
                Rows = GridRows,
                Pixels = pixels,
                Hash = Hash(pixels),
            };
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    public static long CaptureHash(global::Windows.Graphics.RectInt32 bounds) => Capture(bounds)?.Hash ?? 0;

    public static long Hash(byte[]? pixels)
    {
        if (pixels == null || pixels.Length == 0) return 0;
        long hash = 1469598103934665603L;
        for (var i = 0; i + 2 < pixels.Length; i += 4)
        {
            hash ^= pixels[i];
            hash *= 1099511628211L;
            hash ^= pixels[i + 1];
            hash *= 1099511628211L;
            hash ^= pixels[i + 2];
            hash *= 1099511628211L;
        }
        return hash;
    }

    /// <summary>
    /// Fraction of grid cells whose B/G/R values changed by more than
    /// <paramref name="tolerance"/> between two frames. Invalid or mismatched
    /// frames count as fully changed so a broken capture never reads as "no change".
    /// </summary>
    public static double ChangedFraction(
        byte[]? before,
        byte[]? after,
        int cols,
        int rows,
        int tolerance = DefaultPixelTolerance,
        int startCol = 0,
        int startRow = 0,
        int endCol = -1,
        int endRow = -1)
    {
        if (cols <= 0 || rows <= 0) return 1.0;
        var expected = cols * rows * 4;
        if (before == null || after == null || before.Length != expected || after.Length != expected)
        {
            return 1.0;
        }

        endCol = endCol < 0 ? cols : Math.Min(cols, endCol);
        endRow = endRow < 0 ? rows : Math.Min(rows, endRow);
        startCol = Math.Clamp(startCol, 0, cols);
        startRow = Math.Clamp(startRow, 0, rows);
        if (startCol >= endCol || startRow >= endRow) return 0;

        var total = 0;
        var changed = 0;
        for (var y = startRow; y < endRow; y++)
        {
            for (var x = startCol; x < endCol; x++)
            {
                total++;
                var offset = (y * cols + x) * 4;
                var db = Math.Abs(before[offset] - after[offset]);
                var dg = Math.Abs(before[offset + 1] - after[offset + 1]);
                var dr = Math.Abs(before[offset + 2] - after[offset + 2]);
                if (db > tolerance || dg > tolerance || dr > tolerance) changed++;
            }
        }
        return total == 0 ? 0 : changed / (double)total;
    }

    public static bool IsChanged(
        byte[]? before,
        byte[]? after,
        int cols,
        int rows,
        double threshold = DefaultChangedThreshold,
        int tolerance = DefaultPixelTolerance)
        => ChangedFraction(before, after, cols, rows, tolerance) >= threshold;

    public static double ChangedFraction(ScreenGrid? before, ScreenGrid? after)
    {
        if (before == null || after == null) return 1.0;
        if (before.Cols != after.Cols || before.Rows != after.Rows) return 1.0;
        return ChangedFraction(before.Pixels, after.Pixels, before.Cols, before.Rows);
    }

    public static bool IsChanged(ScreenGrid? before, ScreenGrid? after, double threshold = DefaultChangedThreshold)
        => ChangedFraction(before, after) >= threshold;

    /// <summary>
    /// Computes the screen-space bounding box of changed 32x18 grid cells in ~1-3 ms.
    /// Returns null when no cell changed beyond <paramref name="tolerance"/>.
    /// </summary>
    public static global::Windows.Graphics.RectInt32? ChangedBounds(
        ScreenGrid? before,
        ScreenGrid? after,
        int screenWidth,
        int screenHeight,
        int tolerance = DefaultPixelTolerance)
    {
        if (screenWidth <= 0 || screenHeight <= 0) return null;
        if (before == null || after == null || before.Cols != after.Cols || before.Rows != after.Rows)
            return new global::Windows.Graphics.RectInt32(0, 0, screenWidth, screenHeight);

        var cols = before.Cols;
        var rows = before.Rows;
        var minX = cols;
        var minY = rows;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var offset = (y * cols + x) * 4;
                var db = Math.Abs(before.Pixels[offset] - after.Pixels[offset]);
                var dg = Math.Abs(before.Pixels[offset + 1] - after.Pixels[offset + 1]);
                var dr = Math.Abs(before.Pixels[offset + 2] - after.Pixels[offset + 2]);
                if (db > tolerance || dg > tolerance || dr > tolerance)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (maxX < 0 || maxY < 0) return null;

        var x0 = Math.Clamp((int)Math.Floor(minX * (double)screenWidth / cols), 0, screenWidth - 1);
        var y0 = Math.Clamp((int)Math.Floor(minY * (double)screenHeight / rows), 0, screenHeight - 1);
        var x1 = Math.Clamp((int)Math.Ceiling((maxX + 1) * (double)screenWidth / cols), x0 + 1, screenWidth);
        var y1 = Math.Clamp((int)Math.Ceiling((maxY + 1) * (double)screenHeight / rows), y0 + 1, screenHeight);
        return new global::Windows.Graphics.RectInt32(x0, y0, x1 - x0, y1 - y0);
    }
}
