using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace VoxClick.Windows.UI;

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
    private Canvas _canvas = null!;
    private Border _selection = null!;
    private Button _cancelButton = null!;
    private EventHandler<AppTheme>? _themeHandler;
    private Point _start;
    private bool _dragging;
    private bool _done;

    public RegionPickerWindow(Action<RectInt32?> onPicked)
    {
        _onPicked = onPicked;
        _bounds = Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds
                  ?? new RectInt32(0, 0, 1920, 1080);

        Title = Loc.Get("regionpicker.title");
        SystemBackdrop = null;

        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
        }

        Content = BuildContent();
        ThemeManager.RegisterWindow(this);

        _themeHandler = (_, _) => DispatcherQueue.TryEnqueue(RebuildForTheme);
        ThemeManager.ThemeChanged += _themeHandler;

        AppWindow.MoveAndResize(_bounds);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 0;
        _scale = dpi > 0 ? dpi / 96.0 : 1.0;

        CaptureExclusion.Apply(this);

        Closed += (_, _) =>
        {
            if (_themeHandler != null)
            {
                ThemeManager.ThemeChanged -= _themeHandler;
                _themeHandler = null;
            }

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
            _cancelButton.Focus(FocusState.Programmatic);
        };
    }

    private Grid BuildContent()
    {
        _canvas = new Canvas
        {
            Background = UiKit.Brush("AppScrimBrush"),
        };
        _canvas.PointerPressed += OnPressed;
        _canvas.PointerMoved += OnMoved;
        _canvas.PointerReleased += OnReleased;
        _canvas.PointerCanceled += OnCanceled;

        var accent = UiKit.Color("AppAccentBrush");
        _selection = new Border
        {
            BorderBrush = UiKit.Brush("AppAccentBrush"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(36, accent.R, accent.G, accent.B)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(_selection);

        var title = UiKit.Text(Loc.Get("regionpicker.title"), UiTextStyle.BodyStrong);
        var hint = UiKit.Text(Loc.Get("regionpicker.hint"), UiTextStyle.Caption);
        var copy = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, hint },
        };

        var divider = new Border
        {
            Width = 1,
            Height = 22,
            Background = UiKit.Brush("AppBorderSubtleBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 0),
        };

        var escKey = UiKit.Keycap("Esc");
        escKey.VerticalAlignment = VerticalAlignment.Center;

        _cancelButton = UiKit.GhostButton(Loc.Get("common.cancel"), () => ClosePicker(null));
        _cancelButton.Padding = new Thickness(10, 5, 10, 5);
        _cancelButton.MinHeight = 30;

        var escape = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            args.Handled = true;
            ClosePicker(null);
        };
        _cancelButton.KeyboardAccelerators.Add(escape);

        var barRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
            Children =
            {
                UiKit.IconBadge(AppIconKind.Region, 32, accent: true, radius: UiTokens.RadiusSmall),
                copy,
                divider,
                escKey,
                _cancelButton,
            },
        };

        var topBar = new Border
        {
            Background = UiKit.Brush("AppHudSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppHudBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusLarge),
            Padding = new Thickness(12, 8, 10, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 16, 24, 0),
            Child = barRow,
        };

        var root = new Grid();
        root.Children.Add(_canvas);
        root.Children.Add(topBar);
        UiKit.ApplyControlResources(root);
        return root;
    }

    private void RebuildForTheme()
    {
        if (_done) return;

        var selectionVisible = _selection.Visibility;
        var left = Canvas.GetLeft(_selection);
        var top = Canvas.GetTop(_selection);
        var width = _selection.Width;
        var height = _selection.Height;

        Content = BuildContent();
        _selection.Visibility = selectionVisible;
        Canvas.SetLeft(_selection, left);
        Canvas.SetTop(_selection, top);
        _selection.Width = width;
        _selection.Height = height;
        ThemeManager.ApplyToWindow(this);
        _cancelButton.Focus(FocusState.Programmatic);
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
