using System;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Freefall.Windows;

/// <summary>
/// Hex-style always-on-top floating voice/status pill at top-center of the screen.
/// It is click-through, never takes focus, stays out of Alt+Tab and out of
/// screen captures, so it can float over whatever the user is doing without
/// blocking the app underneath or confusing the vision model.
/// </summary>
public sealed class VoiceOverlayWindow : Window
{
    private const int PillWidthDip = 460;
    private const int MinHeightDip = 96;
    private const int MaxHeightDip = 360;

    private readonly TextBlock _waveText;
    private readonly Border _transcriptPill;
    private readonly TextBlock _transcriptText;
    private bool _closed;

    public VoiceOverlayWindow()
    {
        Title = "VoxClick Voice";
        var root = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Colors.Transparent)
        };

        _waveText = new TextBlock
        {
            Text = "● ○ ○  Listening...",
            FontSize = 14,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var wavePill = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(240, 22, 22, 26)),
            BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(180, 70, 70, 80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(20, 10, 20, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _waveText
        };

        _transcriptText = new TextBlock
        {
            Text = "",
            FontSize = 14,
            Foreground = new SolidColorBrush(Colors.White),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _transcriptPill = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(240, 22, 22, 26)),
            BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(180, 70, 70, 80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 10, 18, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _transcriptText
        };

        root.Children.Add(wavePill);
        root.Children.Add(_transcriptPill);
        Content = root;

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMinimizable = false;
            p.IsMaximizable = false;
            p.SetBorderAndTitleBar(false, false);
        }

        ApplyNonIntrusiveStyles();
        Place(MinHeightDip);
        // Show without activating: the pill must never take focus away from the
        // app the user is working in (or that the agent is about to type into).
        ShowWindowNoActivate(WinRT.Interop.WindowNative.GetWindowHandle(this), SW_SHOWNOACTIVATE);

        Closed += (_, _) => _closed = true;
    }

    private void ApplyNonIntrusiveStyles()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        const int GWL_EXSTYLE = -20;
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;

        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        // WS_EX_LAYERED is needed for WS_EX_TRANSPARENT to pass clicks through.
        SetLayeredWindowAttributes(hwnd, 0, 255, 0x00000001); // LWA_ALPHA

        try { AppWindow.IsShownInSwitchers = false; } catch { }
        CaptureExclusion.Apply(hwnd);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void Place(int heightDip)
    {
        if (_closed)
        {
            return;
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1.0;

        var physW = (int)Math.Ceiling(PillWidthDip * scale);
        var physH = (int)Math.Ceiling(heightDip * scale);
        var area = DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
        AppWindow.MoveAndResize(new RectInt32(
            area.X + Math.Max(0, (area.Width - physW) / 2),
            area.Y + (int)Math.Round(18 * scale),
            physW,
            physH));
    }

    private static int HeightFor(string message)
    {
        var normalized = (message ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = 0;
        foreach (var line in normalized.Split('\n'))
        {
            // ~44 characters fit on one wrapped line at 14 px in a 420 px pill.
            lines += Math.Max(1, (int)Math.Ceiling(line.Length / 44.0));
        }

        return Math.Clamp(72 + lines * 20, MinHeightDip, MaxHeightDip);
    }

    public bool IsClosed => _closed;

    private void EnsureVisible()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd != IntPtr.Zero)
        {
            ShowWindowNoActivate(hwnd, SW_SHOWNOACTIVATE);
        }
    }

    /// <summary>Hides the pill without closing it so the next status reuses the window.</summary>
    public void HidePill()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd != IntPtr.Zero)
            {
                ShowWindowNoActivate(hwnd, SW_HIDE);
            }
        });
    }

    public void SetWave(string text)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            EnsureVisible();
            _waveText.Text = text;
        });
    }

    public void ShowTranscript(string text)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            EnsureVisible();
            _waveText.Text = "✓  Done";
            _transcriptText.Text = text;
            _transcriptPill.Visibility = Visibility.Visible;
            Place(HeightFor(text));
        });
    }

    public void ShowStatus(string header, string message)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            EnsureVisible();
            _waveText.Text = header;
            _transcriptText.Text = message;
            _transcriptPill.Visibility = Visibility.Visible;
            Place(HeightFor(message));
        });
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    private static int GetWindowLong(IntPtr hWnd, int nIndex) => (int)GetWindowLongPtr(hWnd, nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static void SetWindowLong(IntPtr hWnd, int nIndex, int value) => SetWindowLongPtr(hWnd, nIndex, new IntPtr(value));

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    private static extern bool ShowWindowNoActivate(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
}
