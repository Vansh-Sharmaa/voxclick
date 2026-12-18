using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Freefall.Windows;

/// <summary>Describes the foreground window as "&lt;Title&gt; (&lt;ProcessName&gt;)" for the vision model.</summary>
internal static class ActiveWindow
{
    public static string Describe()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return "unknown";

            var sb = new StringBuilder(512);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();

            GetWindowThreadProcessId(hwnd, out var pid);
            var process = string.Empty;
            if (pid != 0)
            {
                try { process = Process.GetProcessById((int)pid).ProcessName; } catch { }
            }

            if (title.Length == 0 && process.Length == 0) return "unknown";
            if (process.Length == 0) return title;
            if (title.Length == 0) return process;
            return $"{title} ({process})";
        }
        catch
        {
            return "unknown";
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
