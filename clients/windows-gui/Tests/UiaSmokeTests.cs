using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

// Temporary runtime verification of the COM UIA interop: creates a real
// Win32 window with a real Save button and locates it.
public class UiaSmokeTests
{
    [Fact(Skip = "Manual interactive-desktop UIA smoke test; run on a foreground desktop session.")]
    public async Task LocatesRealButtonAndFocusesRealWindow()
    {
        IntPtr hwnd = IntPtr.Zero, button = IntPtr.Zero;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            hwnd = CreateWindowExW(0, "STATIC", "VoxClick UIA Test", 0x00CF0000u | 0x10000000u,
                150, 150, 420, 240, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            button = CreateWindowExW(0, "BUTTON", "Save", 0x50000000u,
                50, 50, 140, 44, hwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            ShowWindow(hwnd, 5);
            SetForegroundWindow(hwnd);
            ready.Set();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == 0x0010) break; // WM_CLOSE
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
            DestroyWindow(hwnd);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        ready.Wait(5000).Should().BeTrue();

        try
        {
            await Task.Delay(700);

            int x = 0, y = 0;
            var name = string.Empty;
            var found = await Task.Run(() => UiaLocator.TryLocate("the Save button", out x, out y, out name));

            GetWindowRect(button, out var rect);
            var cx = (rect.Left + rect.Right) / 2;
            var cy = (rect.Top + rect.Bottom) / 2;

            found.Should().BeTrue($"UIA should find the Save button (name='{name}', at {x},{y}, expected {cx},{cy})");
            name.Should().Be("Save");
            x.Should().BeInRange(cx - 3, cx + 3);
            y.Should().BeInRange(cy - 3, cy + 3);

            var title = string.Empty;
            var focused = await Task.Run(() => WindowFocus.TryFocus("the VoxClick UIA Test window", out title, excludeOwnProcess: false));
            focused.Should().BeTrue();
            title.Should().Be("VoxClick UIA Test");
        }
        finally
        {
            PostMessageW(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
            thread.Join(2000);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
