using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace Freefall.Windows.UI;

/// <summary>
/// Full-screen drag-to-select rectangle over the primary display. The selection
/// is reported in physical screen pixels (the same space the brain's frame
/// coordinates and <see cref="AppState.SetSelectedRegion"/> use). Right-click,
/// Escape-style cancel or a tiny drag reports null.
/// </summary>
public sealed class RegionPickerWindow : Window
{
    private readonly Action<RectInt32?> _onPicked;
    private readonly RectInt32 _bounds;
    private readonly double _scale;
    private readonly Canvas _canvas;
    private readonly Border _selection;
    private Point _start;
    private bool _dragging;
    private bool _done;

    public RegionPickerWindow(Action<RectInt32?> onPicked)
    {
        _onPicked = onPicked;
        _bounds = Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds
                  ?? new RectInt32(0, 0, 1920, 1080);

        Title = "Select a region";
        SystemBackdrop = null;

        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
        }

        _canvas = new Canvas
        {
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(110, 0, 0, 0))
        };
        _canvas.PointerPressed += OnPressed;
        _canvas.PointerMoved += OnMoved;
        _canvas.PointerReleased += OnReleased;
        _canvas.PointerCanceled += OnCanceled;

        _selection = new Border
        {
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue),
            BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(40, 59, 130, 246)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_selection);

        var hint = new TextBlock
        {
            Text = "Drag to select a region for the next request.",
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center
        };
        var cancel = new Button
        {
            Content = "Cancel (Esc)",
            Padding = new Thickness(14, 6, 14, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
        var escape = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            args.Handled = true;
            ClosePicker(null);
        };
        cancel.KeyboardAccelerators.Add(escape);
        cancel.Click += (_, _) => ClosePicker(null);

        var topBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Spacing = 12,
            Margin = new Thickness(0, 16, 24, 0)
        };
        topBar.Children.Add(hint);
        topBar.Children.Add(cancel);

        var root = new Grid();
        root.Children.Add(_canvas);
        root.Children.Add(topBar);
        Content = root;

        AppWindow.MoveAndResize(_bounds);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 0;
        _scale = dpi > 0 ? dpi / 96.0 : 1.0;

        CaptureExclusion.Apply(this);

        Closed += (_, _) =>
        {
            if (!_done)
            {
                _done = true;
                _onPicked(null);
            }
        };

        Activated += (_, _) =>
        {
            // Keep the picker above the other windows while it is open.
            if (WinRT.Interop.WindowNative.GetWindowHandle(this) is var h && h != IntPtr.Zero)
            {
                SetWindowPos(h, new IntPtr(-1), _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height, 0x0040);
            }
            cancel.Focus(FocusState.Programmatic);
        };
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_canvas);
        if (!point.Properties.IsLeftButtonPressed)
        {
            ClosePicker(null);
            return;
        }

        _start = point.Position;
        _dragging = true;
        _selection.Visibility = Visibility.Visible;
        Canvas.SetLeft(_selection, _start.X);
        Canvas.SetTop(_selection, _start.Y);
        _selection.Width = 0;
        _selection.Height = 0;
        _canvas.CapturePointer(e.Pointer);
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var pos = e.GetCurrentPoint(_canvas).Position;
        var x = Math.Min(_start.X, pos.X);
        var y = Math.Min(_start.Y, pos.Y);
        Canvas.SetLeft(_selection, x);
        Canvas.SetTop(_selection, y);
        _selection.Width = Math.Abs(pos.X - _start.X);
        _selection.Height = Math.Abs(pos.Y - _start.Y);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _canvas.ReleasePointerCapture(e.Pointer);

        var pos = e.GetCurrentPoint(_canvas).Position;
        var x = Math.Min(_start.X, pos.X);
        var y = Math.Min(_start.Y, pos.Y);
        var w = Math.Abs(pos.X - _start.X);
        var h = Math.Abs(pos.Y - _start.Y);
        if (w < 8 || h < 8)
        {
            ClosePicker(null);
            return;
        }

        ClosePicker(new RectInt32(
            _bounds.X + (int)Math.Round(x * _scale),
            _bounds.Y + (int)Math.Round(y * _scale),
            (int)Math.Round(w * _scale),
            (int)Math.Round(h * _scale)));
    }

    private void OnCanceled(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        ClosePicker(null);
    }

    private void ClosePicker(RectInt32? rect)
    {
        if (_done) return;
        _done = true;
        _onPicked(rect);
        Close();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
