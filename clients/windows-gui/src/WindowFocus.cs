using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Freefall.Windows;

/// <summary>
/// Local fast path for "focus &lt;window&gt;": finds an open top-level window by
/// title and brings it to the foreground without asking a model. Returns false
/// when no window matches so the caller can fall back to the agent.
/// </summary>
internal static class WindowFocus
{
    private const int SwRestore = 9;
    private const byte VkMenu = 0x12;
    private const uint KeyEventKeyUp = 0x0002;

    public static bool TryFocus(string label, out string matchedTitle, bool excludeOwnProcess = true)
    {
        matchedTitle = string.Empty;
        var wanted = UiaMatch.NormalizeWindowLabel(label);
        if (wanted.Length == 0) return false;

        var best = IntPtr.Zero;
        var bestScore = 0;
        var bestTitle = string.Empty;
        var ownPid = (uint)Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var length = GetWindowTextLengthW(hwnd);
            if (length <= 0) return true;

            var sb = new StringBuilder(length + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (excludeOwnProcess && pid == ownPid) return true;

            var score = UiaMatch.WindowScore(title, wanted);
            if (score > bestScore)
            {
                bestScore = score;
                best = hwnd;
                bestTitle = title;
            }
            return true;
        }, IntPtr.Zero);

        if (best == IntPtr.Zero) return false;

        if (IsIconic(best))
        {
            ShowWindow(best, SwRestore);
        }

        if (!SetForegroundWindow(best))
        {
            // Foreground lock: a tap of Alt lets us hand focus over.
            keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
            SetForegroundWindow(best);
            keybd_event(VkMenu, 0, KeyEventKeyUp, UIntPtr.Zero);
        }

        BringWindowToTop(best);
        matchedTitle = bestTitle;
        return true;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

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
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
