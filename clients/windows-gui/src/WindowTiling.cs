using System;

namespace Freefall.Windows;

/// <summary>
/// Fast native Win32 window tiling (halves, quarters, multi-window grid,
/// named spots and swapping) with zero model calls. Placement and monitor
/// work area live in <see cref="WindowLayout"/>.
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
            var windows = WindowLayout.ListVisibleWindows(4);
            if (windows.Count > 0)
            {
                WindowLayout.AutoTile(windows);
                status = windows.Count == 1 ? "Tiled 1 window" : $"Tiled {windows.Count} windows";
                return true;
            }
            return false;
        }
        if (low.Contains("split screen"))
        {
            var windows = WindowLayout.ListVisibleWindows(2);
            if (windows.Count > 0)
            {
                WindowLayout.AutoTile(windows);
                status = windows.Count == 1 ? "Opened full screen" : $"Split {windows.Count} windows";
                return true;
            }
            return false;
        }

        // "open ... at the top right" / "open 4 browsers, ..." are handled by
        // the caller once the app or page exists.
        if (low.StartsWith("open ") || low.StartsWith("launch ") || low.StartsWith("start "))
        {
            return false;
        }

        // "move YouTube to the top left": find the window and swap with the
        // window already sitting there.
        if (WindowLayout.TryParsePlacementCommand(text, out var verb, out var target, out var slot) && verb == "move")
        {
            return WindowLayout.TryMoveNamedToSlot(target, slot, out status);
        }

        var fg = WindowLayout.ForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        var area = WindowLayout.WorkAreaFor(fg);

        if (low.Contains("top left") || low.Contains("top-left") || low.Contains("upper left"))
            return Place(fg, WindowSlot.TopLeft, area, "Snapped top left", out status);
        if (low.Contains("top right") || low.Contains("top-right") || low.Contains("upper right"))
            return Place(fg, WindowSlot.TopRight, area, "Snapped top right", out status);
        if (low.Contains("bottom left") || low.Contains("bottom-left") || low.Contains("lower left"))
            return Place(fg, WindowSlot.BottomLeft, area, "Snapped bottom left", out status);
        if (low.Contains("bottom right") || low.Contains("bottom-right") || low.Contains("lower right"))
            return Place(fg, WindowSlot.BottomRight, area, "Snapped bottom right", out status);
        if (low.Contains("left side") || low.Contains("snap left") || low.EndsWith(" to left"))
            return Place(fg, WindowSlot.Left, area, "Snapped left", out status);
        if (low.Contains("right side") || low.Contains("snap right") || low.EndsWith(" to right"))
            return Place(fg, WindowSlot.Right, area, "Snapped right", out status);
        if (low.Contains("full screen") || low.Contains("maximize") || low.Contains("maximise"))
            return Place(fg, WindowSlot.Full, area, "Maximized", out status);

        return false;
    }

    private static bool Place(IntPtr hwnd, WindowSlot slot, global::Windows.Graphics.RectInt32 area, string label, out string status)
    {
        WindowLayout.Place(hwnd, slot, area);
        status = label;
        return true;
    }
}
