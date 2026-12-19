using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Windowing;

namespace Freefall.Windows;

/// <summary>
/// Fast native Win32 window tiling (halves, quarters, and multi-window grid)
/// with zero model calls.
/// </summary>
public static class WindowTiling
{
    public static bool TryHandle(string text, out string status)
    {
        status = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var low = text.Trim().ToLowerInvariant();

        if (low.Contains("tile windows") || low.Contains("arrange windows") || low.Contains("quarter"))
        {
            var count = TileVisibleWindows(4);
            if (count > 0) { status = $"Tiled {count} windows"; return true; }
            return false;
        }
        if (low.Contains("split screen"))
        {
            var count = TileVisibleWindows(2);
            if (count > 0) { status = $"Split {count} windows"; return true; }
            return false;
        }

        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        var area = DisplayArea.Primary?.WorkArea ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        int hw = area.Width / 2;
        int hh = area.Height / 2;

        if (low.Contains("top left")) return Place(fg, area.X, area.Y, hw, hh, "Snapped top left", out status);
        if (low.Contains("top right")) return Place(fg, area.X + hw, area.Y, hw, hh, "Snapped top right", out status);
        if (low.Contains("bottom left")) return Place(fg, area.X, area.Y + hh, hw, hh, "Snapped bottom left", out status);
        if (low.Contains("bottom right")) return Place(fg, area.X + hw, area.Y + hh, hw, hh, "Snapped bottom right", out status);
        if (low.Contains("left side") || low.Contains("snap left") || low.EndsWith(" to left"))
            return Place(fg, area.X, area.Y, hw, area.Height, "Snapped left", out status);
        if (low.Contains("right side") || low.Contains("snap right") || low.EndsWith(" to right"))
            return Place(fg, area.X + hw, area.Y, hw, area.Height, "Snapped right", out status);

        return false;
    }

    private static bool Place(IntPtr hwnd, int x, int y, int w, int h, string label, out string status)
    {
        ShowWindow(hwnd, 9); // SW_RESTORE
        SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, 0x0040); // SWP_SHOWWINDOW
        status = label;
        return true;
    }

    private static int TileVisibleWindows(int maxWindows)
    {
        var area = DisplayArea.Primary?.WorkArea ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        var list = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (list.Count >= maxWindows) return false;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            var sb = new StringBuilder(128);
            GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title) || title.Contains("VoxClick", StringComparison.OrdinalIgnoreCase)) return true;
            list.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        if (list.Count == 0) return 0;
        int hw = area.Width / 2;
        int hh = area.Height / 2;
        var slots = list.Count <= 2
            ? new[] { (area.X, area.Y, hw, area.Height), (area.X + hw, area.Y, hw, area.Height) }
            : new[]
            {
                (area.X, area.Y, hw, hh),
                (area.X + hw, area.Y, hw, hh),
                (area.X, area.Y + hh, hw, hh),
                (area.X + hw, area.Y + hh, hw, hh)
            };

        for (int i = 0; i < list.Count && i < slots.Length; i++)
        {
            var s = slots[i];
            ShowWindow(list[i], 9);
            SetWindowPos(list[i], IntPtr.Zero, s.Item1, s.Item2, s.Item3, s.Item4, 0x0040);
        }
        return list.Count;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
