using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace VoxClick.Windows;

internal enum WindowActionKind
{
    Focus,
    Minimize,
    Maximize,
    Restore,
    Close,
    Move,
    Resize,
}

/// <summary>
/// Pure operation/target mapping for generic window actions so aliases and
/// geometry rules stay testable without touching the desktop.
/// </summary>
internal static class WindowOperationPolicy
{
    public static bool TryParse(string? operation, out WindowActionKind kind)
    {
        switch ((operation ?? "focus").Trim().ToLowerInvariant())
        {
            case "":
            case "focus":
            case "activate":
            case "switch":
            case "front":
                kind = WindowActionKind.Focus;
                return true;
            case "minimize":
            case "min":
            case "hide":
                kind = WindowActionKind.Minimize;
                return true;
            case "maximize":
            case "max":
            case "fullscreen":
                kind = WindowActionKind.Maximize;
                return true;
            case "restore":
            case "unminimize":
            case "normal":
                kind = WindowActionKind.Restore;
                return true;
            case "close":
            case "quit":
            case "exit":
                kind = WindowActionKind.Close;
                return true;
            case "move":
                kind = WindowActionKind.Move;
                return true;
            case "resize":
            case "size":
                kind = WindowActionKind.Resize;
                return true;
            default:
                kind = WindowActionKind.Focus;
                return false;
        }
    }

    public static bool TryPlanGeometry(
        WindowActionKind kind,
        int? x,
        int? y,
        int? width,
        int? height,
        int currentX,
        int currentY,
        int currentWidth,
        int currentHeight,
        out int targetX,
        out int targetY,
        out int targetWidth,
        out int targetHeight)
    {
        targetX = currentX;
        targetY = currentY;
        targetWidth = currentWidth;
        targetHeight = currentHeight;
        if (kind == WindowActionKind.Move)
        {
            if (x is not int mx || y is not int my) return false;
            targetX = mx;
            targetY = my;
            return true;
        }
        if (kind == WindowActionKind.Resize)
        {
            if (width is not int rw || height is not int rh || rw < 80 || rh < 60) return false;
            targetWidth = rw;
            targetHeight = rh;
            if (x is int rx) targetX = rx;
            if (y is int ry) targetY = ry;
            return true;
        }
        return false;
    }
}

/// <summary>
/// Generic window lifecycle operations usable against any visible top-level
/// window: focus, minimize, maximize, restore, close (WM_CLOSE, never a force
/// kill), move and resize. Resolves the target through the same title/process
/// matcher as the local "focus" fast path.
/// </summary>
internal static class WindowManager
{
    private const int SwMinimize = 6;
    private const int SwMaximize = 3;
    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    public static bool TryExecute(
        string? target,
        string? operation,
        int? x,
        int? y,
        int? width,
        int? height,
        out string detail)
    {
        detail = string.Empty;
        if (!WindowOperationPolicy.TryParse(operation, out var kind))
        {
            detail = $"unknown window operation '{operation}'";
            return false;
        }

        if (!TryResolveWindow(target, out var hwnd, out var title))
        {
            detail = string.IsNullOrWhiteSpace(target)
                ? "no foreground window found"
                : $"no open window matched '{target}'";
            return false;
        }

        var label = string.IsNullOrWhiteSpace(title) ? "window" : title;
        switch (kind)
        {
            case WindowActionKind.Focus:
                if (!WindowFocus.Focus(hwnd))
                {
                    detail = $"could not focus {label}";
                    return false;
                }
                detail = $"focused {label}";
                return true;

            case WindowActionKind.Minimize:
                if (!ShowWindow(hwnd, SwMinimize) && !IsIconic(hwnd))
                {
                    detail = $"could not minimize {label}";
                    return false;
                }
                detail = $"minimized {label}";
                return true;

            case WindowActionKind.Maximize:
                if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
                ShowWindow(hwnd, SwMaximize);
                WindowFocus.Focus(hwnd);
                detail = $"maximized {label}";
                return true;

            case WindowActionKind.Restore:
                ShowWindow(hwnd, SwRestore);
                WindowFocus.Focus(hwnd);
                detail = $"restored {label}";
                return true;

            case WindowActionKind.Close:
                if (!PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero))
                {
                    detail = $"could not close {label}";
                    return false;
                }
                detail = $"closed {label}";
                return true;

            case WindowActionKind.Move:
            case WindowActionKind.Resize:
                return TrySetGeometry(hwnd, label, kind, x, y, width, height, out detail);

            default:
                detail = "unsupported window operation";
                return false;
        }
    }

    private static bool TryResolveWindow(string? target, out IntPtr hwnd, out string title)
    {
        title = string.Empty;
        if (!string.IsNullOrWhiteSpace(target))
        {
            return WindowFocus.TryFind(target!, out hwnd, out title);
        }

        hwnd = WindowFocus.ForegroundWindow;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        var length = GetWindowTextLengthW(hwnd);
        if (length > 0)
        {
            var buffer = new System.Text.StringBuilder(length + 1);
            GetWindowTextW(hwnd, buffer, buffer.Capacity);
            title = buffer.ToString().Trim();
        }
        return true;
    }

    private static bool TrySetGeometry(
        IntPtr hwnd,
        string label,
        WindowActionKind kind,
        int? x,
        int? y,
        int? width,
        int? height,
        out string detail)
    {
        detail = string.Empty;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        if (!GetWindowRect(hwnd, out var rect))
        {
            detail = $"could not read bounds of {label}";
            return false;
        }

        var currentWidth = rect.Right - rect.Left;
        var currentHeight = rect.Bottom - rect.Top;
        if (!WindowOperationPolicy.TryPlanGeometry(
                kind, x, y, width, height,
                rect.Left, rect.Top, currentWidth, currentHeight,
                out var targetX, out var targetY, out var targetWidth, out var targetHeight))
        {
            detail = kind == WindowActionKind.Move
                ? "move needs both x and y"
                : "resize needs width and height";
            return false;
        }

        if (!SetWindowPos(hwnd, IntPtr.Zero, targetX, targetY, targetWidth, targetHeight, SwpNoZOrder | SwpNoActivate))
        {
            detail = $"could not {kind.ToString().ToLowerInvariant()} {label}";
            return false;
        }

        Thread.Sleep(20);
        detail = kind == WindowActionKind.Move
            ? $"moved {label} to {targetX},{targetY}"
            : $"resized {label} to {targetWidth}x{targetHeight}";
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);
}
