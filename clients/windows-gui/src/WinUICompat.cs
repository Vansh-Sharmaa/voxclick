using Microsoft.UI.Xaml;
using global::Windows.Graphics;
using System;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

// WinUI 3's Window has no Width/Height/Show/Hide of its own; size and visibility
// live on AppWindow.
public static class WindowExtensions
{
    /// <summary>
    /// Sizes the window in device-independent pixels. AppWindow.Resize takes
    /// physical pixels, so on a 125%/150% display the raw numbers produced a
    /// window that was too small and clipped its content.
    /// </summary>
    public static void SetSize(this Window window, int widthDip, int heightDip)
    {
        var scale = 1.0;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (hwnd != IntPtr.Zero)
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi > 0) scale = dpi / 96.0;
        }

        // AppWindow sizes are in physical pixels, so multiply the DIP size by
        // the window's DPI scale.
        window.AppWindow?.Resize(new SizeInt32
        {
            Width = (int)Math.Round(widthDip * scale),
            Height = (int)Math.Round(heightDip * scale)
        });
    }

    public static void ShowWindow(this Window window) => window.AppWindow?.Show();

    public static void HideWindow(this Window window) => window.AppWindow?.Hide();

    /// <summary>
    /// Raises an existing window and gives it keyboard focus. WinUI's
    /// Activate() alone does not move a window that is already visible above
    /// the app the user is in: Windows refuses SetForegroundWindow from a
    /// background process unless it is attached to the foreground thread.
    /// Used when the open shortcut (Ctrl+Shift+Space) or the tray icon fires
    /// while the command box is already open behind another app.
    /// </summary>
    public static void BringToForeground(this Window window)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (hwnd == IntPtr.Zero)
            {
                window.Activate();
                return;
            }

            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SwRestore);
            }
            else
            {
                ShowWindow(hwnd, SwShow);
            }

            var foreground = GetForegroundWindow();
            var foregroundThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;
            var currentThread = GetCurrentThreadId();
            var attached = false;
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attached = AttachThreadInput(currentThread, foregroundThread, true);
            }

            try
            {
                BringWindowToTop(hwnd);
                // A brief topmost flip is the one raise Windows honours for a
                // window whose owner is not in the foreground.
                SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
                SetWindowPos(hwnd, HwndNotTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(currentThread, foregroundThread, false);
                }
            }

            window.Activate();
        }
        catch
        {
            try { window.Activate(); } catch { }
        }
    }

    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNotTopmost = new(-2);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}

// Application.Current is typed as Application, so App's own GetService is not
// reachable through it without a cast.
public static class AppServiceExtensions
{
    public static T? GetService<T>(this Application app) where T : class
    {
        return (app as App)?.GetService<T>();
    }
}

/// <summary>
/// Keeps VoxClick's own windows (command box, overlay, settings) out of screen
/// captures unless the user turns on "Show VoxClick in screenshots", so the
/// agent never sees its own HUD and a shared screen does not show the overlay.
/// WDA_EXCLUDEFROMCAPTURE needs Windows 10 2004+; older builds fall back to
/// WDA_MONITOR (the window shows as black when captured).
/// </summary>
public static class CaptureExclusion
{
    private const uint WdaNone = 0x00000000;
    private const uint WdaMonitor = 0x00000001;
    private const uint WdaExcludeFromCapture = 0x00000011;

    private static readonly object Gate = new();
    private static bool _loaded;
    private static bool _visibleInScreenshots;

    public static bool VisibleInScreenshots
    {
        get
        {
            lock (Gate)
            {
                if (!_loaded)
                {
                    try { _visibleInScreenshots = new SettingsManager().GetBool("showInScreenshots", false); }
                    catch { _visibleInScreenshots = false; }
                    _loaded = true;
                }

                return _visibleInScreenshots;
            }
        }
        set
        {
            bool changed;
            lock (Gate)
            {
                changed = _loaded && _visibleInScreenshots != value;
                _visibleInScreenshots = value;
                _loaded = true;
            }

            if (changed) ApplyToProcessWindows();
        }
    }

    public static bool Apply(Window window)
    {
        try
        {
            return Apply(WinRT.Interop.WindowNative.GetWindowHandle(window));
        }
        catch
        {
            return false;
        }
    }

    public static bool Apply(IntPtr hwnd) => ApplyAffinity(hwnd, !VisibleInScreenshots);

    public static void ApplyToProcessWindows()
    {
        var excluded = !VisibleInScreenshots;
        try
        {
            var pid = (uint)Environment.ProcessId;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out var windowPid);
                if (windowPid == pid)
                {
                    ApplyAffinity(hwnd, excluded);
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Best-effort; windows created later re-apply the affinity themselves.
        }
    }

    private static bool ApplyAffinity(IntPtr hwnd, bool excluded)
    {
        try
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            if (!excluded)
            {
                return SetWindowDisplayAffinity(hwnd, WdaNone);
            }

            return SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture)
                   || SetWindowDisplayAffinity(hwnd, WdaMonitor);
        }
        catch
        {
            return false;
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
}
