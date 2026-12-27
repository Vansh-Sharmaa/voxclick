using System;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

/// <summary>
/// Captures the active foreground window handle before Dictate or Write mode
/// begins and fails closed if hwnd is zero or focus changes mid-stream.
/// </summary>
public sealed class TargetWindowLock
{
    public IntPtr Hwnd { get; }

    public TargetWindowLock(IntPtr hwnd)
    {
        Hwnd = hwnd;
    }

    public static TargetWindowLock CaptureForeground() => new(GetForegroundWindow());

    public bool IsSameActiveWindow() => IsSameActiveWindow(GetForegroundWindow);

    internal bool IsSameActiveWindow(Func<IntPtr> currentForegroundProvider)
    {
        if (Hwnd == IntPtr.Zero) return false;
        var current = currentForegroundProvider();
        return current != IntPtr.Zero && current == Hwnd;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
