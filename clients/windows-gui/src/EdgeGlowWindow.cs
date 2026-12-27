using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

/// <summary>
/// Apple Intelligence / Siri-inspired iridescent edge-glow overlay.
/// Renders a true per-pixel-alpha (UpdateLayeredWindow) animated aurora
/// border around the active monitor whenever VoxClick is listening or thinking.
/// Click-through, non-activating, and excluded from screen captures.
/// </summary>
internal static class EdgeGlowWindow
{
    private const int WmTimer = 0x0113;
    private const int WmEraseBkgnd = 0x0014;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopmost = 0x00000008;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;
    private const int TimerId = 1;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x02;

    private static readonly IntPtr HwndTopmost = new(-1);

    private static IntPtr _hwnd;
    private static WndProcDelegate? _wndProc;
    private static int _left, _top, _width, _height;
    private static bool _active;
    private static bool _fadingOut;
    private static double _opacity;
    private static double _level;
    private static double _smoothedLevel;
    private static double _angle;
    private static bool _thinking;

    public static void Shutdown()
    {
        _active = false;
        _fadingOut = false;
        if (_hwnd != IntPtr.Zero)
        {
            KillTimer(_hwnd, TimerId);
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    public static void Show(IntPtr foregroundHwnd)
    {
        EnsureWindow();
        if (_hwnd == IntPtr.Zero) return;

        var mon = MonitorFromWindow(foregroundHwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            _left = mi.rcMonitor.Left;
            _top = mi.rcMonitor.Top;
            _width = Math.Max(320, mi.rcMonitor.Right - mi.rcMonitor.Left);
            _height = Math.Max(240, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
        }
        else
        {
            _left = 0;
            _top = 0;
            _width = Math.Max(320, GetSystemMetrics(0));
            _height = Math.Max(240, GetSystemMetrics(1));
        }

        _active = true;
        _fadingOut = false;
        _thinking = false;
        _opacity = 0.45;
        SetWindowPos(_hwnd, HwndTopmost, _left, _top, _width, _height, SwpNoActivate);
        ShowWindow(_hwnd, SwShowNoActivate);
        SetTimer(_hwnd, TimerId, 16, IntPtr.Zero);
        RenderFrame();
    }

    public static void SetLevel(double level)
    {
        _level = Math.Clamp(level, 0, 1);
    }

    public static void SetThinking(bool thinking)
    {
        _thinking = thinking;
    }

    public static void Hide()
    {
        if (_hwnd == IntPtr.Zero || !_active) return;
        _fadingOut = true;
    }

    private static void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero) return;
        _wndProc = WndProc;
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = "VoxClickEdgeGlowClass",
        };
        RegisterClassEx(ref wc);

        _hwnd = CreateWindowEx(
            WsExLayered | WsExTransparent | WsExToolWindow | WsExTopmost | WsExNoActivate,
            "VoxClickEdgeGlowClass",
            "",
            WsPopup,
            0, 0, 100, 100,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            try { SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture); } catch { }
        }
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmEraseBkgnd) return new IntPtr(1);
        if (msg == WmTimer && wParam == (IntPtr)TimerId)
        {
            if (_fadingOut)
            {
                _opacity = Math.Max(0, _opacity - 0.08);
                if (_opacity <= 0.001)
                {
                    _active = false;
                    _fadingOut = false;
                    KillTimer(hWnd, TimerId);
                    ShowWindow(hWnd, SwHide);
                    return IntPtr.Zero;
                }
            }
            else
            {
                _opacity = Math.Min(1.0, _opacity + 0.09);
            }

            _smoothedLevel += (_level - _smoothedLevel) * 0.28;
            _angle = (_angle + (_thinking ? 2.8 : 2.1 + _smoothedLevel * 2.5)) % 360.0;
            RenderFrame();
            return IntPtr.Zero;
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static void RenderFrame()
    {
        if (_hwnd == IntPtr.Zero || _width <= 0 || _height <= 0) return;

        using var bmp = new Bitmap(_width, _height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var drive = _thinking ? 0.55 : _smoothedLevel;
            var maxAlpha = (int)Math.Clamp((195 + drive * 60) * _opacity, 0, 255);
            if (maxAlpha > 2)
            {
                var rad = _angle * Math.PI / 180.0;
                var cx = _width / 2f;
                var cy = _height / 2f;
                var dx = (float)(Math.Cos(rad) * cx);
                var dy = (float)(Math.Sin(rad) * cy);

                using var brush = new LinearGradientBrush(
                    new PointF(cx - dx, cy - dy),
                    new PointF(cx + dx, cy + dy),
                    Color.FromArgb(maxAlpha, 255, 64, 145),
                    Color.FromArgb(maxAlpha, 56, 189, 248));

                var cb = new ColorBlend
                {
                    Colors = new[]
                    {
                        Color.FromArgb(maxAlpha, 255, 64, 145),   // Vivid Rose Pink
                        Color.FromArgb(maxAlpha, 168, 85, 247),   // Vivid Violet
                        Color.FromArgb(maxAlpha, 34, 211, 238),   // Bright Cyan
                        Color.FromArgb(maxAlpha, 251, 146, 60),   // Warm Amber
                        Color.FromArgb(maxAlpha, 255, 64, 145),   // Wrap
                    },
                    Positions = new[] { 0f, 0.28f, 0.56f, 0.82f, 1f },
                };
                brush.InterpolationColors = cb;

                // Draw layered feathered strokes from outer edge inward for a rich Apple Intelligence glow
                var layers = 8;
                var spread = 42f + (float)(drive * 22f);
                for (var i = 0; i < layers; i++)
                {
                    var frac = i / (float)(layers - 1);
                    var inset = frac * spread * 0.6f;
                    var strokeW = Math.Max(3f, (1f - frac * 0.72f) * 14f);
                    var layerAlpha = (int)(maxAlpha * Math.Pow(1f - frac, 1.55));
                    if (layerAlpha < 4) continue;

                    var layerColors = new Color[cb.Colors.Length];
                    for (var c = 0; c < cb.Colors.Length; c++)
                    {
                        layerColors[c] = Color.FromArgb(layerAlpha, cb.Colors[c].R, cb.Colors[c].G, cb.Colors[c].B);
                    }
                    brush.InterpolationColors = new ColorBlend { Colors = layerColors, Positions = cb.Positions };
                    using var pen = new Pen(brush, strokeW);
                    g.DrawRectangle(pen, inset, inset, _width - inset * 2 - 1, _height - inset * 2 - 1);
                }
            }
        }

        var screenDc = IntPtr.Zero;
        var memDc = IntPtr.Zero;
        var hBmp = IntPtr.Zero;
        var oldBmp = IntPtr.Zero;
        try
        {
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return;
            hBmp = bmp.GetHbitmap(Color.FromArgb(0));
            if (hBmp == IntPtr.Zero) return;
            oldBmp = SelectObject(memDc, hBmp);

            var size = new SIZE { cx = _width, cy = _height };
            var srcPt = new POINT { x = 0, y = 0 };
            var dstPt = new POINT { x = _left, y = _top };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha,
            };
            UpdateLayeredWindow(_hwnd, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, UlwAlpha);
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldBmp != IntPtr.Zero) SelectObject(memDc, oldBmp);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public int style;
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
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle, string cls, string title, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hWnd, int nIDEvent, uint uElapse, IntPtr lpTimerFunc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hWnd, int uIDEvent);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
