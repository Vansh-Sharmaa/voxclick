using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VoxClick.Windows.UI;

/// <summary>Visual state of the tray icon.</summary>
public enum AppIconState
{
    Idle,
    Active,
    Error,
}

/// <summary>
/// Draws the monochrome VoxClick mark for the system tray and applies the
/// generated app icon to app windows. All colors come from the theme palette
/// and the mark geometry matches <see cref="AppIcons"/> (AppIconKind.Mark).
/// </summary>
public static class AppIconArt
{
    private const float ViewUnits = 24f;
    private const float MarkLift = 1.9f;
    private const int SmCxSmIcon = 49;

    private static readonly int[] TraySizes = { 16, 20, 24, 28, 32, 40, 48, 64 };

    private static readonly string LightInkHex = ThemePalette.Dark.TextPrimary;
    private static readonly string DarkInkHex = ThemePalette.Light.TextPrimary;

    public static string AppIconPath =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "VoxClick.ico");

    /// <summary>
    /// Taskbar/tray background theme. Uses the shell's SystemUsesLightTheme
    /// value (not AppsUseLightTheme) so the glyph contrasts with the tray.
    /// </summary>
    public static bool IsTaskbarLight()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme",
                null);
            if (value is int light) return light != 0;
        }
        catch
        {
            // Missing registry values fall back to the resolved app theme.
        }

        return ThemeManager.CurrentTheme == AppTheme.Light;
    }

    public static Color InkForTaskbar(bool lightTaskbar) =>
        DrawingColor(lightTaskbar ? DarkInkHex : LightInkHex);

    public static Color InverseInkForTaskbar(bool lightTaskbar) =>
        DrawingColor(lightTaskbar ? LightInkHex : DarkInkHex);

    /// <summary>
    /// Renders one tray icon state. Idle is a bare glyph, Active is an
    /// inverted solid badge, Error is an outlined badge.
    /// </summary>
    public static Bitmap RenderTrayBitmap(AppIconState state, bool lightTaskbar, int size)
    {
        if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));

        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighQuality;

        var ink = InkForTaskbar(lightTaskbar);
        var inverse = InverseInkForTaskbar(lightTaskbar);

        if (state == AppIconState.Idle)
        {
            var view = size * 0.92f;
            var offset = (size - view) / 2f;
            DrawMark(
                graphics,
                ink,
                new RectangleF(offset, offset, view, view),
                size <= 24 ? 2.7f : 2.2f,
                1.6f);
            return bitmap;
        }

        var margin = size * 0.035f;
        var box = new RectangleF(margin, margin, size - margin * 2f, size - margin * 2f);
        using var tile = CreateRoundedRect(box, size * 0.24f);

        if (state == AppIconState.Active)
        {
            using var fill = new SolidBrush(ink);
            graphics.FillPath(fill, tile);
        }
        else
        {
            using var outline = new Pen(ink, Math.Max(1f, size * 0.085f))
            {
                LineJoin = LineJoin.Round,
            };
            graphics.DrawPath(outline, tile);
        }

        var innerView = size * 0.66f;
        var innerOffset = (size - innerView) / 2f;
        DrawMark(
            graphics,
            state == AppIconState.Active ? inverse : ink,
            new RectangleF(innerOffset, innerOffset, innerView, innerView),
            2.7f,
            1.7f);
        return bitmap;
    }

    /// <summary>Builds a multi-size ICO stream for one tray icon state.</summary>
    public static byte[] BuildTrayIconData(AppIconState state, bool lightTaskbar)
    {
        var frames = new List<(int Size, byte[] Data)>(TraySizes.Length);
        foreach (var size in TraySizes)
        {
            using var bitmap = RenderTrayBitmap(state, lightTaskbar, size);
            frames.Add((size, EncodeDibFrame(bitmap)));
        }

        return WriteIco(frames);
    }

    public static Icon CreateTrayIcon(AppIconState state, bool lightTaskbar)
    {
        var bytes = BuildTrayIconData(state, lightTaskbar);
        var target = GetSystemMetrics(SmCxSmIcon);
        if (target <= 0) target = 16;

        using var stream = new MemoryStream(bytes, writable: false);
        return new Icon(stream, new Size(target, target));
    }

    /// <summary>Applies the packaged app icon to a WinUI window.</summary>
    public static void ApplyToWindow(Microsoft.UI.Xaml.Window window)
    {
        if (window == null) return;
        try
        {
            var path = AppIconPath;
            if (File.Exists(path))
            {
                window.AppWindow?.SetIcon(path);
            }
        }
        catch
        {
            // Window icons are cosmetic; never let them block window creation.
        }
    }

    private static void DrawMark(
        Graphics graphics,
        Color ink,
        RectangleF viewport,
        float strokeUnits,
        float dotRadiusUnits)
    {
        var scale = viewport.Width / ViewUnits;
        var originX = viewport.X;
        var originY = viewport.Y;

        PointF Map(float x, float y) =>
            new(originX + x * scale, originY + (y - MarkLift) * scale);

        var left = Map(5.5f, 5.5f);
        var tip = Map(12f, 18.2f);
        var right = Map(18.5f, 5.5f);

        using var pen = new Pen(ink, Math.Max(1f, strokeUnits * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        graphics.DrawLines(pen, new[] { left, tip, right });

        var center = Map(12f, 21.1f);
        var radius = dotRadiusUnits * scale;
        using var dot = new SolidBrush(ink);
        graphics.FillEllipse(dot, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
    }

    private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        var arc = new RectangleF(rect.X, rect.Y, diameter, diameter);
        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = rect.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Color DrawingColor(string hex)
    {
        var color = ThemePalette.ParseHex(hex);
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    private static byte[] EncodeDibFrame(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var pixels = new byte[width * height * 4];
        var rect = new Rectangle(0, 0, width, height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(
                    IntPtr.Add(data.Scan0, y * data.Stride),
                    pixels,
                    y * width * 4,
                    width * 4);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        var maskStride = ((width + 31) / 32) * 4;
        var mask = new byte[maskStride * height];
        for (var y = 0; y < height; y++)
        {
            var sourceRow = y * width * 4;
            var maskRow = (height - 1 - y) * maskStride;
            for (var x = 0; x < width; x++)
            {
                if (pixels[sourceRow + x * 4 + 3] < 128)
                {
                    mask[maskRow + x / 8] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(40);
        writer.Write(width);
        writer.Write(height * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(width * height * 4 + mask.Length);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);

        for (var y = height - 1; y >= 0; y--)
        {
            writer.Write(pixels, y * width * 4, width * 4);
        }
        writer.Write(mask);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] WriteIco(IReadOnlyList<(int Size, byte[] Data)> frames)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Count);

        var offset = 6 + frames.Count * 16;
        foreach (var frame in frames)
        {
            writer.Write((byte)(frame.Size >= 256 ? 0 : frame.Size));
            writer.Write((byte)(frame.Size >= 256 ? 0 : frame.Size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)frame.Data.Length);
            writer.Write((uint)offset);
            offset += frame.Data.Length;
        }

        foreach (var frame in frames)
        {
            writer.Write(frame.Data);
        }

        writer.Flush();
        return stream.ToArray();
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
