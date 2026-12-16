using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Freefall.Windows;

/// <summary>What the GUI itself can observe for the engine's "state" message.</summary>
public sealed record ClientStateSnapshot(string[] Held, string? FrontmostApp, int X, int Y, string AxFocus, bool DriveConsent)
{
    public bool SameAs(ClientStateSnapshot? other)
    {
        if (other == null)
        {
            return false;
        }

        if (X != other.X || Y != other.Y || AxFocus != other.AxFocus || DriveConsent != other.DriveConsent
            || !string.Equals(FrontmostApp, other.FrontmostApp, StringComparison.OrdinalIgnoreCase)
            || Held.Length != other.Held.Length)
        {
            return false;
        }

        for (var i = 0; i < Held.Length; i++)
        {
            if (!string.Equals(Held[i], other.Held[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Reads the pointer, the held keys and the frontmost app. In Private mode the
/// name of any app other than the target is never reported.
/// </summary>
public static class ClientStateProbe
{
    public static ClientStateSnapshot Read(string? targetApp, bool driveConsent)
    {
        GetCursorPos(out var point);
        return new ClientStateSnapshot(ReadHeldKeys(), ReadFrontmostApp(targetApp), point.x, point.y, "", driveConsent);
    }

    private static string[] ReadHeldKeys()
    {
        var state = new byte[256];
        if (!GetKeyboardState(state))
        {
            return Array.Empty<string>();
        }

        var held = new List<string>();
        for (var vk = 0; vk < state.Length; vk++)
        {
            if ((state[vk] & 0x80) == 0)
            {
                continue;
            }

            var name = KeyName(vk);
            if (name != null)
            {
                held.Add(name);
            }
        }

        return held.ToArray();
    }

    private static string? KeyName(int vk) => vk switch
    {
        0x10 => "shift",
        0x11 => "ctrl",
        0x12 => "alt",
        0x5B or 0x5C => "win",
        >= 0x41 and <= 0x5A => ((char)vk).ToString().ToLowerInvariant(),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        0x20 => "space",
        0x0D => "return",
        0x1B => "esc",
        0x09 => "tab",
        _ => null
    };

    private static string? ReadFrontmostApp(string? targetApp)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return null;
        }

        string name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(targetApp))
        {
            return name;
        }

        // Private mode: another app's name must never leave this process.
        var target = targetApp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? targetApp[..^4]
            : targetApp;
        return string.Equals(name, target, StringComparison.OrdinalIgnoreCase) ? name : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState([Out] byte[] lpKeyState);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
