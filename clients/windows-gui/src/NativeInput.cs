using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

internal enum MouseButton
{
    Left,
    Right,
    Middle,
}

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

    private const uint MouseEventFMove = 0x0001;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFRightDown = 0x0008;
    private const uint MouseEventFRightUp = 0x0010;
    private const uint MouseEventFMiddleDown = 0x0020;
    private const uint MouseEventFMiddleUp = 0x0040;
    private const uint MouseEventFWheel = 0x0800;
    private const uint MouseEventFHWheel = 0x1000;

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

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>Test seams: replace the Win32 calls so failure/partial-send paths can be verified.</summary>
    internal static Func<int, int, bool>? SetCursorPosOverride;
    internal static Func<int, int, int>? SendInputOverride;
    internal static Action<uint>? MouseFlagsObserver;
    internal static Func<uint>? GetClipboardSequenceNumberOverride;

    /// <summary>Returns the current Win32 clipboard sequence number.</summary>
    public static uint ClipboardSequenceNumber() =>
        GetClipboardSequenceNumberOverride?.Invoke() ?? GetClipboardSequenceNumber();

    /// <summary>
    /// Returns true when the clipboard sequence number still matches <paramref name="expectedSequenceNumber"/>,
    /// indicating no external process modified the clipboard since paste began.
    /// </summary>
    public static bool CanRestoreClipboard(uint expectedSequenceNumber) =>
        ClipboardSequenceNumber() == expectedSequenceNumber;

    /// <summary>
    /// Invokes <paramref name="restoreAction"/> only if the clipboard sequence number has not changed
    /// externally since <paramref name="expectedSequenceNumber"/> was captured.
    /// </summary>
    public static bool TryRestoreClipboard(uint expectedSequenceNumber, Action restoreAction)
    {
        if (restoreAction == null) return false;
        if (!CanRestoreClipboard(expectedSequenceNumber)) return false;
        restoreAction();
        return true;
    }

    /// <summary>Clicks at physical screen coordinates with the left mouse button.</summary>
    public static bool Click(int x, int y) => Click(x, y, MouseButton.Left);

    public static bool Click(int x, int y, MouseButton button)
    {
        if (!MoveCursor(x, y)) return false;
        var inputs = new[]
        {
            MouseInput(ButtonDownFlag(button), 0),
            MouseInput(ButtonUpFlag(button), 0),
        };
        return SendAll(inputs);
    }

    public static bool RightClick(int x, int y) => Click(x, y, MouseButton.Right);

    public static bool MiddleClick(int x, int y) => Click(x, y, MouseButton.Middle);

    /// <summary>Moves the pointer to a point without clicking (for hover menus and tooltips).</summary>
    public static bool MoveTo(int x, int y) => MoveCursor(x, y);

    public static bool Hover(int x, int y, int settleMs = 80)
    {
        if (!MoveCursor(x, y)) return false;
        if (settleMs > 0) System.Threading.Thread.Sleep(settleMs);
        return true;
    }

    /// <summary>Two clicks at the same point; both press/release pairs are sent in one batch.</summary>
    public static bool DoubleClick(int x, int y, int intervalMs = 40)
    {
        if (!MoveCursor(x, y)) return false;
        var first = SendAll(new[]
        {
            MouseInput(MouseEventFLeftDown, 0),
            MouseInput(MouseEventFLeftUp, 0),
        });
        if (!first) return false;
        if (intervalMs > 0) System.Threading.Thread.Sleep(intervalMs);
        return SendAll(new[]
        {
            MouseInput(MouseEventFLeftDown, 0),
            MouseInput(MouseEventFLeftUp, 0),
        });
    }

    /// <summary>Drags with the left button held, interpolating pointer moves so apps that track strokes receive them.</summary>
    public static bool Drag(int fromX, int fromY, int toX, int toY, int durationMs = 280) =>
        Stroke(new[] { (fromX, fromY), (toX, toY) }, durationMs);

    /// <summary>
    /// Draws a freehand/polyline stroke with the left button held. The button
    /// is always released, even when a pointer move or send fails partway.
    /// </summary>
    public static bool Stroke(IReadOnlyList<(int X, int Y)> points, int durationMs = 300)
    {
        if (points == null || points.Count == 0) return false;
        if (!MoveCursor(points[0].X, points[0].Y)) return false;

        var path = BuildStrokePath(points);
        var perStepDelay = path.Count > 1 ? Math.Max(0, durationMs) / (path.Count - 1) : 0;

        if (!SendAll(new[] { MouseInput(MouseEventFLeftDown, 0) }))
        {
            SendAll(new[] { MouseInput(MouseEventFLeftUp, 0) });
            return false;
        }

        var moved = true;
        try
        {
            for (var i = 0; i < path.Count; i++)
            {
                if (!MoveCursor(path[i].X, path[i].Y))
                {
                    moved = false;
                    break;
                }
                if (!SendAll(new[] { MouseInput(MouseEventFMove, 0) }))
                {
                    moved = false;
                    break;
                }
                if (perStepDelay >= 3) System.Threading.Thread.Sleep(perStepDelay);
                else if (perStepDelay > 0) System.Threading.Thread.Yield();
            }
        }
        finally
        {
            moved &= SendAll(new[] { MouseInput(MouseEventFLeftUp, 0) });
        }
        return moved;
    }

    private static uint ButtonDownFlag(MouseButton button) => button switch
    {
        MouseButton.Right => MouseEventFRightDown,
        MouseButton.Middle => MouseEventFMiddleDown,
        _ => MouseEventFLeftDown,
    };

    private static uint ButtonUpFlag(MouseButton button) => button switch
    {
        MouseButton.Right => MouseEventFRightUp,
        MouseButton.Middle => MouseEventFMiddleUp,
        _ => MouseEventFLeftUp,
    };

    private static List<(int X, int Y)> BuildStrokePath(IReadOnlyList<(int X, int Y)> points)
    {
        var path = new List<(int X, int Y)>();
        for (var i = 1; i < points.Count; i++)
        {
            var (x0, y0) = points[i - 1];
            var (x1, y1) = points[i];
            var dx = x1 - x0;
            var dy = y1 - y0;
            var distance = Math.Sqrt(dx * (double)dx + dy * (double)dy);
            var steps = Math.Clamp((int)Math.Ceiling(distance / 10.0), 2, 120);
            for (var s = 1; s <= steps; s++)
            {
                var t = s / (double)steps;
                path.Add(((int)Math.Round(x0 + dx * t), (int)Math.Round(y0 + dy * t)));
            }
        }
        return path;
    }

    /// <summary>Positive delta scrolls up/right, negative scrolls down/left (120 = one notch).</summary>
    public static bool Scroll(int delta, bool horizontal = false)
    {
        return SendAll(new[] { MouseInput(horizontal ? MouseEventFHWheel : MouseEventFWheel, unchecked((uint)delta)) });
    }

    /// <summary>Gap between typed characters. Apps such as Windows 11 Notepad
    /// drop or repeat characters when a whole sentence arrives in one
    /// SendInput burst; 10 ms per character keeps their input queue in step
    /// (about 100 characters a second, still faster than typing).</summary>
    internal static int TypedCharGapMs = 10;

    /// <summary>Types text as Unicode key events (no clipboard, no PowerShell).</summary>
    public static bool SendText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return true;

        foreach (var ch in text)
        {
            var inputs = new List<INPUT>(2);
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

            if (!SendAll(inputs)) return false;
            if (TypedCharGapMs > 0) System.Threading.Thread.Sleep(TypedCharGapMs);
        }

        return true;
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

    private static INPUT MouseInput(uint flags, uint mouseData)
    {
        MouseFlagsObserver?.Invoke(flags);
        return new INPUT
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
    }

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
