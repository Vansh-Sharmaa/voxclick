using Microsoft.UI.Xaml;
using global::Windows.Graphics;
using System;
using System.Runtime.InteropServices;

namespace Freefall.Windows;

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
/// captures, so the agent never sees its own HUD and a shared screen does not
/// show the overlay. WDA_EXCLUDEFROMCAPTURE needs Windows 10 2004+; older
/// builds fall back to WDA_MONITOR (the window shows as black when captured).
/// </summary>
public static class CaptureExclusion
{
    private const uint WDA_MONITOR = 0x00000001;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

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

    public static bool Apply(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            return SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)
                   || SetWindowDisplayAffinity(hwnd, WDA_MONITOR);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
}
