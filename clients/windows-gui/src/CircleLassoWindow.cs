using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.System;

namespace VoxClick.Windows.UI;

/// <summary>
/// Transparent topmost stroke-capture window for "circle while talking".
/// Converts the user's drawn loop into a physical-pixel region bbox via
/// <see cref="RegionMath.DipStrokeToPhysicalBox"/>, then closes immediately so
/// screen input returns to click-through. Escape cancels and dismisses.
/// </summary>
public sealed class CircleLassoWindow : Window
{
    private readonly Action<RectInt32?> _onCompleted;
    private readonly RectInt32 _bounds;
    private readonly double _scale;
    private readonly List<(double X, double Y)> _points = new();
    private Canvas _canvas = null!;
    private Polyline _stroke = null!;
    private bool _drawing;
    private bool _done;

    public CircleLassoWindow(Action<RectInt32?> onCompleted)
    {
        _onCompleted = onCompleted;
        var vLeft = GetSystemMetrics(76);
        var vTop = GetSystemMetrics(77);
        var vWidth = GetSystemMetrics(78);
        var vHeight = GetSystemMetrics(79);
        _bounds = (vWidth > 0 && vHeight > 0)
            ? new RectInt32(vLeft, vTop, vWidth, vHeight)
            : (Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds ?? new RectInt32(0, 0, 1920, 1080));

        Title = "Circle Area";
        SystemBackdrop = null;
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            presenter.SetBorderAndTitleBar(false, false);

        BuildContent();
        AppWindow.MoveAndResize(_bounds);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 0;
        _scale = dpi > 0 ? dpi / 96.0 : 1.0;

        CaptureExclusion.Apply(this);
        Activated += (_, _) => _canvas.Focus(FocusState.Programmatic);
        Closed += (_, _) => Finish(null);
    }

    private void BuildContent()
    {
        _canvas = new Canvas
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(12, 0, 0, 0)),
            IsTabStop = true,
        };
        _stroke = new Polyline
        {
            Stroke = UiKit.Brush("AppAccentBrush"),
            StrokeThickness = 3,
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(_stroke);

        _canvas.PointerPressed += (_, e) =>
        {
            var pt = e.GetCurrentPoint(_canvas).Position;
            _drawing = true;
            _points.Clear();
            _stroke.Points.Clear();
            _points.Add((pt.X, pt.Y));
            _stroke.Points.Add(pt);
        };
        _canvas.PointerMoved += (_, e) =>
        {
            if (!_drawing) return;
            var pt = e.GetCurrentPoint(_canvas).Position;
            _points.Add((pt.X, pt.Y));
            _stroke.Points.Add(pt);
        };
        _canvas.PointerReleased += (_, _) =>
        {
            if (!_drawing) return;
            _drawing = false;
            var scale = ScaleForStroke(_points);
            var box = RegionMath.DipStrokeToPhysicalBox(_points, _bounds, scale);
            Finish(box);
        };
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            args.Handled = true;
            Finish(null);
        };
        _canvas.KeyboardAccelerators.Add(escape);
        _canvas.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                Finish(null);
            }
        };
        Content = _canvas;
    }

    private void Finish(RectInt32? rect)
    {
        if (_done) return;
        _done = true;
        _onCompleted(rect);
        try { Close(); } catch { }
    }

    private double ScaleForStroke(List<(double X, double Y)> points)
    {
        if (points.Count == 0) return _scale;
        double sumX = 0, sumY = 0;
        foreach (var (x, y) in points)
        {
            sumX += x;
            sumY += y;
        }
        var pt = new POINT
        {
            X = _bounds.X + (int)Math.Round((sumX / points.Count) * _scale),
            Y = _bounds.Y + (int)Math.Round((sumY / points.Count) * _scale),
        };
        var mon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0 && dpiX > 0)
        {
            return dpiX / 96.0;
        }
        return _scale;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
