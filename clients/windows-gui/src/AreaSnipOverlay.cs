using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace VoxClick.Windows;

/// <summary>
/// Roamies-inspired "Ask about an area" overlay: lets the user drag-select
/// any region of the screen, captures a cropped PNG, and hands it to the agent.
/// </summary>
public sealed class AreaSnipOverlay : Window
{
    private readonly Canvas _canvas;
    private readonly Border _selectionBox;
    private readonly Action<Rectangle, string> _onCaptured;
    private readonly RectInt32 _bounds;
    private bool _dragging;
    private double _startX;
    private double _startY;
    private double _curX;
    private double _curY;
    private bool _closed;

    public AreaSnipOverlay(Action<Rectangle, string> onCaptured)
    {
        _onCaptured = onCaptured;
        Title = "VoxClick Area Select";

        _selectionBox = new Border
        {
            BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(8),
            Visibility = Visibility.Collapsed,
        };

        var hintPill = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xEC, 0x09, 0x09, 0x0B)),
            BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 7, 14, 7),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 24, 0, 0),
            Child = new TextBlock
            {
                Text = "Drag to select an area to ask about  •  Esc to cancel",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, 0xFA, 0xFA, 0xFA)),
            },
        };

        _canvas = new Canvas
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x55, 0x00, 0x00, 0x00)),
        };
        _canvas.Children.Add(_selectionBox);

        var root = new Grid();
        root.Children.Add(_canvas);
        root.Children.Add(hintPill);
        root.PointerPressed += OnPointerPressed;
        root.PointerMoved += OnPointerMoved;
        root.PointerReleased += OnPointerReleased;
        root.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Escape) CloseSafe();
        };

        Content = root;

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMinimizable = false;
            p.IsMaximizable = false;
            p.SetBorderAndTitleBar(false, false);
        }

        var vLeft = GetSystemMetrics(76);
        var vTop = GetSystemMetrics(77);
        var vWidth = GetSystemMetrics(78);
        var vHeight = GetSystemMetrics(79);
        _bounds = (vWidth > 0 && vHeight > 0)
            ? new RectInt32(vLeft, vTop, vWidth, vHeight)
            : (DisplayArea.Primary?.OuterBounds ?? new RectInt32(0, 0, 1920, 1080));
        try { AppWindow.MoveAndResize(_bounds); } catch { }
        try { AppWindow.IsShownInSwitchers = false; } catch { }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        CaptureExclusion.Apply(hwnd);
        Activate();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _dragging = true;
        _startX = _curX = pt.Position.X;
        _startY = _curY = pt.Position.Y;
        _selectionBox.Visibility = Visibility.Visible;
        UpdateSelectionRect();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var pt = e.GetCurrentPoint(_canvas);
        _curX = pt.Position.X;
        _curY = pt.Position.Y;
        UpdateSelectionRect();
    }

    private async void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        var pt = e.GetCurrentPoint(_canvas);
        _curX = pt.Position.X;
        _curY = pt.Position.Y;

        var left = (int)Math.Round(Math.Min(_startX, _curX));
        var top = (int)Math.Round(Math.Min(_startY, _curY));
        var w = (int)Math.Round(Math.Abs(_curX - _startX));
        var h = (int)Math.Round(Math.Abs(_curY - _startY));

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1.0;

        CloseSafe();
        if (w < 16 || h < 16) return;

        await Task.Delay(50);
        var rect = new Rectangle(
            _bounds.X + (int)Math.Round(left * scale),
            _bounds.Y + (int)Math.Round(top * scale),
            Math.Max(16, (int)Math.Round(w * scale)),
            Math.Max(16, (int)Math.Round(h * scale)));

        var snipPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VoxClick",
            "area-snip.png");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(snipPath)!);
            using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, rect.Size, CopyPixelOperation.SourceCopy);
            bmp.Save(snipPath, ImageFormat.Png);
            _onCaptured(rect, snipPath);
        }
        catch { }
    }

    private void UpdateSelectionRect()
    {
        var left = Math.Min(_startX, _curX);
        var top = Math.Min(_startY, _curY);
        var w = Math.Max(1, Math.Abs(_curX - _startX));
        var h = Math.Max(1, Math.Abs(_curY - _startY));
        Canvas.SetLeft(_selectionBox, left);
        Canvas.SetTop(_selectionBox, top);
        _selectionBox.Width = w;
        _selectionBox.Height = h;
    }

    private void CloseSafe()
    {
        if (_closed) return;
        _closed = true;
        try { Close(); } catch { }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
