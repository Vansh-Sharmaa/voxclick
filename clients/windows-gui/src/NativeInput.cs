using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Freefall.Windows;

/// <summary>
/// Direct Win32 SendInput for typing, key presses and scrolling. Replaces the
/// PowerShell / SendKeys / clipboard round trips (~400 ms per action) with
/// in-process input injection (&lt;1 ms).
/// </summary>
internal static class NativeInput
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint KeyEventFExtendedKey = 0x0001;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;
    private const uint KeyEventFScanCode = 0x0008;

    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFWheel = 0x0800;

    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12; // Alt
    private const ushort VkLWin = 0x5B;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    /// <summary>Test seams: replace the Win32 calls so failure/partial-send paths can be verified.</summary>
    internal static Func<int, int, bool>? SetCursorPosOverride;
    internal static Func<int, int, int>? SendInputOverride;

    /// <summary>Clicks at physical screen coordinates with the left mouse button.</summary>
    public static bool Click(int x, int y)
    {
        if (!MoveCursor(x, y)) return false;
        var inputs = new[]
        {
            MouseInput(MouseEventFLeftDown, 0),
            MouseInput(MouseEventFLeftUp, 0),
        };
        return SendAll(inputs);
    }

    /// <summary>Positive delta scrolls up, negative scrolls down (120 = one notch).</summary>
    public static bool Scroll(int delta)
    {
        return SendAll(new[] { MouseInput(MouseEventFWheel, unchecked((uint)delta)) });
    }

    /// <summary>Types text as Unicode key events (no clipboard, no PowerShell).</summary>
    public static bool SendText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return true;

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\r':
                    continue;
                case '\n':
                    AppendVirtualKey(inputs, 0x0D, extended: false, down: true);
                    AppendVirtualKey(inputs, 0x0D, extended: false, down: false);
                    break;
                case '\t':
                    AppendVirtualKey(inputs, 0x09, extended: false, down: true);
                    AppendVirtualKey(inputs, 0x09, extended: false, down: false);
                    break;
                default:
                    inputs.Add(UnicodeKey(ch, down: true));
                    inputs.Add(UnicodeKey(ch, down: false));
                    break;
            }
        }

        return SendAll(inputs);
    }

    /// <summary>
    /// Presses a key or key combination such as "enter", "ctrl+t", "alt+tab".
    /// Returns false for an unknown key name.
    /// </summary>
    public static bool SendKey(string? key)
    {
        if (!DynamicAgent.TryParseKeyCombo(key, out var vk, out var ctrl, out var alt, out var shift, out var win))
        {
            return false;
        }

        var inputs = new List<INPUT>(12);
        if (win) AppendVirtualKey(inputs, VkLWin, extended: true, down: true);
        if (ctrl) AppendVirtualKey(inputs, VkControl, extended: false, down: true);
        if (alt) AppendVirtualKey(inputs, VkMenu, extended: false, down: true);
        if (shift) AppendVirtualKey(inputs, VkShift, extended: false, down: true);

        var extended = IsExtendedKey(vk);
        AppendVirtualKey(inputs, vk, extended, down: true);
        AppendVirtualKey(inputs, vk, extended, down: false);

        if (shift) AppendVirtualKey(inputs, VkShift, extended: false, down: false);
        if (alt) AppendVirtualKey(inputs, VkMenu, extended: false, down: false);
        if (ctrl) AppendVirtualKey(inputs, VkControl, extended: false, down: false);
        if (win) AppendVirtualKey(inputs, VkLWin, extended: true, down: false);

        return SendAll(inputs);
    }

    private static bool IsExtendedKey(ushort vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2C or 0x2D or 0x2E or 0x5B
        or 0xAD or 0xAE or 0xAF or 0xB0 or 0xB1 or 0xB2 or 0xB3;

    private static void AppendVirtualKey(List<INPUT> inputs, ushort vk, bool extended, bool down)
    {
        var scan = (ushort)MapVirtualKey(vk, 0);
        var flags = down ? 0u : KeyEventFKeyUp;
        if (extended) flags |= KeyEventFExtendedKey;

        inputs.Add(new INPUT
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                }
            }
        });
    }

    private static INPUT UnicodeKey(char ch, bool down) => new()
    {
        type = InputKeyboard,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = 0,
                wScan = ch,
                dwFlags = KeyEventFUnicode | (down ? 0u : KeyEventFKeyUp),
                time = 0,
                dwExtraInfo = IntPtr.Zero,
            }
        }
    };

    private static INPUT MouseInput(uint flags, uint mouseData) => new()
    {
        type = InputMouse,
        U = new InputUnion
        {
            mi = new MOUSEINPUT
            {
                dx = 0,
                dy = 0,
                mouseData = mouseData,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = IntPtr.Zero,
            }
        }
    };

    private static bool MoveCursor(int x, int y)
    {
        var over = SetCursorPosOverride;
        return over != null ? over(x, y) : SetCursorPos(x, y);
    }

    private static int SendInputBatch(INPUT[] inputs, int size)
    {
        var over = SendInputOverride;
        return over != null
            ? over(inputs.Length, size)
            : (int)SendInput((uint)inputs.Length, inputs, size);
    }

    private static bool SendAll(IReadOnlyList<INPUT> inputs)
    {
        if (inputs.Count == 0) return true;
        var batch = inputs as INPUT[] ?? ToArray(inputs);
        var size = Marshal.SizeOf<INPUT>();
        var offset = 0;
        var attempts = 0;
        while (offset < batch.Length && attempts < 8)
        {
            var remaining = new INPUT[batch.Length - offset];
            Array.Copy(batch, offset, remaining, 0, remaining.Length);
            var sent = SendInputBatch(remaining, size);
            if (sent <= 0) break;
            offset += sent;
            attempts++;
        }
        return offset >= batch.Length;
    }

    private static INPUT[] ToArray(IReadOnlyList<INPUT> inputs)
    {
        var arr = new INPUT[inputs.Count];
        for (var i = 0; i < arr.Length; i++) arr[i] = inputs[i];
        return arr;
    }
}
