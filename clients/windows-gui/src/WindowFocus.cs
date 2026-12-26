using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace VoxClick.Windows;

/// <summary>
/// Local fast path for "focus &lt;window&gt;": finds an open top-level window by
/// title or process name and brings it to the foreground without asking a
/// model. A small in-memory index of recently focused windows is checked first
/// so repeated "switch to chrome"/"focus slack" commands skip the window walk.
/// Returns false when no window matches so the caller can fall back to the agent.
/// </summary>
internal static class WindowFocus
{
    private const int SwRestore = 9;
    private const byte VkMenu = 0x12;
    private const uint KeyEventKeyUp = 0x0002;
    private const int MaxRecent = 12;

    private sealed class RecentWindow
    {
        public IntPtr Hwnd;
        public string Title = "";
        public string Process = "";
    }

    private static readonly object RecentGate = new();
    private static readonly List<RecentWindow> Recent = new();

    public static bool TryFocus(string label, out string matchedTitle, bool excludeOwnProcess = true)
    {
        matchedTitle = string.Empty;
        var best = FindBest(label, excludeOwnProcess, out var bestTitle);
        if (best == IntPtr.Zero) return false;

        if (!Activate(best)) return false;
        matchedTitle = bestTitle;
        GetWindowThreadProcessId(best, out var bestPid);
        Remember(best, bestTitle, ProcessName(bestPid));
        return true;
    }

    /// <summary>Side-effect-free probe: true when an open window matches the label.</summary>
    public static bool HasMatch(string label, out string matchedTitle) =>
        FindBest(label, excludeOwnProcess: true, out matchedTitle) != IntPtr.Zero;

    /// <summary>Resolves a label to a live top-level window handle without focusing it.</summary>
    public static bool TryFind(string label, out IntPtr hwnd, out string matchedTitle, bool excludeOwnProcess = true)
    {
        hwnd = FindBest(label ?? string.Empty, excludeOwnProcess, out matchedTitle);
        return hwnd != IntPtr.Zero;
    }

    public static IntPtr ForegroundWindow => GetForegroundWindow();

    /// <summary>One open top-level window, for the app catalog.</summary>
    public sealed record OpenWindow(IntPtr Hwnd, string Title, string Process, bool Minimized);

    /// <summary>
    /// Every visible top-level window with a title (optionally without our own),
    /// minimized ones included, sorted by process then title. Read-only: it
    /// never focuses or restores anything.
    /// </summary>
    public static IReadOnlyList<OpenWindow> List(bool excludeOwnProcess = true)
    {
        var ownPid = (uint)Environment.ProcessId;
        var processByPid = new Dictionary<uint, string>();
        var found = new List<OpenWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var title = ReadTitle(hwnd);
            if (title.Length == 0) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (excludeOwnProcess && pid == ownPid) return true;
            if (!processByPid.TryGetValue(pid, out var process))
            {
                process = ProcessName(pid);
                processByPid[pid] = process;
            }

            found.Add(new OpenWindow(hwnd, title, process, IsIconic(hwnd)));
            return true;
        }, IntPtr.Zero);
        found.Sort((a, b) =>
        {
            var byProcess = string.Compare(a.Process, b.Process, StringComparison.OrdinalIgnoreCase);
            return byProcess != 0 ? byProcess : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        });
        return found;
    }

    /// <summary>Bring one window to the front, restoring it first if minimized.</summary>
    public static bool Focus(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        if (!Activate(hwnd)) return false;
        Remember(hwnd, ReadTitle(hwnd), "");
        return true;
    }

    private static IntPtr FindBest(string label, bool excludeOwnProcess, out string matchedTitle)
    {
        matchedTitle = string.Empty;
        var wanted = UiaMatch.NormalizeWindowLabel(label);
        if (wanted.Length == 0) return IntPtr.Zero;
        var ownPid = (uint)Environment.ProcessId;

        IntPtr best = IntPtr.Zero;
        var bestScore = 0;
        var bestTitle = string.Empty;

        // 1) Recently focused windows first: no top-level window walk.
        RecentWindow[] snapshot;
        lock (RecentGate) { snapshot = Recent.ToArray(); }
        List<IntPtr>? stale = null;
        foreach (var entry in snapshot)
        {
            if (!IsWindow(entry.Hwnd) || !IsWindowVisible(entry.Hwnd))
            {
                (stale ??= new List<IntPtr>()).Add(entry.Hwnd);
                continue;
            }

            GetWindowThreadProcessId(entry.Hwnd, out var pid);
            if (excludeOwnProcess && pid == ownPid) continue;

            var title = ReadTitle(entry.Hwnd);
            if (title.Length == 0) title = entry.Title;
            if (title.Length == 0) continue;

            var score = ScoreWindow(title, entry.Process, wanted);
            if (score > bestScore)
            {
                bestScore = score;
                best = entry.Hwnd;
                bestTitle = title;
            }
        }
        if (stale != null)
        {
            lock (RecentGate) { Recent.RemoveAll(r => stale.Contains(r.Hwnd)); }
        }

        // 2) Full visible-window scan on a miss.
        if (best == IntPtr.Zero)
        {
            var processByPid = new Dictionary<uint, string>();
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                var title = ReadTitle(hwnd);
                if (title.Length == 0) return true;

                GetWindowThreadProcessId(hwnd, out var pid);
                if (excludeOwnProcess && pid == ownPid) return true;

                var score = UiaMatch.WindowScore(title, wanted);
                if (score == 0)
                {
                    if (!processByPid.TryGetValue(pid, out var process))
                    {
                        process = ProcessName(pid);
                        processByPid[pid] = process;
                    }
                    score = UiaMatch.WindowScore(process, wanted);
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = hwnd;
                    bestTitle = title;
                }
                return true;
            }, IntPtr.Zero);
        }

        if (best == IntPtr.Zero) return IntPtr.Zero;

        matchedTitle = bestTitle;
        return best;
    }

    private static bool Activate(IntPtr hwnd)
    {
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        if (!SetForegroundWindow(hwnd))
        {
            // Foreground lock: a tap of Alt lets us hand focus over.
            keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
            SetForegroundWindow(hwnd);
            keybd_event(VkMenu, 0, KeyEventKeyUp, UIntPtr.Zero);
            // Let the Alt key-up finish before any text is typed, or the
            // first letter can be read as an Alt menu shortcut.
            Thread.Sleep(40);
        }

        BringWindowToTop(hwnd);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (IsForeground(hwnd)) return true;
            Thread.Sleep(10);
        }
        return IsForeground(hwnd);
    }

    internal static bool IsForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var foreground = GetForegroundWindow();
        if (foreground == hwnd) return true;
        if (foreground == IntPtr.Zero) return false;
        return GetAncestor(foreground, 2) == hwnd || GetAncestor(hwnd, 2) == foreground;
    }

    private static int ScoreWindow(string title, string process, string wanted)
    {
        var score = UiaMatch.WindowScore(title, wanted);
        if (score == 0 && !string.IsNullOrWhiteSpace(process))
        {
            score = UiaMatch.WindowScore(process, wanted);
        }
        return score;
    }

    private static void Remember(IntPtr hwnd, string title, string process)
    {
        if (hwnd == IntPtr.Zero) return;
        lock (RecentGate)
        {
            Recent.RemoveAll(r => r.Hwnd == hwnd);
            Recent.Insert(0, new RecentWindow { Hwnd = hwnd, Title = title, Process = process });
            if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        }
    }

    private static string ReadTitle(IntPtr hwnd)
    {
        try
        {
            var length = GetWindowTextLengthW(hwnd);
            if (length <= 0) return string.Empty;
            var sb = new StringBuilder(length + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            return sb.ToString().Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ProcessName(uint pid)
    {
        if (pid == 0) return string.Empty;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
