using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using VoxClick.Windows.UI;

namespace VoxClick.Windows;

/// <summary>
/// A small always-on-top, click-through ring shown at the point VoxClick is
/// about to click, so the user can see where the agent is acting before the
/// click lands. It is a plain layered Win32 window (not WinUI) so the pixels
/// around the ring are truly transparent, it never takes focus and it is
/// excluded from screen captures. Must be called on the UI thread.
/// The ring fades/scales in on approach and glides from the previous click
/// point when clicks happen in quick succession, instead of snapping.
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
    private const uint SwpNoActivate = 0x0010;
    private const uint LwaColorKey = 0x00000001;
    private const uint LwaAlpha = 0x00000002;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;
    private const int TimerId = 1;
    private const int FadeOutMs = 70;

    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HtTransparent = new(-1);
    // Magenta is the transparent color key so the ring can draw both black and
    // white strokes (pure black would otherwise be keyed out).
    private static readonly Color KeyColor = Color.Magenta;
    private static readonly uint KeyColorRef = (uint)ColorTranslator.ToWin32(KeyColor);

    private static IntPtr _hwnd;
    private static WndProcDelegate? _wndProc;
    private static int _size, _winW, _elapsed;
    private static int _fromX, _fromY, _toX, _toY;
    private static bool _gliding;
    private static string _label = "";
    private static long _startTick;
    private static long _lastShownTick;
    private static int _lastCenterX, _lastCenterY;
    private static bool _hasLast;
    private static bool? _sidekickEnabled;

    /// <summary>Buddy-style cursor-adjacent companion glyph shown while pointing.</summary>
    public static bool SidekickEnabled
    {
        get
        {
            if (_sidekickEnabled is null)
            {
                try { _sidekickEnabled = new SettingsManager().GetBool("sidekickEnabled", true); }
                catch { _sidekickEnabled = true; }
            }
            return _sidekickEnabled.Value;
        }
        set => _sidekickEnabled = value;
    }

    internal static (int X, int Y) ComputeArcPoint(int fromX, int fromY, int toX, int toY, double t)
    {
        var eased = HudMotion.EaseOutCubic(HudMotion.Clamp01(t));
        var dx = toX - fromX;
        var dy = toY - fromY;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        var arcLift = Math.Sin(eased * Math.PI) * Math.Min(64.0, dist * 0.22);
        return (
            HudMotion.LerpInt(fromX, toX, eased),
            HudMotion.LerpInt(fromY, toY, eased) - (int)Math.Round(arcLift));
    }

    public static void Show(int screenX, int screenY, string? label = null)
    {
        EnsureWindow();
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        var dpi = GetDpiForWindow(_hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        _size = (int)Math.Round(64 * scale);
        _label = (label ?? string.Empty).Trim();
        _winW = _label.Length > 0
            ? _size + (int)Math.Round(Math.Clamp(_label.Length * 7.5 + 24, 56, 180) * scale)
            : _size;

        var now = Environment.TickCount64;
        _toX = screenX - _size / 2;
        _toY = screenY - _size / 2;

        // A quick second click glides the ring from the previous point instead
        // of teleporting; a distant or late click simply fades/scales in place.
        _gliding = _hasLast && now - _lastShownTick <= HudMotion.ClickGlideWindowMs;
        _fromX = _gliding ? _lastCenterX - _size / 2 : _toX;
        _fromY = _gliding ? _lastCenterY - _size / 2 : _toY;

        _lastCenterX = screenX;
        _lastCenterY = screenY;
        _lastShownTick = now;
        _hasLast = true;

        _elapsed = 0;
        _startTick = now;

        SetWindowPos(_hwnd, HwndTopmost, _fromX, _fromY, _winW, _size, SwpNoActivate);
        SetLayeredWindowAttributes(_hwnd, KeyColorRef, 0, LwaColorKey | LwaAlpha);
        ShowWindow(_hwnd, SwShowNoActivate);
        SetTimer(_hwnd, TimerId, HudMotion.FrameMs, IntPtr.Zero);
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    private static byte AlphaAt(int elapsed)
    {
        if (elapsed < HudMotion.ClickApproachMs)
        {
            var t = HudMotion.EaseOutCubic(HudMotion.Progress(elapsed, HudMotion.ClickApproachMs));
            return (byte)Math.Clamp((int)Math.Round(255 * t), 0, 255);
        }

        var fadeStart = HudMotion.ClickTotalMs - FadeOutMs;
        if (elapsed >= fadeStart)
        {
            var t = HudMotion.EaseInCubic(HudMotion.Progress(elapsed - fadeStart, FadeOutMs));
            return (byte)Math.Clamp((int)Math.Round(255 * (1.0 - t)), 0, 255);
        }

        return 255;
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

        SetLayeredWindowAttributes(_hwnd, KeyColorRef, 0, LwaColorKey | LwaAlpha);
        CaptureExclusion.Apply(_hwnd);
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmEraseBkgnd:
                return new IntPtr(1);
            case WmTimer:
                _elapsed = (int)(Environment.TickCount64 - _startTick);
                if (_elapsed >= HudMotion.ClickTotalMs)
                {
                    KillTimer(hWnd, TimerId);
                    ShowWindow(hWnd, SwHide);
                }
                else
                {
                    if (_gliding && _elapsed < HudMotion.ClickApproachMs)
                    {
                        var t = HudMotion.Progress(_elapsed, HudMotion.ClickApproachMs);
                        var (x, y) = ComputeArcPoint(_fromX, _fromY, _toX, _toY, t);
                        SetWindowPos(hWnd, HwndTopmost, x, y, _winW, _size, SwpNoActivate);
                    }
                    SetLayeredWindowAttributes(hWnd, KeyColorRef, AlphaAt(_elapsed), LwaColorKey | LwaAlpha);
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

    /// <summary>
    /// Ring and halo inks for a theme: the ring uses the monochrome accent and
    /// the halo uses the contrasting accent text so the ring stays legible on
    /// both light and dark desktops.
    /// </summary>
    internal static (Color Ring, Color Halo) PaletteFor(AppTheme theme)
    {
        var colors = ThemePalette.For(theme);
        var ring = ThemePalette.ParseHex(colors.Accent);
        var halo = ThemePalette.ParseHex(colors.AccentText);
        return (
            Color.FromArgb(255, ring.R, ring.G, ring.B),
            Color.FromArgb(255, halo.R, halo.G, halo.B));
    }

    private static Color WithAlpha(Color color, int alpha) =>
        Color.FromArgb(Math.Clamp(alpha, 0, 255), color.R, color.G, color.B);

    private static void Paint(IntPtr hWnd)
    {
        var hdc = BeginPaint(hWnd, out var ps);
        try
        {
            using var g = Graphics.FromHdc(hdc);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(KeyColor);

            var (ringColor, haloColor) = PaletteFor(ThemeManager.CurrentTheme);
            var cx = _size / 2f;
            var cy = _size / 2f;

            var approach = HudMotion.Progress(_elapsed, HudMotion.ClickApproachMs);
            var easeA = HudMotion.EaseOutCubic(approach);
            var ripple = HudMotion.Progress(
                Math.Max(0, _elapsed - HudMotion.ClickApproachMs),
                HudMotion.ClickRippleMs);
            var easeR = HudMotion.EaseOutCubic(ripple);

            // Outer ripple expands and fades once the ring has arrived.
            if (ripple > 0f)
            {
                var rippleR = _size * (0.18f + 0.37f * (float)easeR);
                var rippleAlpha = Math.Max(0, (int)(200 * (1f - ripple)));
                var rippleWidth = Math.Max(2f, _size * 0.028f);
                using var rippleHalo = new Pen(WithAlpha(haloColor, rippleAlpha / 2), rippleWidth + 2.5f);
                g.DrawEllipse(rippleHalo, cx - rippleR, cy - rippleR, rippleR * 2, rippleR * 2);
                using var ripplePen = new Pen(WithAlpha(ringColor, rippleAlpha), rippleWidth);
                g.DrawEllipse(ripplePen, cx - rippleR, cy - rippleR, rippleR * 2, rippleR * 2);
            }

            // Main ring pops in slightly larger, settles, then contracts a touch.
            var ringScale = (float)(HudMotion.Lerp(0.48, 0.36, easeA) * HudMotion.Lerp(1.0, 0.88, ripple));
            var ringR = _size * ringScale;
            var ringWidth = Math.Max(2.5f, _size * 0.05f);
            using (var ringHalo = new Pen(WithAlpha(haloColor, 230), ringWidth + 2.5f))
            {
                g.DrawEllipse(ringHalo, cx - ringR, cy - ringR, ringR * 2, ringR * 2);
            }

            if (_label.Length > 0 && _winW > _size)
            {
                var pillRect = new RectangleF(_size * 0.85f, cy - 12f, _winW - _size * 0.90f, 24f);
                using var pillPath = new GraphicsPath();
                var d = 24f;
                pillPath.AddArc(pillRect.X, pillRect.Y, d, d, 90, 180);
                pillPath.AddArc(pillRect.Right - d, pillRect.Y, d, d, 270, 180);
                pillPath.CloseFigure();
                using var bg = new SolidBrush(Color.FromArgb(240, 10, 10, 14));
                g.FillPath(bg, pillPath);
                using var pen = new Pen(Color.FromArgb(90, 255, 255, 255), 1f);
                g.DrawPath(pen, pillPath);
                using var font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
                using var textBrush = new SolidBrush(Color.FromArgb(245, 250, 250, 252));
                g.DrawString(_label, font, textBrush, pillRect, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter });
            }
            using (var ringPen = new Pen(WithAlpha(ringColor, 255), ringWidth))
            {
                g.DrawEllipse(ringPen, cx - ringR, cy - ringR, ringR * 2, ringR * 2);
            }

            // Centre dot marks the exact click point.
            var dot = Math.Max(2.5f, _size * 0.07f);
            using var haloBrush = new SolidBrush(WithAlpha(haloColor, 230));
            g.FillEllipse(haloBrush, cx - dot - 1.5f, cy - dot - 1.5f, (dot + 1.5f) * 2, (dot + 1.5f) * 2);
            using var dotBrush = new SolidBrush(WithAlpha(ringColor, 255));
            g.FillEllipse(dotBrush, cx - dot, cy - dot, dot * 2, dot * 2);

            // Cursor-adjacent sidekick (Buddy-inspired pointing choreography):
            // a flat black face with two white oval eyes and a thin arm toward
            // the exact click point, fading in with the ring.
            if (SidekickEnabled && _size >= 52)
            {
                var sw = 22f * (_size / 64f);
                var sh = 14f * (_size / 64f);
                var sx = 3f;
                var sy = _size - sh - 3f;
                var alpha = (int)(230 * easeA);
                using (var arm = new Pen(WithAlpha(ringColor, alpha / 2), 1.2f))
                {
                    g.DrawLine(arm, sx + sw * 0.8f, sy + 2f, cx - dot * 1.5f, cy + dot * 1.5f);
                }
                using (var body = new SolidBrush(Color.FromArgb(alpha, 10, 10, 11)))
                {
                    g.FillEllipse(body, sx, sy, sw, sh);
                }
                using (var edge = new Pen(WithAlpha(haloColor, alpha / 3), 1f))
                {
                    g.DrawEllipse(edge, sx, sy, sw, sh);
                }
                using (var eye = new SolidBrush(Color.FromArgb(Math.Min(255, alpha + 20), 245, 245, 248)))
                {
                    var ew = 2.6f * (_size / 64f);
                    var eh = 6.2f * (_size / 64f);
                    g.FillEllipse(eye, sx + sw * 0.31f - ew / 2, sy + sh * 0.5f - eh / 2, ew, eh);
                    g.FillEllipse(eye, sx + sw * 0.69f - ew / 2, sy + sh * 0.5f - eh / 2, ew, eh);
                }
            }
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
