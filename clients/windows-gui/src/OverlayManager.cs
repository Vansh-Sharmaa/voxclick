using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;

namespace Freefall.Windows;

public sealed class OverlayManager : IDisposable
{
    private AppState? _state;
    private Window? _overlayWindow;
    private Canvas? _canvas;
    private readonly Dictionary<string, UIElement> _elements = new();
    private bool _disposed = false;
    private bool _visible = true;
    private bool _paused = false;
    private int _answerToken;
    private Window? _answerWindow;
    private Border? _answerCard;
    private const int AnswerWidth = 420;
    private const int AnswerMaxHeight = 520;
    private const int AnswerLingerMs = 45_000;
    private const int SpokenLingerMs = 18_000;

    public void Initialize(AppState state)
    {
        _state = state;
        CreateOverlayWindow();
    }

    private void CreateOverlayWindow()
    {
        _overlayWindow = new Window
        {
            Title = "Freefall Overlay"
        };

        _overlayWindow.SystemBackdrop = null; // Transparent
        
        _canvas = new Canvas
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            IsHitTestVisible = false
        };

        _overlayWindow.Content = _canvas;
        
        // Make window transparent and click-through
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_overlayWindow);
        SetWindowTransparent(hwnd);
        CaptureExclusion.Apply(_overlayWindow);
        try { _overlayWindow.AppWindow.IsShownInSwitchers = false; } catch { }

        // Cover all screens
        UpdateWindowBounds();

        // This full-screen canvas overlay stays hidden: WinUI's swapchain
        // paints it opaque, so showing it would black out the desktop. The
        // floating answer card uses its own small borderless window instead.
        _overlayWindow.Closed += (s, e) => _overlayWindow = null;
    }

    private void SetWindowTransparent(IntPtr hwnd)
    {
        // WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
        const int GWL_EXSTYLE = -20;
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;

        var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);

        // Set layer attributes
        SetLayeredWindowAttributes(hwnd, 0, 255, 0x00000001); // LWA_ALPHA
    }

    private void UpdateWindowBounds()
    {
        if (_overlayWindow == null) return;
        
        // Get virtual screen bounds
        var left = GetSystemMetrics(76);  // SM_XVIRTUALSCREEN
        var top = GetSystemMetrics(77);   // SM_YVIRTUALSCREEN
        var width = GetSystemMetrics(78); // SM_CXVIRTUALSCREEN
        var height = GetSystemMetrics(79); // SM_CYVIRTUALSCREEN
        
        _overlayWindow.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(left, top, width, height));
    }

    public void ShowBuddy(BuddyState state, string? text = null, double x = 0, double y = 0)
    {
        if (_paused || !_visible || _canvas == null) return;
        
        // Remove existing buddy
        RemoveElement("buddy");
        
        var buddy = CreateBuddyVisual(state, text);
        if (x == 0 && y == 0)
        {
            var bounds = Microsoft.UI.Windowing.DisplayArea.Primary?.WorkArea ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
            Canvas.SetLeft(buddy, (bounds.Width - 180) / 2.0);
            Canvas.SetTop(buddy, 16);
        }
        else
        {
            Canvas.SetLeft(buddy, x - 24);
            Canvas.SetTop(buddy, y - 24);
        }
        
        _canvas.Children.Add(buddy);
        _elements["buddy"] = buddy;
    }

    public void HideBuddy()
    {
        RemoveElement("buddy");
    }

    public void ShowTarget(double x, double y, double width, double height, string label)
    {
        if (_paused || !_visible || _canvas == null) return;
        
        var target = new Border
        {
            Width = width,
            Height = height,
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Orange),
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
                Padding = new Thickness(4, 2, 4, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.Orange),
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold
                }
            }
        };
        
        Canvas.SetLeft(target, x);
        Canvas.SetTop(target, y);
        
        _canvas.Children.Add(target);
        _elements[$"target_{Guid.NewGuid()}"] = target;
    }

    public void ClearTargets()
    {
        var keysToRemove = new List<string>();
        foreach (var key in _elements.Keys)
        {
            if (key.StartsWith("target_"))
            {
                keysToRemove.Add(key);
            }
        }
        foreach (var key in keysToRemove)
        {
            RemoveElement(key);
        }
    }

    public void DrawLine(double x1, double y1, double x2, double y2, global::Windows.UI.Color color, double thickness = 2)
    {
        if (_paused || !_visible || _canvas == null) return;
        
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = thickness,
            StrokeDashArray = new DoubleCollection { 8, 4 }
        };
        
        _canvas.Children.Add(line);
        _elements[$"line_{Guid.NewGuid()}"] = line;
    }

    public void DrawCircle(double x, double y, double radius, global::Windows.UI.Color color, double thickness = 2)
    {
        if (_paused || !_visible || _canvas == null) return;
        
        var ellipse = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = thickness,
            Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        
        Canvas.SetLeft(ellipse, x - radius);
        Canvas.SetTop(ellipse, y - radius);
        
        _canvas.Children.Add(ellipse);
        _elements[$"circle_{Guid.NewGuid()}"] = ellipse;
    }

    public void DrawArrow(double x1, double y1, double x2, double y2, global::Windows.UI.Color color, double thickness = 2)
    {
        if (_paused || !_visible || _canvas == null) return;
        
        // Draw line
        DrawLine(x1, y1, x2, y2, color, thickness);
        
        // Draw arrowhead
        var angle = Math.Atan2(y2 - y1, x2 - x1);
        var headSize = 12;
        var x3 = x2 - headSize * Math.Cos(angle - Math.PI / 6);
        var y3 = y2 - headSize * Math.Sin(angle - Math.PI / 6);
        var x4 = x2 - headSize * Math.Cos(angle + Math.PI / 6);
        var y4 = y2 - headSize * Math.Sin(angle + Math.PI / 6);
        
        var polygon = new Polygon
        {
            Points = new PointCollection { new global::Windows.Foundation.Point(x2, y2), new global::Windows.Foundation.Point(x3, y3), new global::Windows.Foundation.Point(x4, y4) },
            Fill = new SolidColorBrush(color)
        };
        
        _canvas.Children.Add(polygon);
        _elements[$"arrowhead_{Guid.NewGuid()}"] = polygon;
    }

    public void ClearDrawings()
    {
        var keysToRemove = new List<string>();
        foreach (var key in _elements.Keys)
        {
            if (key.StartsWith("line_") || key.StartsWith("circle_") || key.StartsWith("arrowhead_"))
            {
                keysToRemove.Add(key);
            }
        }
        foreach (var key in keysToRemove)
        {
            RemoveElement(key);
        }
    }

    /// <summary>
    /// Shows the floating answer card (the "what is on my screen?" reply) in a
    /// small borderless topmost window at the bottom-right of the primary
    /// display. The window is click-through and never takes focus, so it floats
    /// over whatever the user is doing without blocking the app underneath.
    /// </summary>
    public void ShowAnswer(string text, bool spoken = false)
    {
        if (string.IsNullOrWhiteSpace(text) || _paused) return;

        EnsureAnswerWindow();
        if (_answerWindow == null) return;

        var trimmed = text.Trim();
        var (body, bodyHeight) = BuildAnswerBody(trimmed);
        var card = BuildAnswerCard(trimmed, spoken, body);
        _answerCard = card;
        _answerWindow.Content = card;

        // Measure the card in DIPs, then size the window in physical pixels so
        // the card is not clipped on a 125%/150% display.
        card.Measure(new global::Windows.Foundation.Size(AnswerWidth, double.PositiveInfinity));
        var dipHeight = card.DesiredSize.Height > 40
            ? card.DesiredSize.Height
            : Math.Clamp(bodyHeight + 90, 112, AnswerMaxHeight);
        dipHeight = Math.Min(dipHeight, AnswerMaxHeight);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_answerWindow);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1.0;
        var physW = (int)Math.Ceiling(AnswerWidth * scale);
        var physH = (int)Math.Ceiling(dipHeight * scale);

        var work = Microsoft.UI.Windowing.DisplayArea.Primary?.WorkArea
            ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        var x = work.X + Math.Max(0, work.Width - physW - 24);
        var y = work.Y + Math.Max(0, work.Height - physH - 24);
        _answerWindow.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(x, y, physW, physH));

        ShowWindowNoActivate(hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

        var token = ++_answerToken;
        // Longer answers stay up longer, so a long answer can be read in full.
        var linger = spoken
            ? SpokenLingerMs
            : Math.Clamp(20_000 + text.Length * 45, AnswerLingerMs, 120_000);
        _ = HideAnswerAfterAsync(token, linger);
    }

    /// <summary>Hides the floating answer card (a new request replaces it).</summary>
    public void ClearAnswer()
    {
        _answerToken++;
        HideAnswerWindow();
    }

    /// <summary>
    /// Shows the animated click ring at a screen point just before VoxClick
    /// clicks there. Must be called on the UI thread.
    /// </summary>
    public void ShowClickIndicator(int screenX, int screenY)
    {
        if (_paused) return;
        ClickIndicatorWindow.Show(screenX, screenY);
    }

    private void HideAnswerWindow()
    {
        if (_answerWindow == null) return;
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_answerWindow);
            ShowWindowNoActivate(hwnd, SW_HIDE);
        }
        catch
        {
            // The window may already be closing.
        }
    }

    private async Task HideAnswerAfterAsync(int token, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs);
        }
        catch
        {
            return;
        }

        var window = _answerWindow;
        if (window == null) return;
        window.DispatcherQueue.TryEnqueue(() =>
        {
            if (token == _answerToken)
            {
                HideAnswerWindow();
            }
        });
    }

    private void EnsureAnswerWindow()
    {
        if (_answerWindow != null) return;

        var window = new Window { Title = "VoxClick Answer" };
        window.SystemBackdrop = null;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);

        // Borderless popup: strip the caption and resize frame so only our card
        // shows, with no title bar or window chrome.
        const int GWL_STYLE = -16;
        const int WS_POPUP = unchecked((int)0x80000000);
        const int WS_CAPTION = 0x00C00000;
        const int WS_THICKFRAME = 0x00040000;
        const int WS_SYSMENU = 0x00080000;
        const int WS_MINIMIZEBOX = 0x00020000;
        const int WS_MAXIMIZEBOX = 0x00010000;
        var style = GetWindowLong(hwnd, GWL_STYLE);
        style &= ~(WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        style |= WS_POPUP;
        SetWindowLong(hwnd, GWL_STYLE, style);

        // Topmost, out of Alt+Tab and the taskbar, never activated, click-through.
        const int GWL_EXSTYLE = -20;
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const int WS_EX_TRANSPARENT = 0x00000020;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);
        // Full opacity: WS_EX_LAYERED is only here so WS_EX_TRANSPARENT really
        // passes mouse clicks through to the window underneath.
        SetLayeredWindowAttributes(hwnd, 0, 255, 0x00000001); // LWA_ALPHA

        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        try { window.AppWindow.IsShownInSwitchers = false; } catch { }
        try
        {
            // DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2 (Windows 11)
            var pref = 2;
            DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int));
        }
        catch
        {
            // Older Windows: square corners, still a clean dark card.
        }

        CaptureExclusion.Apply(window);

        window.Closed += (s, e) =>
        {
            _answerWindow = null;
            _answerCard = null;
        };
        _answerWindow = window;
    }

    private Border BuildAnswerCard(string text, bool spoken, UIElement body)
    {
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        header.Children.Add(new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 37, 99, 235)),
            Child = new FontIcon
            {
                Glyph = "\uE945",
                FontSize = 11,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
            }
        });
        header.Children.Add(new TextBlock
        {
            Text = spoken ? "VoxClick" : "VoxClick · screen answer",
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 96, 165, 250)),
            VerticalAlignment = VerticalAlignment.Center
        });

        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsHitTestVisible = false
        };

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(header);
        stack.Children.Add(scroll);

        return new Border
        {
            Width = AnswerWidth,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 17, 20, 27)),
            BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 96, 165, 250)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 12, 16, 14),
            Child = stack
        };
    }

    private static (UIElement Body, double Height) BuildAnswerBody(string text)
    {
        var body = new StackPanel { Spacing = 4 };
        double height = 0;
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var raw in normalized.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                body.Children.Add(new Border { Height = 2 });
                height += 6;
                continue;
            }

            var trimmed = line.TrimStart();
            var heading = false;
            if (trimmed.StartsWith("### "))
            {
                trimmed = trimmed[4..].Trim();
                heading = true;
            }
            else if (trimmed.StartsWith("## "))
            {
                trimmed = trimmed[3..].Trim();
                heading = true;
            }
            else if (trimmed.StartsWith("# "))
            {
                trimmed = trimmed[2..].Trim();
                heading = true;
            }

            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
            {
                trimmed = "•  " + trimmed[2..];
            }

            trimmed = trimmed.Replace("`", "");
            body.Children.Add(new TextBlock
            {
                Text = trimmed,
                FontSize = heading ? 14.5 : 13,
                FontWeight = heading ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = new SolidColorBrush(heading
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 226, 232, 240)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 203, 213, 225)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = heading ? 20 : 18,
                IsTextSelectionEnabled = false
            });

            // Estimate wrapped lines so the window can be sized before layout.
            var perLine = heading ? 44.0 : 52.0;
            var wrapped = Math.Max(1, (int)Math.Ceiling(trimmed.Length / perLine));
            height += wrapped * (heading ? 20 : 18) + 4;
        }

        return (body, height);
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (_overlayWindow != null)
        {
            _overlayWindow.DispatcherQueue.TryEnqueue(() =>
            {
                if (visible)
                {
                    _overlayWindow.ShowWindow();
                }
                else
                {
                    _overlayWindow.HideWindow();
                }
            });
        }
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused)
        {
            ClearAll();
        }
    }

    private void ClearAll()
    {
        if (_canvas != null)
        {
            _canvas.Children.Clear();
        }
        _elements.Clear();
    }

    private void RemoveElement(string key)
    {
        if (_elements.TryGetValue(key, out var element))
        {
            _canvas?.Children.Remove(element);
            _elements.Remove(key);
        }
    }

    private Border CreateBuddyVisual(BuddyState state, string? text)
    {
        var color = state switch
        {
            BuddyState.Idle => Microsoft.UI.Colors.Gray,
            BuddyState.Listening => Microsoft.UI.Colors.Orange,
            BuddyState.Thinking => Microsoft.UI.Colors.Blue,
            BuddyState.Working => Microsoft.UI.Colors.Green,
            BuddyState.Waiting => Microsoft.UI.Colors.Yellow,
            BuddyState.Paused => Microsoft.UI.Colors.Orange,
            BuddyState.Error => Microsoft.UI.Colors.Red,
            BuddyState.Done => Microsoft.UI.Colors.Green,
            _ => Microsoft.UI.Colors.Gray
        };

        var border = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(24),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(3),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };

        return border;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        
        _answerWindow?.Close();
        _answerWindow = null;
        _answerCard = null;
        _overlayWindow?.Close();
        _overlayWindow = null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    private static extern bool ShowWindowNoActivate(IntPtr hWnd, int nCmdShow);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
}