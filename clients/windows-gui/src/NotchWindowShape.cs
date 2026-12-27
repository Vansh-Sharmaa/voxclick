using System;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

/// <summary>
/// Clips a frameless top-edge notch window to an exact square-top,
/// rounded-bottom silhouette via Win32 SetWindowRgn and disables DWM borders,
/// eliminating WinUI 3's opaque black swapchain box outside the notch.
/// </summary>
internal static class NotchWindowShape
{
    public static void DisableDwmBorder(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            uint noBorder = 0xFFFFFFFE; // DWMWA_COLOR_NONE
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(uint));
            uint noRound = 1; // DWMWCP_DONOTROUND (we shape via SetWindowRgn)
            DwmSetWindowAttribute(hwnd, 33, ref noRound, sizeof(uint));
        }
        catch { }
    }

    public static void ApplyTopNotchGeometry(IntPtr hwnd, int x, int y, int physW, int physH, int bottomRadiusPx)
    {
        if (hwnd == IntPtr.Zero || physW <= 0 || physH <= 0) return;

        SetWindowPos(hwnd, HWND_TOPMOST, x, y, physW, physH, SWP_NOACTIVATE | SWP_NOCOPYBITS);

        var r = Math.Clamp(bottomRadiusPx * 2, 0, Math.Min(physW, physH));
        if (r < 4)
        {
            SetWindowRgn(hwnd, IntPtr.Zero, false);
            return;
        }

        var topRect = CreateRectRgn(0, 0, physW, Math.Max(1, physH / 2));
        var roundRect = CreateRoundRectRgn(0, 0, physW, physH, r, r);
        if (topRect != IntPtr.Zero && roundRect != IntPtr.Zero)
        {
            var combined = CreateRectRgn(0, 0, 1, 1);
            if (combined != IntPtr.Zero)
            {
                CombineRgn(combined, topRect, roundRect, RGN_OR);
                // Windows owns `combined` after a successful SetWindowRgn call.
                if (SetWindowRgn(hwnd, combined, false) == 0)
                {
                    DeleteObject(combined);
                }
            }
            DeleteObject(topRect);
            DeleteObject(roundRect);
        }
        else
        {
            if (topRect != IntPtr.Zero) DeleteObject(topRect);
            if (roundRect != IntPtr.Zero) DeleteObject(roundRect);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int iMode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOCOPYBITS = 0x0100;
    private const int RGN_OR = 2;
}
