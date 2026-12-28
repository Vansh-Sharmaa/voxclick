using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkiaSharp;
using Windows.Graphics;
using VoxClick.Windows.UI;

namespace VoxClick.Windows;

public sealed class OverlayManager : IDisposable
{
    private AppState? _state;
    private Window? _overlayWindow;
    private Canvas? _canvas;
    private SkiaScreenOverlay? _skiaOverlay;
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
        _skiaOverlay = new SkiaScreenOverlay(_overlayWindow?.DispatcherQueue);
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
        if (_paused || !_visible) return;
        _skiaOverlay?.AddBox(
            (float)x,
            (float)y,
            (float)width,
            (float)height,
            ToSkColor(UiKit.Color("AppAccentBrush")),
            string.IsNullOrWhiteSpace(label) ? null : label,
            2f,
            SkiaScreenOverlay.MarkCategory.Target);
    }

    public void ClearTargets()
    {
        _skiaOverlay?.ClearCategory(SkiaScreenOverlay.MarkCategory.Target);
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
        if (_paused || !_visible) return;
        _skiaOverlay?.AddPenStroke(
            new[] { new SKPoint((float)x1, (float)y1), new SKPoint((float)x2, (float)y2) },
            ToSkColor(color),
            (float)thickness,
            SkiaScreenOverlay.MarkCategory.Drawing);
    }

    public void DrawCircle(double x, double y, double radius, global::Windows.UI.Color color, double thickness = 2)
    {
        if (_paused || !_visible) return;
        _skiaOverlay?.AddRing(
            (float)x,
            (float)y,
            (float)radius,
            ToSkColor(color),
            (float)thickness,
            SkiaScreenOverlay.MarkCategory.Drawing);
    }

    public void DrawArrow(double x1, double y1, double x2, double y2, global::Windows.UI.Color color, double thickness = 2)
    {
        if (_paused || !_visible) return;
        _skiaOverlay?.AddArrow(
            (float)x1,
            (float)y1,
            (float)x2,
            (float)y2,
            ToSkColor(color),
            (float)thickness,
            SkiaScreenOverlay.MarkCategory.Drawing);
    }

    public void DrawPen(IReadOnlyList<SKPoint> points, global::Windows.UI.Color color, double thickness = 3)
    {
        if (_paused || !_visible) return;
        _skiaOverlay?.AddPenStroke(points, ToSkColor(color), (float)thickness, SkiaScreenOverlay.MarkCategory.Drawing);
    }

    public void DrawMarker(IReadOnlyList<SKPoint> points, global::Windows.UI.Color color, double thickness = 18)
    {
        if (_paused || !_visible) return;
        _skiaOverlay?.AddMarkerStroke(points, ToSkColor(color), (float)thickness, SkiaScreenOverlay.MarkCategory.Drawing);
    }

    public void DrawLabel(double x, double y, string text, global::Windows.UI.Color color)
    {
        if (_paused || !_visible) return;
        _skiaOverlay?.AddLabel((float)x, (float)y, text, ToSkColor(color), SkiaScreenOverlay.MarkCategory.Drawing);
    }

    private static SKColor ToSkColor(global::Windows.UI.Color color)
        => new(color.R, color.G, color.B, color.A);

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
        _skiaOverlay?.ClearCategory(SkiaScreenOverlay.MarkCategory.Drawing);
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
        _skiaOverlay?.SetVisible(visible);
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _skiaOverlay?.SetPaused(paused);
        if (paused)
        {
            ClearAll();
        }
    }

    private void ClearAll()
    {
        _skiaOverlay?.ClearAll();
        if (_canvas != null)
        {
            _canvas.Children.Clear();
        }
        _elements.Clear();
    }

    public void ShowGuideStep(GuideWalkthroughSession session)
    {
        ClearGuideStep();
        if (_paused || !_visible || !session.IsActive || session.CurrentStep == null)
            return;

        var step = session.CurrentStep;
        var rect = step.TargetRect;
        var guideGreen = new SKColor(0x30, 0xD1, 0x58, 0xEE);

        if (rect.Width > 0 && rect.Height > 0)
        {
            _skiaOverlay?.AddBox(
                rect.X - 4f,
                rect.Y - 4f,
                rect.Width + 8f,
                rect.Height + 8f,
                guideGreen,
                null,
                2.5f,
                SkiaScreenOverlay.MarkCategory.Guide);

            ClickIndicatorWindow.Show(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        }

        var bannerText = string.IsNullOrWhiteSpace(session.Notice)
            ? $"{session.StepBanner}: {step.Instruction}"
            : $"{session.StepBanner}: {step.Instruction}\n{session.Notice}";

        _skiaOverlay?.AddLabel(
            Math.Max(8f, rect.X),
            Math.Max(8f, rect.Y - 38f),
            bannerText,
            ToSkColor(UiKit.Color("AppAccentBrush")),
            SkiaScreenOverlay.MarkCategory.Guide);
    }

    public void ClearGuideStep()
    {
        _skiaOverlay?.ClearCategory(SkiaScreenOverlay.MarkCategory.Guide);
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

        _skiaOverlay?.Dispose();
        _skiaOverlay = null;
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