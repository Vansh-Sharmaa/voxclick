using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Freefall.Windows;

public enum WindowSlot
{
    Full,
    Left,
    Right,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

/// <summary>
/// Native Win32 window tiling helper: halves, quarters, auto-grid, named
/// placement and slot swapping, aware of the monitor a window is on.
/// </summary>
public static class WindowLayout
{
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_RESTORE = 9;
    private const int SW_MAXIMIZE = 3;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private static readonly Regex PlacementPattern = new(
        @"^(open|launch|start|move|put|send)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GridPattern = new(
        @"^(?:open|launch|start)\s+(?:\d+|two|three|four)\s+(?:browsers?|windows?|apps?)(?:\s+side\s+by\s+side)?[\s,;:-]+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TargetWithSlotPattern = new(
        @"^(.+?)\s+(?:to|at|in|into|on)\s+(?:the\s+)?(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly (string Phrase, WindowSlot Slot)[] SlotPhrases =
    {
        ("top left", WindowSlot.TopLeft),
        ("top-left", WindowSlot.TopLeft),
        ("upper left", WindowSlot.TopLeft),
        ("top right", WindowSlot.TopRight),
        ("top-right", WindowSlot.TopRight),
        ("upper right", WindowSlot.TopRight),
        ("bottom left", WindowSlot.BottomLeft),
        ("bottom-left", WindowSlot.BottomLeft),
        ("lower left", WindowSlot.BottomLeft),
        ("bottom right", WindowSlot.BottomRight),
        ("bottom-right", WindowSlot.BottomRight),
        ("lower right", WindowSlot.BottomRight),
        ("full screen", WindowSlot.Full),
        ("left side", WindowSlot.Left),
        ("left half", WindowSlot.Left),
        ("right side", WindowSlot.Right),
        ("right half", WindowSlot.Right),
        ("left", WindowSlot.Left),
        ("right", WindowSlot.Right),
    };

    private static readonly WindowSlot[] DefaultGridSlots =
    {
        WindowSlot.TopLeft, WindowSlot.TopRight, WindowSlot.BottomLeft, WindowSlot.BottomRight
    };

    public static RectInt32 WorkArea() =>
        DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);

    /// <summary>Work area of the monitor that shows `hwnd` (primary when unknown).</summary>
    public static RectInt32 WorkAreaFor(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        var work = info.rcWork;
                        var width = work.Right - work.Left;
                        var height = work.Bottom - work.Top;
                        if (width > 0 && height > 0)
                        {
                            return new RectInt32(work.Left, work.Top, width, height);
                        }
                    }
                }
            }
            catch { }
        }
        return WorkArea();
    }

    public static RectInt32 BoundsForSlot(WindowSlot slot, RectInt32 area)
    {
        int hw = area.Width / 2;
        int hh = area.Height / 2;
        return slot switch
        {
            WindowSlot.Left => new RectInt32(area.X, area.Y, hw, area.Height),
            WindowSlot.Right => new RectInt32(area.X + hw, area.Y, area.Width - hw, area.Height),
            WindowSlot.TopLeft => new RectInt32(area.X, area.Y, hw, hh),
            WindowSlot.TopRight => new RectInt32(area.X + hw, area.Y, area.Width - hw, hh),
            WindowSlot.BottomLeft => new RectInt32(area.X, area.Y + hh, hw, area.Height - hh),
            WindowSlot.BottomRight => new RectInt32(area.X + hw, area.Y + hh, area.Width - hw, area.Height - hh),
            _ => area
        };
    }

    public static bool TryParseSlot(string phrase, out WindowSlot slot)
    {
        slot = WindowSlot.Full;
        if (string.IsNullOrWhiteSpace(phrase)) return false;
        var p = phrase.Trim().ToLowerInvariant();
        if (p.Contains("top left") || p.Contains("top-left") || p.Contains("upper left")) { slot = WindowSlot.TopLeft; return true; }
        if (p.Contains("top right") || p.Contains("top-right") || p.Contains("upper right")) { slot = WindowSlot.TopRight; return true; }
        if (p.Contains("bottom left") || p.Contains("bottom-left") || p.Contains("lower left")) { slot = WindowSlot.BottomLeft; return true; }
        if (p.Contains("bottom right") || p.Contains("bottom-right") || p.Contains("lower right")) { slot = WindowSlot.BottomRight; return true; }
        if (p.Contains("left")) { slot = WindowSlot.Left; return true; }
        if (p.Contains("right")) { slot = WindowSlot.Right; return true; }
        if (p.Contains("full") || p.Contains("max")) { slot = WindowSlot.Full; return true; }
        return false;
    }

    public static void Place(IntPtr hWnd, WindowSlot slot, RectInt32? workArea = null)
    {
        if (hWnd == IntPtr.Zero) return;
        if (slot == WindowSlot.Full)
        {
            ShowWindow(hWnd, SW_MAXIMIZE);
            return;
        }
        ShowWindow(hWnd, SW_RESTORE);
        var b = BoundsForSlot(slot, workArea ?? WorkAreaFor(hWnd));
        SetWindowPos(hWnd, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static IntPtr ForegroundWindow() => GetForegroundWindow();

    public static bool IsVoxClickWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var title = TitleOf(hwnd);
        return title.Length == 0 || title.Contains("VoxClick", StringComparison.OrdinalIgnoreCase);
    }

    public static IntPtr FindWindowByTitle(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return IntPtr.Zero;
        var wanted = name.Trim().ToLowerInvariant();
        foreach (var hwnd in ListVisibleWindows(12))
        {
            var title = TitleOf(hwnd).ToLowerInvariant();
            if (title.Contains(wanted)) return hwnd;
        }
        return IntPtr.Zero;
    }

    /// <summary>Visible top-level windows with titles, newest z-order first, at most `max`.</summary>
    public static List<IntPtr> ListVisibleWindows(int max = 8)
    {
        var list = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (list.Count >= max) return false;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            var title = TitleOf(hwnd);
            if (title.Length == 0 || title.Contains("VoxClick", StringComparison.OrdinalIgnoreCase)) return true;
            if (title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase)) return true;
            list.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static string TitleOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    public static RectInt32 RectOf(IntPtr hwnd)
    {
        return GetWindowRect(hwnd, out var rect)
            ? new RectInt32(rect.Left, rect.Top, Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top))
            : new RectInt32(0, 0, 0, 0);
    }

    private static bool CenterInside(RectInt32 inner, RectInt32 outer)
    {
        if (inner.Width <= 0 || inner.Height <= 0) return false;
        var cx = inner.X + inner.Width / 2;
        var cy = inner.Y + inner.Height / 2;
        return cx >= outer.X && cx < outer.X + outer.Width && cy >= outer.Y && cy < outer.Y + outer.Height;
    }

    /// <summary>Window currently sitting in `slot` on the target monitor, if any.</summary>
    public static IntPtr SlotOccupant(WindowSlot slot, IntPtr exclude, RectInt32 area)
    {
        if (slot == WindowSlot.Full) return IntPtr.Zero;
        var bounds = BoundsForSlot(slot, area);
        var workArea = (long)area.Width * area.Height;
        foreach (var hwnd in ListVisibleWindows(16))
        {
            if (hwnd == exclude) continue;
            var rect = RectOf(hwnd);
            if (workArea > 0 && (long)rect.Width * rect.Height > workArea * 92 / 100) continue;
            if (CenterInside(rect, bounds)) return hwnd;
        }
        return IntPtr.Zero;
    }

    /// <summary>Auto-tiles 1 window full, 2 side-by-side, or 3-4 windows into quarters.</summary>
    public static void AutoTile(IReadOnlyList<IntPtr> windows, RectInt32? workArea = null)
    {
        if (windows == null || windows.Count == 0) return;
        var area = workArea ?? WorkAreaFor(windows[0]);
        WindowSlot[] layout = windows.Count switch
        {
            1 => new[] { WindowSlot.Full },
            2 => new[] { WindowSlot.Left, WindowSlot.Right },
            3 => new[] { WindowSlot.Left, WindowSlot.TopRight, WindowSlot.BottomRight },
            _ => new[] { WindowSlot.TopLeft, WindowSlot.TopRight, WindowSlot.BottomLeft, WindowSlot.BottomRight }
        };

        int n = Math.Min(windows.Count, layout.Length);
        for (int i = 0; i < n; i++)
        {
            Place(windows[i], layout[i], area);
        }
    }

    /// <summary>
    /// Moves targetHwnd into targetSlot. If occupantHwnd is provided and non-zero,
    /// swaps occupantHwnd into targetHwnd's previous rectangle.
    /// </summary>
    public static void MoveAndSwap(IntPtr targetHwnd, WindowSlot targetSlot, IntPtr occupantHwnd = default, RectInt32? workArea = null)
    {
        if (targetHwnd == IntPtr.Zero) return;
        var area = workArea ?? WorkAreaFor(targetHwnd);
        bool hadPrev = GetWindowRect(targetHwnd, out var prev);
        Place(targetHwnd, targetSlot, area);
        if (occupantHwnd != IntPtr.Zero && occupantHwnd != targetHwnd && hadPrev)
        {
            ShowWindow(occupantHwnd, SW_RESTORE);
            SetWindowPos(
                occupantHwnd,
                IntPtr.Zero,
                prev.Left,
                prev.Top,
                Math.Max(100, prev.Right - prev.Left),
                Math.Max(100, prev.Bottom - prev.Top),
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
    }

    public static bool TryMoveNamedToSlot(string name, WindowSlot slot, out string status)
    {
        status = "";
        var target = FindWindowByTitle(name);
        if (target == IntPtr.Zero) return false;
        var area = WorkAreaFor(target);
        var occupant = SlotOccupant(slot, target, area);
        MoveAndSwap(target, slot, occupant, area);
        status = occupant != IntPtr.Zero ? $"Moved to {slot} (swapped)" : $"Moved to {slot}";
        return true;
    }

    /// <summary>
    /// Parses "open YouTube at the top right" or "move YouTube to the top
    /// left" into (verb, target, slot).
    /// </summary>
    public static bool TryParsePlacementCommand(string? text, out string verb, out string target, out WindowSlot slot)
    {
        verb = "";
        target = "";
        slot = WindowSlot.Full;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimEnd('.', '!', '?');
        var m = PlacementPattern.Match(s);
        if (!m.Success) return false;
        var word = m.Groups[1].Value.ToLowerInvariant();
        verb = word is "move" or "put" or "send" ? "move" : "open";
        var body = m.Groups[2].Value.Trim();
        var at = TargetWithSlotPattern.Match(body);
        string candidate;
        if (at.Success && TryParseSlot(at.Groups[2].Value, out var parsed))
        {
            candidate = at.Groups[1].Value.Trim();
            slot = parsed;
        }
        else if (TryExtractSlot(body, out var extracted, out var rest))
        {
            candidate = rest;
            slot = extracted;
        }
        else
        {
            return false;
        }
        candidate = Regex.Replace(candidate, @"^(?:the|my)\s+", "", RegexOptions.IgnoreCase).Trim();
        if (candidate.Length == 0) return false;
        if (candidate.Equals("window", StringComparison.OrdinalIgnoreCase) ||
            candidate.Equals("this window", StringComparison.OrdinalIgnoreCase))
        {
            return false; // foreground-window snap is WindowTiling's job
        }
        target = candidate;
        return true;
    }

    /// <summary>
    /// Parses "open 4 browsers, top left YouTube, top right GitHub, bottom
    /// left ChatGPT, bottom right Instagram" into target + slot placements.
    /// </summary>
    public static bool TryParseOpenGrid(string? text, out List<(string Target, WindowSlot Slot)> placements)
    {
        placements = new List<(string Target, WindowSlot Slot)>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimEnd('.', '!', '?');
        var m = GridPattern.Match(s);
        if (!m.Success) return false;
        var parts = Regex.Split(m.Groups[1].Value, @"\s*(?:,|;|\band\b)\s*", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
        if (parts.Count == 0) return false;

        var used = new HashSet<WindowSlot>();
        var pending = new List<string>();
        foreach (var part in parts)
        {
            if (TryExtractSlot(part, out var slot, out var target) && target.Length > 0)
            {
                if (used.Add(slot)) placements.Add((target, slot));
            }
            else
            {
                pending.Add(part);
            }
        }
        var slotIndex = 0;
        foreach (var target in pending)
        {
            while (slotIndex < DefaultGridSlots.Length && used.Contains(DefaultGridSlots[slotIndex])) slotIndex++;
            if (slotIndex >= DefaultGridSlots.Length) break;
            var slot = DefaultGridSlots[slotIndex++];
            used.Add(slot);
            placements.Add((target, slot));
        }
        return placements.Count > 0;
    }

    /// <summary>
    /// Parses "open YouTube at top left and GitHub at top right" into one
    /// placement per clause (two or more). Single placements stay with
    /// <see cref="TryParsePlacementCommand"/>.
    /// </summary>
    public static bool TryParseOpenPlacements(string? text, out List<(string Target, WindowSlot Slot)> placements)
    {
        placements = new List<(string Target, WindowSlot Slot)>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimEnd('.', '!', '?');
        var m = PlacementPattern.Match(s);
        if (!m.Success) return false;
        var word = m.Groups[1].Value.ToLowerInvariant();
        if (word is not ("open" or "launch" or "start")) return false;
        var parts = Regex.Split(m.Groups[2].Value, @"\s*(?:,|;|\band\b|\bthen\b)\s*", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
        if (parts.Count < 2) return false;
        foreach (var part in parts)
        {
            if (!TryExtractSlot(part, out var slot, out var target) || target.Length == 0)
            {
                placements.Clear();
                return false;
            }
            placements.Add((target, slot));
        }
        return placements.Count >= 2;
    }

    private static bool TryExtractSlot(string text, out WindowSlot slot, out string target)
    {
        slot = WindowSlot.Full;
        target = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cleaned = text.Trim();
        foreach (var (phrase, candidateSlot) in SlotPhrases)
        {
            var match = Regex.Match(cleaned, @"\b" + Regex.Escape(phrase) + @"\b", RegexOptions.IgnoreCase);
            if (!match.Success) continue;
            var removed = cleaned.Remove(match.Index, match.Length);
            removed = Regex.Replace(removed, @"\b(?:corner|side|half|screen)\b", "", RegexOptions.IgnoreCase);
            removed = Regex.Replace(removed, @"\b(?:to|at|in|into|on|the)\b", " ", RegexOptions.IgnoreCase);
            removed = Regex.Replace(removed, @"\s+", " ").Trim(' ', ',', '-', ':', ';');
            if (removed.Length == 0) continue;
            slot = candidateSlot;
            target = removed;
            return true;
        }
        return false;
    }
}
