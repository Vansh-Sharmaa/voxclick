using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
        
        // Cover all screens
        UpdateWindowBounds();
        
        _overlayWindow.Closed += (s, e) => _overlayWindow = null;
    }

    private void SetWindowTransparent(IntPtr hwnd)
    {
        // WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW
        const int GWL_EXSTYLE = -20;
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        
        var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW);
        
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
}