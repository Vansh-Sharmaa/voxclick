using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Freefall.Windows;

/// <summary>
/// A small always-on-top, click-through ring shown at the point VoxClick is
/// about to click, so the user can see where the agent is acting before the
/// click lands. It is a plain layered Win32 window (not WinUI) so the pixels
/// around the ring are truly transparent, it never takes focus and it is
/// excluded from screen captures. Must be called on the UI thread.
/// </summary>
internal static class ClickIndicatorWindow
{
    private const int WmPaint = 0x000F;
    private const int WmTimer = 0x0113;
    private const int WmEraseBkgnd = 0x0014;

    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopmost = 0x00000008;
    private const int WsExNoActivate = 0x08000000;
    private const int GwlExStyle = -20;
    private const uint SwpNoActivate = 0x0010;
    private const uint LwaColorKey = 0x00000001;
    private const uint LwaAlpha = 0x00000002;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;
    private const int TimerId = 1;
    private const int FrameMs = 16;
    private const int TotalMs = 300;

    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HtTransparent = new(-1);
    private static readonly Color KeyColor = Color.Black;

    private static IntPtr _hwnd;
    private static WndProcDelegate? _wndProc;
    private static int _x, _y, _size, _elapsed;

    public static void Show(int screenX, int screenY)
    {
        EnsureWindow();
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        var dpi = GetDpiForWindow(_hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        _size = (int)Math.Round(64 * scale);
        _x = screenX - _size / 2;
        _y = screenY - _size / 2;
        _elapsed = 0;

        SetWindowPos(_hwnd, HwndTopmost, _x, _y, _size, _size, SwpNoActivate);
        SetLayeredWindowAttributes(_hwnd, 0, 255, LwaColorKey | LwaAlpha);
        ShowWindow(_hwnd, SwShowNoActivate);
        SetTimer(_hwnd, TimerId, FrameMs, IntPtr.Zero);
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    private static void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero)
        {
            return;
        }

        var hInstance = GetModuleHandle(null);
        _wndProc = WndProc;
        var className = "VoxClickClickIndicator";
        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = className
        };
        RegisterClassEx(ref wc);

        _hwnd = CreateWindowEx(
            WsExLayered | WsExTransparent | WsExToolWindow | WsExTopmost | WsExNoActivate,
            className,
            "VoxClick Click",
            WsPopup,
            0, 0, 64, 64,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        SetLayeredWindowAttributes(_hwnd, 0, 255, LwaColorKey | LwaAlpha);
        try { SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture); } catch { }
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmEraseBkgnd:
                return new IntPtr(1);
            case WmTimer:
                _elapsed += FrameMs;
                if (_elapsed >= TotalMs)
                {
                    KillTimer(hWnd, TimerId);
                    ShowWindow(hWnd, SwHide);
                }
                else
                {
                    var t = Math.Clamp(_elapsed / (float)TotalMs, 0f, 1f);
                    SetLayeredWindowAttributes(hWnd, 0, (byte)(255 - (int)(110 * t)), LwaColorKey | LwaAlpha);
                    InvalidateRect(hWnd, IntPtr.Zero, false);
                }
                return IntPtr.Zero;
            case WmPaint:
                Paint(hWnd);
                return IntPtr.Zero;
            default:
                return DefWindowProc(hWnd, msg, wParam, lParam);
        }
    }

    private static void Paint(IntPtr hWnd)
    {
        var hdc = BeginPaint(hWnd, out var ps);
        try
        {
            using var g = Graphics.FromHdc(hdc);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(KeyColor);

            var t = Math.Clamp(_elapsed / (float)TotalMs, 0f, 1f);
            var cx = _size / 2f;
            var cy = _size / 2f;

            // Outer ripple expands and fades.
            var rippleR = _size * (0.18f + 0.30f * t);
            var rippleAlpha = Math.Max(0, (int)(190 * (1f - t)));
            using (var ripplePen = new Pen(Color.FromArgb(rippleAlpha, 96, 165, 250), Math.Max(2f, _size * 0.028f)))
            {
                g.DrawEllipse(ripplePen, cx - rippleR, cy - rippleR, rippleR * 2, rippleR * 2);
            }

            // Main ring settles toward the click point.
            var ringR = _size * (0.42f - 0.16f * t);
            using (var ringPen = new Pen(Color.FromArgb(255, 96, 165, 250), Math.Max(2.5f, _size * 0.05f)))
            {
                g.DrawEllipse(ringPen, cx - ringR, cy - ringR, ringR * 2, ringR * 2);
            }

            // Centre dot marks the exact click point.
            var dot = Math.Max(2.5f, _size * 0.07f);
            using var dotBrush = new SolidBrush(Color.FromArgb(255, 255, 255, 255));
            g.FillEllipse(dotBrush, cx - dot, cy - dot, dot * 2, dot * 2);
        }
        finally
        {
            EndPaint(hWnd, ref ps);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr hdc;
        public int fErase;
        public Rect rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WndClassEx lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PaintStruct lpPaint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, ref PaintStruct lpPaint);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
