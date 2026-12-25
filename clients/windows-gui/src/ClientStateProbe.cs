using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VoxClick.Windows;

/// <summary>What the GUI itself can observe for the engine's "state" message.</summary>
public sealed record ClientStateSnapshot(string[] Held, string? FrontmostApp, string? FrontmostWindowTitle, int X, int Y, string AxFocus, bool DriveConsent)
{
    public bool SameAs(ClientStateSnapshot? other)
    {
        if (other == null)
        {
            return false;
        }

        if (X != other.X || Y != other.Y || AxFocus != other.AxFocus || DriveConsent != other.DriveConsent
            || !string.Equals(FrontmostApp, other.FrontmostApp, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(FrontmostWindowTitle, other.FrontmostWindowTitle, StringComparison.Ordinal)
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
    public const int MaxWindowTitleChars = 512;
    private const int WindowTitleBuffer = 1024;

    public static ClientStateSnapshot Read(string? targetApp, bool driveConsent)
    {
        GetCursorPos(out var point);
        var (frontmost, title) = ReadFrontmost(targetApp);
        return new ClientStateSnapshot(ReadHeldKeys(), frontmost, title, point.x, point.y, "", driveConsent);
    }

    /// <summary>Redacts, collapses whitespace and caps a window title before it
    /// can be sent over the wire or persisted.</summary>
    public static string? SanitizeWindowTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var redacted = ConversationContext.Redact(title);
        var flat = string.Join(' ', redacted.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length == 0)
        {
            return null;
        }

        return flat.Length <= MaxWindowTitleChars ? flat : flat[..MaxWindowTitleChars];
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

    private static (string? App, string? Title) ReadFrontmost(string? targetApp)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return (null, null);
        }

        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return (null, null);
        }

        string name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (ArgumentException)
        {
            return (null, null);
        }
        catch (InvalidOperationException)
        {
            return (null, null);
        }

        if (string.IsNullOrEmpty(name))
        {
            return (null, null);
        }

        if (!string.IsNullOrWhiteSpace(targetApp))
        {
            // Private mode: another app's name and title must never leave this process.
            var target = targetApp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? targetApp[..^4]
                : targetApp;
            if (!string.Equals(name, target, StringComparison.OrdinalIgnoreCase))
            {
                return (null, null);
            }
        }

        var buffer = new StringBuilder(WindowTitleBuffer);
        GetWindowTextW(hwnd, buffer, buffer.Capacity);
        return (name, SanitizeWindowTitle(buffer.ToString()));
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
}
