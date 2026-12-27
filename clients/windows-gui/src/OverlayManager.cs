using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using VoxClick.Windows.UI;

namespace VoxClick.Windows;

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
    private VoiceOverlayWindow? _answerHud;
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
            Title = "VoxClick Overlay"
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

        var target = new Grid
        {
            Width = width,
            Height = height,
        };
        target.Children.Add(new Border
        {
            BorderBrush = UiKit.Brush("AppAccentTextBrush"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
            Margin = new Thickness(-3),
        });
        target.Children.Add(new Border
        {
            BorderBrush = UiKit.Brush("AppAccentBrush"),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6),
        });
        target.Children.Add(new Border
        {
            Background = UiKit.Brush("AppAccentBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 4),
            Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = label,
                FontSize = UiTokens.FontMeta,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = UiKit.Brush("AppAccentTextBrush"),
                FontFamily = new FontFamily(UiTokens.FontTextFamily),
            },
        });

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
        var ink = MonochromeInk(color);

        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = new SolidColorBrush(ink),
            StrokeThickness = thickness,
            StrokeDashArray = new DoubleCollection { 8, 4 }
        };
        
        _canvas.Children.Add(line);
        _elements[$"line_{Guid.NewGuid()}"] = line;
    }

    public void DrawCircle(double x, double y, double radius, global::Windows.UI.Color color, double thickness = 2)
    {
        if (_paused || !_visible || _canvas == null) return;
        var ink = MonochromeInk(color);

        var ellipse = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Stroke = new SolidColorBrush(ink),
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
        var ink = MonochromeInk(color);
        
        // Draw line
        DrawLine(x1, y1, x2, y2, ink, thickness);
        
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
            Fill = new SolidColorBrush(ink)
        };
        
        _canvas.Children.Add(polygon);
        _elements[$"arrowhead_{Guid.NewGuid()}"] = polygon;
    }

    /// <summary>Keeps model-supplied drawing colors on the monochrome palette.</summary>
    internal static global::Windows.UI.Color MonochromeInk(global::Windows.UI.Color color)
    {
        var gray = (byte)Math.Clamp(
            (int)Math.Round(0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B),
            0,
            255);
        return global::Windows.UI.Color.FromArgb(color.A, gray, gray, gray);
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
    /// Shows a reply in the shared top-center monochrome answer card. The HUD
    /// stays click-through and never takes focus, so it floats over whatever
    /// the user is doing without blocking the app underneath.
    /// </summary>
    /// <summary>
    /// Adopts an active listening/status notch so Q&amp;A answers morph seamlessly
    /// inside the same top-edge notch instead of spawning a second window.
    /// </summary>
    public void AdoptHud(VoiceOverlayWindow? hud)
    {
        if (hud != null && !hud.IsClosed)
        {
            _answerHud = hud;
        }
    }

    public void ShowAnswer(string text, bool spoken = false)
    {
        if (string.IsNullOrWhiteSpace(text) || _paused) return;

        var dispatcher = _overlayWindow?.DispatcherQueue ?? _answerHud?.DispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => ShowAnswer(text, spoken));
            return;
        }

        if (_answerHud == null || _answerHud.IsClosed)
        {
            _answerHud = new VoiceOverlayWindow(showInitialListening: false);
        }

        _answerHud.ShowAnswer(text.Trim());

        var token = ++_answerToken;
        // Longer answers stay up longer, so a long answer can be read in full.
        var linger = spoken
            ? SpokenLingerMs
            : Math.Clamp(20_000 + text.Length * 45, AnswerLingerMs, 120_000);
        _ = HideAnswerAfterAsync(token, linger);
    }

    /// <summary>Hides the answer card (a new request replaces it).</summary>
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
        try
        {
            if (_answerHud != null && !_answerHud.IsClosed && _answerHud.CurrentState == HudState.Answer)
            {
                _answerHud.HidePill();
            }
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

        if (token == _answerToken)
        {
            HideAnswerWindow();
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

    public void ShowGuideStep(GuideWalkthroughSession session)
    {
        ClearGuideStep();
        if (_paused || !_visible || _canvas == null || !session.IsActive || session.CurrentStep == null)
            return;

        UpdateWindowBounds();
        var vLeft = GetSystemMetrics(76);
        var vTop = GetSystemMetrics(77);
        var step = session.CurrentStep;
        var rect = step.TargetRect;

        if (rect.Width > 0 && rect.Height > 0)
        {
            var box = new Border
            {
                Width = rect.Width + 8,
                Height = rect.Height + 8,
                BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xEE, 0x30, 0xD1, 0x58)),
                BorderThickness = new Thickness(2.5),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x1E, 0x30, 0xD1, 0x58)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(box, rect.X - vLeft - 4);
            Canvas.SetTop(box, rect.Y - vTop - 4);
            _canvas.Children.Add(box);
            _elements["guide_box"] = box;

            ClickIndicatorWindow.Show(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        }

        var banner = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(8),
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppAccentBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = UiKit.Text(
                string.IsNullOrWhiteSpace(session.Notice)
                    ? $"{session.StepBanner}: {step.Instruction}"
                    : $"{session.StepBanner}: {step.Instruction}\n{session.Notice}",
                UiTextStyle.BodyStrong,
                wrap: true),
        };
        Canvas.SetLeft(banner, Math.Max(8, rect.X - vLeft));
        Canvas.SetTop(banner, Math.Max(8, rect.Y - vTop - 38));
        _canvas.Children.Add(banner);
        _elements["guide_banner"] = banner;
    }

    public void ClearGuideStep()
    {
        RemoveElement("guide_box");
        RemoveElement("guide_banner");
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
        var brush = state switch
        {
            BuddyState.Idle or BuddyState.Paused => UiKit.Brush("AppTextMutedBrush"),
            BuddyState.Waiting or BuddyState.Error => UiKit.Brush("AppTextSecondaryBrush"),
            _ => UiKit.Brush("AppAccentBrush"),
        };

        return new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(24),
            BorderBrush = brush,
            BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _answerHud?.Close(); } catch { }
        _answerHud = null;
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