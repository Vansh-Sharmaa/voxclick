using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using VoxClick.Windows.UI;

namespace VoxClick.Windows;

/// <summary>
/// Monochrome, always-on-top voice/status HUD at the top center of the active
/// monitor. It is click-through, never takes focus, stays out of Alt+Tab and
/// out of screen captures. It starts as a compact capsule and expands into a
/// bordered answer card when there is transcript or reply text to show.
/// </summary>
public sealed class VoiceOverlayWindow : Window
{
    private const int MinHeightDip = HudPresentation.MinHeightDip;
    private const int MaxHeightDip = HudPresentation.MaxHeightDip;

    private readonly Border _capsule;
    private readonly Border _markBadge;
    private readonly Border _leftEye;
    private readonly Border _rightEye;
    private readonly Border _modeBadge;
    private readonly TextBlock _modeText;
    private readonly TextBlock _stateText;
    private readonly TextBlock _hintText;
    private readonly Grid _glyphHost;
    private readonly StackPanel _wavePanel;
    private readonly Border[] _waveBars = new Border[9];
    private readonly ScrollViewer _bodyScroller;
    private readonly TextBlock _bodyText;
    private readonly DispatcherQueueTimer _animTimer;
    private readonly DispatcherQueueTimer _waveTimer;
    private EventHandler<AppTheme>? _themeHandler;
    private HudState _state = HudState.Listening;
    private int _stateToken;
    private double _level;
    private double _smoothedLevel;
    private int _wavePhase;
    private long _nextBlinkTick;
    private long _blinkEndTick;
    private bool _bodyInterim;
    private bool _closed;

    // Window geometry/alpha state, in physical pixels.
    private bool _visible;
    private int _x, _y, _w, _h;
    private int _fromX, _fromY, _fromW, _fromH;
    private int _toX, _toY, _toW, _toH;
    private byte _alpha;
    private byte _fromAlpha;
    private byte _toAlpha;
    private long _animStartTick;
    private int _animDurationMs;
    private bool _animating;
    private bool _hideAfterAnim;
    private int _currentHeightDip = MinHeightDip;

    public VoiceOverlayWindow()
    {
        Title = Loc.Get("voice.title");

        var root = new Grid
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var leftEye = new Border
        {
            Width = 4.5,
            Height = 7,
            CornerRadius = new CornerRadius(2.25),
            Background = NotchBrush(0xFF, 0x60, 0xA5, 0xFA),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var rightEye = new Border
        {
            Width = 4.5,
            Height = 7,
            CornerRadius = new CornerRadius(2.25),
            Background = NotchBrush(0xFF, 0x60, 0xA5, 0xFA),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _leftEye = leftEye;
        _rightEye = rightEye;

        var faceEyes = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        faceEyes.Children.Add(_leftEye);
        faceEyes.Children.Add(_rightEye);

        _markBadge = new Border
        {
            Width = 26,
            Height = 22,
            CornerRadius = new CornerRadius(8),
            Background = NotchBrush(0x00, 0x00, 0x00, 0x00),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = faceEyes,
        };

        _glyphHost = new Grid
        {
            Width = 20,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _wavePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2.5,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        for (var i = 0; i < _waveBars.Length; i++)
        {
            var bar = new Border
            {
                Width = 2.5,
                Height = 4,
                CornerRadius = new CornerRadius(1.5),
                Background = WaveBarBrush(i, _waveBars.Length),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _waveBars[i] = bar;
            _wavePanel.Children.Add(bar);
        }

        var activityHost = new Grid
        {
            Width = 46,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
        };
        activityHost.Children.Add(_glyphHost);
        activityHost.Children.Add(_wavePanel);

        _stateText = UiKit.Text(Loc.Get("voice.listening"), UiTextStyle.BodyStrong);
        _stateText.Foreground = NotchBrush(0xFF, 0xFA, 0xFA, 0xFC);
        _stateText.VerticalAlignment = VerticalAlignment.Center;

        _modeText = new TextBlock
        {
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = NotchBrush(0xFF, 0x60, 0xA5, 0xFA),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _modeBadge = new Border
        {
            Background = NotchBrush(0x2E, 0x38, 0x82, 0xF6),
            BorderBrush = NotchBrush(0x4D, 0x38, 0x82, 0xF6),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _modeText,
        };

        var labelRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        labelRow.Children.Add(_stateText);
        labelRow.Children.Add(_modeBadge);

        _hintText = UiKit.Text(Loc.Get("voice.release"), UiTextStyle.Caption);
        _hintText.FontSize = 11;
        _hintText.Foreground = NotchBrush(0xB8, 0xD1, 0xD5, 0xDB);
        _hintText.VerticalAlignment = VerticalAlignment.Center;
        _hintText.HorizontalAlignment = HorizontalAlignment.Right;
        _hintText.Margin = new Thickness(8, 0, 0, 0);

        var topRow = new Grid
        {
            ColumnSpacing = 9,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(_markBadge, 0);
        topRow.Children.Add(_markBadge);
        Grid.SetColumn(activityHost, 1);
        topRow.Children.Add(activityHost);
        Grid.SetColumn(labelRow, 2);
        topRow.Children.Add(labelRow);
        Grid.SetColumn(_hintText, 3);
        topRow.Children.Add(_hintText);

        _bodyText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = UiTokens.FontBody,
            LineHeight = UiTokens.LineBody,
            Foreground = NotchBrush(0xFF, 0xF4, 0xF4, 0xF6),
            MaxWidth = 448,
            HorizontalAlignment = HorizontalAlignment.Left,
            TextAlignment = TextAlignment.Left,
        };

        _bodyScroller = new ScrollViewer
        {
            Content = _bodyText,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsHitTestVisible = false,
            MaxHeight = 232,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 8, 0, 0),
        };

        var capsuleGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        Grid.SetRow(topRow, 0);
        capsuleGrid.Children.Add(topRow);
        Grid.SetRow(_bodyScroller, 1);
        capsuleGrid.Children.Add(_bodyScroller);

        _capsule = new Border
        {
            Background = NotchBrush(0xFA, 0x05, 0x05, 0x07),
            BorderBrush = NotchRimBrush(HudState.Listening),
            BorderThickness = new Thickness(1, 0, 1, 1),
            CornerRadius = new CornerRadius(0, 0, 20, 20),
            Padding = new Thickness(14, 5, 14, 7),
            MinWidth = HudPresentation.CapsuleMinWidthDip,
            MaxWidth = 340,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = capsuleGrid,
        };
        root.Children.Add(_capsule);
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
        ThemeManager.RegisterWindow(this);

        _themeHandler = (_, _) =>
        {
            if (_closed) return;
            if (DispatcherQueue.HasThreadAccess) ApplyTheme();
            else DispatcherQueue.TryEnqueue(ApplyTheme);
        };
        ThemeManager.ThemeChanged += _themeHandler;

        _animTimer = DispatcherQueue.CreateTimer();
        _animTimer.Interval = TimeSpan.FromMilliseconds(HudMotion.PillFrameMs);
        _animTimer.IsRepeating = true;
        _animTimer.Tick += (_, _) => OnAnimTick();

        _waveTimer = DispatcherQueue.CreateTimer();
        _waveTimer.Interval = TimeSpan.FromMilliseconds(33);
        _waveTimer.IsRepeating = true;
        _waveTimer.Tick += (_, _) => OnWaveTick();
        _nextBlinkTick = Environment.TickCount64 + 2400;

        RenderState(HudState.Listening, null, interim: false, header: "Listening", animate: false);

        // Start transparent just above the resting spot, then glide/fade in.
        var start = TargetRect(MinHeightDip);
        var slide = (int)Math.Round(HudMotion.PillSlideDip * DpiScale());
        _x = _fromX = start.X;
        _y = _fromY = start.Y - slide;
        _w = _fromW = start.W;
        _h = _fromH = start.H;
        _alpha = 0;
        ApplyGeometry(_x, _y, _w, _h, _alpha);

        // Show without activating: the HUD must never take focus away from the
        // app the user is working in (or that the agent is about to type into).
        ShowWindowNoActivate(WinRT.Interop.WindowNative.GetWindowHandle(this), SW_SHOWNOACTIVATE);
        _visible = true;
        if (_state == HudState.Listening) StartWaveTimer();
        BeginAnimation(start, targetAlpha: 255, HudMotion.PillEnterMs, hidingAfter: false, fromAlpha: 0);

        Closed += (_, _) =>
        {
            _closed = true;
            if (_themeHandler != null)
            {
                ThemeManager.ThemeChanged -= _themeHandler;
                _themeHandler = null;
            }
            try { _animTimer.Stop(); } catch { }
            try { _waveTimer.Stop(); } catch { }
        };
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
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);

        try { AppWindow.IsShownInSwitchers = false; } catch { }
        try
        {
            uint noBorder = 0xFFFFFFFE; // DWMWA_COLOR_NONE
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(uint));
        }
        catch { }
        CaptureExclusion.Apply(hwnd);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

    private double DpiScale()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        return scale > 0 ? scale : 1.0;
    }

    private (int X, int Y, int W, int H) TargetRect(int heightDip)
    {
        var scale = DpiScale();
        var physW = (int)Math.Ceiling(HudPresentation.WindowWidthDip * scale);
        var physH = (int)Math.Ceiling(heightDip * scale);
        DisplayArea? area = null;
        try
        {
            var fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                var wid = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(fg);
                area = DisplayArea.GetFromWindowId(wid, DisplayAreaFallback.Primary);
            }
        }
        catch
        {
            area = null;
        }
        var bounds = area?.OuterBounds ?? DisplayArea.Primary?.OuterBounds ?? new RectInt32(0, 0, 1920, 1080);
        return (
            bounds.X + Math.Max(0, (bounds.Width - physW) / 2),
            bounds.Y + (int)Math.Round(HudPresentation.TopOffsetDip * scale),
            physW,
            physH);
    }

    private void ApplyGeometry(int x, int y, int w, int h, byte alpha)
    {
        if (_closed) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        try { AppWindow.MoveAndResize(new RectInt32(x, y, w, h)); } catch { }
        SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
    }

    private void RenderState(HudState state, string? body, bool interim, string? header, bool animate = true)
    {
        _state = state;
        var spec = HudPresentation.Spec(state);
        _stateText.Text = HudPresentation.ResolveLabel(state, header);
        var hasBody = !string.IsNullOrWhiteSpace(body);
        _hintText.Text = spec.Hint;
        _hintText.Visibility = hasBody && spec.Hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        _wavePanel.Visibility = spec.ShowWaveform ? Visibility.Visible : Visibility.Collapsed;
        _glyphHost.Visibility = spec.ShowWaveform ? Visibility.Collapsed : Visibility.Visible;
        if (!spec.ShowWaveform)
        {
            UpdateGlyph();
        }

        _bodyScroller.Visibility = hasBody ? Visibility.Visible : Visibility.Collapsed;
        _bodyText.Text = hasBody ? body!.Trim() : string.Empty;
        _bodyInterim = interim;
        _bodyText.Foreground = BodyBrush();
        _capsule.BorderBrush = NotchRimBrush(state);
        _capsule.CornerRadius = new CornerRadius(0, 0, hasBody ? 22 : 20, hasBody ? 22 : 20);
        if (!_orbMode)
        {
            _capsule.MinWidth = hasBody ? 360 : HudPresentation.CapsuleMinWidthDip;
            _capsule.MaxWidth = hasBody ? HudPresentation.CapsuleMaxWidthDip : 340;
            _capsule.Padding = hasBody
                ? new Thickness(16, 6, 16, 12)
                : new Thickness(14, 5, 14, 7);
        }

        UpdateFaceExpression(state);

        if ((state == HudState.Listening || state == HudState.Thinking) && _visible) StartWaveTimer();
        else StopWaveTimer();
        if (spec.ShowWaveform)
        {
            _wavePhase = 0;
            UpdateWaveBars();
        }

        var token = ++_stateToken;
        if (state == HudState.Done && IsFullscreenForegroundActive())
        {
            HidePillCore();
            return;
        }
        var linger = spec.LingerMs;
        if (linger > 0)
        {
            _ = LingerHideAsync(token, linger);
        }

        if (animate)
        {
            AnimateTo(HudPresentation.EstimateHeightDip(state, body), ensureVisible: true);
        }
    }

    private static AppIconKind IconFor(HudState state) => state switch
    {
        HudState.Thinking => AppIconKind.Dots,
        HudState.Acting => AppIconKind.Command,
        HudState.Done => AppIconKind.Check,
        HudState.NeedsPermission => AppIconKind.Lock,
        HudState.Error => AppIconKind.Alert,
        HudState.Answer => AppIconKind.Info,
        _ => AppIconKind.Waveform,
    };

    private static SolidColorBrush NotchBrush(byte a, byte r, byte g, byte b) =>
        new(global::Windows.UI.Color.FromArgb(a, r, g, b));

    private static SolidColorBrush NotchRimBrush(HudState state) => state switch
    {
        HudState.Listening => NotchBrush(0x73, 0x38, 0x82, 0xF6),
        HudState.Thinking => NotchBrush(0x73, 0x03, 0x8B, 0xB8),
        HudState.Acting => NotchBrush(0x66, 0x38, 0x82, 0xF6),
        HudState.Done => NotchBrush(0x73, 0x34, 0xC7, 0x59),
        HudState.NeedsPermission => NotchBrush(0x80, 0xF5, 0x9E, 0x0B),
        HudState.Error => NotchBrush(0x8C, 0xFF, 0x3B, 0x30),
        _ => NotchBrush(0x38, 0xFF, 0xFF, 0xFF),
    };

    private static SolidColorBrush WaveBarBrush(int index, int total)
    {
        var mid = (total - 1) / 2.0;
        var dist = Math.Abs(index - mid) / Math.Max(1.0, mid);
        return dist switch
        {
            <= 0.25 => NotchBrush(0xFF, 0x38, 0x82, 0xF6), // #3882F6 primary blue center
            <= 0.60 => NotchBrush(0xFF, 0x38, 0xBD, 0xF8), // sky cyan mid
            _ => NotchBrush(0xEB, 0x03, 0x8B, 0xB8),       // #038BB8 teal outer
        };
    }

    private SolidColorBrush StateGlyphBrush() => _state switch
    {
        HudState.Thinking => NotchBrush(0xFF, 0x38, 0xBD, 0xF8),
        HudState.Acting => NotchBrush(0xFF, 0x60, 0xA5, 0xFA),
        HudState.Done => NotchBrush(0xFF, 0x34, 0xC7, 0x59),
        HudState.NeedsPermission => NotchBrush(0xFF, 0xF5, 0x9E, 0x0B),
        HudState.Error => NotchBrush(0xFF, 0xFF, 0x3B, 0x30),
        _ => NotchBrush(0xFF, 0xFA, 0xFA, 0xFC),
    };

    private void UpdateGlyph()
    {
        _glyphHost.Children.Clear();
        _glyphHost.Children.Add(AppIcons.Create(IconFor(_state), 16, StateGlyphBrush()));
    }

    private void UpdateFaceExpression(HudState state, bool blinking = false)
    {
        if (_closed) return;
        SolidColorBrush eyeBrush = state switch
        {
            HudState.Listening => NotchBrush(0xFF, 0x60, 0xA5, 0xFA),
            HudState.Thinking => NotchBrush(0xFF, 0x22, 0xD3, 0xEE),
            HudState.Acting => NotchBrush(0xFF, 0x38, 0x82, 0xF6),
            HudState.Done => NotchBrush(0xFF, 0x34, 0xC7, 0x59),
            HudState.NeedsPermission => NotchBrush(0xFF, 0xF5, 0x9E, 0x0B),
            HudState.Error => NotchBrush(0xFF, 0xFF, 0x3B, 0x30),
            _ => NotchBrush(0xFF, 0xE5, 0xE7, 0xEB),
        };

        _leftEye.Background = eyeBrush;
        _rightEye.Background = eyeBrush;
        _markBadge.BorderBrush = NotchRimBrush(state);

        if (blinking)
        {
            _leftEye.Width = 5.5;
            _rightEye.Width = 5.5;
            _leftEye.Height = 1.8;
            _rightEye.Height = 1.8;
            _leftEye.CornerRadius = new CornerRadius(1);
            _rightEye.CornerRadius = new CornerRadius(1);
            return;
        }

        switch (state)
        {
            case HudState.Listening:
                var boost = Math.Clamp(_smoothedLevel, 0, 1) * 2.5;
                _leftEye.Width = 4.5;
                _rightEye.Width = 4.5;
                _leftEye.Height = 7.0 + boost;
                _rightEye.Height = 7.0 + boost;
                _leftEye.CornerRadius = new CornerRadius(2.25);
                _rightEye.CornerRadius = new CornerRadius(2.25);
                break;
            case HudState.Thinking:
                var pulse = Math.Sin(_wavePhase * 0.25) * 1.5;
                _leftEye.Width = 4.5;
                _rightEye.Width = 4.5;
                _leftEye.Height = 5.5 + Math.Max(0, pulse);
                _rightEye.Height = 5.5 + Math.Max(0, -pulse);
                _leftEye.CornerRadius = new CornerRadius(2.25);
                _rightEye.CornerRadius = new CornerRadius(2.25);
                break;
            case HudState.Done:
                _leftEye.Width = 5.5;
                _rightEye.Width = 5.5;
                _leftEye.Height = 3.2;
                _rightEye.Height = 3.2;
                _leftEye.CornerRadius = new CornerRadius(2);
                _rightEye.CornerRadius = new CornerRadius(2);
                break;
            case HudState.Error:
                _leftEye.Width = 5.0;
                _rightEye.Width = 5.0;
                _leftEye.Height = 4.0;
                _rightEye.Height = 4.0;
                _leftEye.CornerRadius = new CornerRadius(1.5);
                _rightEye.CornerRadius = new CornerRadius(1.5);
                break;
            default:
                _leftEye.Width = 4.5;
                _rightEye.Width = 4.5;
                _leftEye.Height = 6.5;
                _rightEye.Height = 6.5;
                _leftEye.CornerRadius = new CornerRadius(2.25);
                _rightEye.CornerRadius = new CornerRadius(2.25);
                break;
        }
    }

    private SolidColorBrush BodyBrush() =>
        _bodyInterim || _state is HudState.Thinking or HudState.Acting
            ? NotchBrush(0xCC, 0xCB, 0xD5, 0xE1)
            : NotchBrush(0xFF, 0xF8, 0xFA, 0xFC);

    private void ApplyTheme()
    {
        if (_closed) return;
        _capsule.Background = NotchBrush(0xFA, 0x05, 0x05, 0x07);
        _capsule.BorderBrush = NotchRimBrush(_state);
        _stateText.Foreground = NotchBrush(0xFF, 0xFA, 0xFA, 0xFC);
        _hintText.Foreground = NotchBrush(0xB8, 0xD1, 0xD5, 0xDB);
        for (var i = 0; i < _waveBars.Length; i++)
        {
            _waveBars[i].Background = WaveBarBrush(i, _waveBars.Length);
        }
        _bodyText.Foreground = BodyBrush();
        UpdateFaceExpression(_state);
        if (_glyphHost.Visibility == Visibility.Visible)
        {
            UpdateGlyph();
        }
    }

    private void StartWaveTimer()
    {
        if (_closed) return;
        try
        {
            if (!_waveTimer.IsRunning) _waveTimer.Start();
        }
        catch
        {
            // Window may be closing.
        }
    }

    private void StopWaveTimer()
    {
        try
        {
            if (_waveTimer.IsRunning) _waveTimer.Stop();
        }
        catch
        {
            // Window may be closing.
        }
    }

    private void OnWaveTick()
    {
        if (_closed || !_visible) return;
        _wavePhase++;
        _smoothedLevel += (_level - _smoothedLevel) * 0.38;

        var now = Environment.TickCount64;
        var blinking = false;
        if (_state == HudState.Listening)
        {
            if (now >= _nextBlinkTick)
            {
                _blinkEndTick = now + 130;
                _nextBlinkTick = now + 3100;
            }
            blinking = now < _blinkEndTick;
        }

        UpdateFaceExpression(_state, blinking);
        if (_wavePanel.Visibility == Visibility.Visible)
        {
            UpdateWaveBars();
        }
    }

    private void UpdateWaveBars()
    {
        if (_closed) return;
        var drive = Math.Clamp(_smoothedLevel, 0, 1);
        var amplitude = 0.22 + Math.Pow(drive, 0.65) * 0.78;
        var mid = (_waveBars.Length - 1) / 2.0;
        for (var i = 0; i < _waveBars.Length; i++)
        {
            var centerWeight = 1.0 - 0.42 * (Math.Abs(i - mid) / Math.Max(1.0, mid));
            var shape = 0.22 + 0.78 * Math.Abs(Math.Sin(_wavePhase * 0.38 + i * 0.95) * Math.Cos(_wavePhase * 0.22 + 0.6 + i * 0.3));
            var height = 3.5 + 16.5 * shape * amplitude * centerWeight;
            _waveBars[i].Height = Math.Clamp(height, 3, 20);
        }
    }

    /// <summary>Displays a compact mode pill (e.g. Command, Guide, Auto) inside the listening notch.</summary>
    public void SetModeLabel(string? modeLabel)
    {
        EnqueueState(() =>
        {
            var clean = (modeLabel ?? string.Empty).Trim();
            if (clean.Length == 0)
            {
                _modeBadge.Visibility = Visibility.Collapsed;
                _modeText.Text = string.Empty;
                return;
            }
            _modeText.Text = clean.ToUpperInvariant();
            _modeBadge.Visibility = Visibility.Visible;
        });
    }

    /// <summary>Feed the live microphone level (0..1) into the HUD waveform.</summary>
    public void SetLevel(double level)
    {
        if (_closed) return;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => SetLevel(level));
            return;
        }

        _level = Math.Clamp(level, 0, 1);
        if (_state == HudState.Listening && _visible) StartWaveTimer();
    }

    private async Task LingerHideAsync(int token, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs);
        }
        catch
        {
            return;
        }

        if (_closed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || token != _stateToken) return;
            HidePillCore();
        });
    }

    private void AnimateTo(int heightDip, bool ensureVisible)
    {
        if (_closed) return;
        _currentHeightDip = Math.Clamp(heightDip, MinHeightDip, MaxHeightDip);
        var target = TargetRect(_currentHeightDip);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        if (!_visible && ensureVisible)
        {
            var slide = (int)Math.Round(HudMotion.PillSlideDip * DpiScale());
            _visible = true;
            _x = _fromX = target.X;
            _y = _fromY = target.Y - slide;
            _w = _fromW = target.W;
            _h = _fromH = target.H;
            _alpha = 0;
            _fromAlpha = 0;
            ApplyGeometry(_x, _y, _w, _h, 0);
            ShowWindowNoActivate(hwnd, SW_SHOWNOACTIVATE);
            if (_state == HudState.Listening) StartWaveTimer();
            BeginAnimation(target, targetAlpha: 255, HudMotion.PillEnterMs, hidingAfter: false, fromAlpha: 0);
            return;
        }

        if (!_visible)
        {
            return;
        }

        _fromX = _x;
        _fromY = _y;
        _fromW = _w;
        _fromH = _h;
        _fromAlpha = _alpha;
        BeginAnimation(target, targetAlpha: 255, HudMotion.PillResizeMs, hidingAfter: false, fromAlpha: _alpha);
    }

    private void BeginAnimation((int X, int Y, int W, int H) target, byte targetAlpha, int durationMs, bool hidingAfter, byte fromAlpha)
    {
        _toX = target.X;
        _toY = target.Y;
        _toW = target.W;
        _toH = target.H;
        _toAlpha = targetAlpha;
        _fromAlpha = fromAlpha;
        _animDurationMs = Math.Max(1, durationMs);
        _hideAfterAnim = hidingAfter;
        _animStartTick = Environment.TickCount64;
        _animating = true;
        if (!_animTimer.IsRunning) _animTimer.Start();
        OnAnimTick();
    }

    private void OnAnimTick()
    {
        if (_closed)
        {
            try { _animTimer.Stop(); } catch { }
            return;
        }

        if (!_animating)
        {
            try { _animTimer.Stop(); } catch { }
            return;
        }

        var elapsed = Environment.TickCount64 - _animStartTick;
        var t = HudMotion.Progress(elapsed, _animDurationMs);
        var eased = HudMotion.EaseOutCubic(t);

        _x = HudMotion.LerpInt(_fromX, _toX, eased);
        _y = HudMotion.LerpInt(_fromY, _toY, eased);
        _w = HudMotion.LerpInt(_fromW, _toW, eased);
        _h = HudMotion.LerpInt(_fromH, _toH, eased);
        _alpha = HudMotion.LerpByte(_fromAlpha, _toAlpha, eased);
        ApplyGeometry(_x, _y, _w, _h, _alpha);

        if (t >= 1.0)
        {
            _animating = false;
            _x = _toX;
            _y = _toY;
            _w = _toW;
            _h = _toH;
            _alpha = _toAlpha;
            try { _animTimer.Stop(); } catch { }

            if (_hideAfterAnim)
            {
                _hideAfterAnim = false;
                _visible = false;
                StopWaveTimer();
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (hwnd != IntPtr.Zero)
                {
                    ShowWindowNoActivate(hwnd, SW_HIDE);
                }
            }
        }
    }

    public bool IsClosed => _closed;

    /// <summary>Hides the HUD with a short fade-out, then reuses the window next time.</summary>
    public void HidePill()
    {
        DispatcherQueue.TryEnqueue(HidePillCore);
    }

    private void HidePillCore()
    {
        if (_closed) return;
        if (!_visible) return;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;

        if (_alpha == 0 && !_animating)
        {
            _visible = false;
            StopWaveTimer();
            ShowWindowNoActivate(hwnd, SW_HIDE);
            return;
        }

        _stateToken++;
        var slide = (int)Math.Round(HudMotion.PillSlideDip * 0.7 * DpiScale());
        _fromX = _x;
        _fromY = _y;
        _fromW = _w;
        _fromH = _h;
        var target = (_x, _y: _y - slide, _w, _h);
        BeginAnimation(target, targetAlpha: 0, HudMotion.PillExitMs, hidingAfter: true, fromAlpha: _alpha);
    }

    private void EnqueueState(Action action)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            action();
        });
    }

    public void ShowListening(string? detail = null)
    {
        EnqueueState(() => RenderState(HudState.Listening, detail, interim: false, header: "Listening"));
    }

    public void ShowPartial(string text)
    {
        EnqueueState(() => RenderState(HudState.Listening, text, interim: true, header: "Listening"));
    }

    public void ShowTranscript(string text)
    {
        EnqueueState(() => RenderState(HudState.Listening, text, interim: false, header: "Listening"));
    }

    public void ShowThinking(string? detail = null)
    {
        EnqueueState(() => RenderState(HudState.Thinking, detail, interim: false, header: "Thinking"));
    }

    public void ShowActing(string action)
    {
        EnqueueState(() => RenderState(HudState.Acting, action, interim: false, header: "Acting"));
    }

    public void ShowDone(string? message = null)
    {
        EnqueueState(() => RenderState(HudState.Done, message, interim: false, header: "Done"));
    }

    public void ShowNeedsPermission(string? message = null)
    {
        EnqueueState(() => RenderState(HudState.NeedsPermission, message, interim: false, header: "Confirm"));
    }

    public void ShowError(string message)
    {
        EnqueueState(() => RenderState(HudState.Error, message, interim: false, header: "Error"));
    }

    /// <summary>Shows a reply in the expanded top-center monochrome answer card.</summary>
    public void ShowAnswer(string text, string? title = null)
    {
        EnqueueState(() => RenderState(HudState.Answer, text, interim: false, header: title ?? "Answer"));
    }

    /// <summary>
    /// Displays a capture-excluded teleprompter strip for a spoken script.
    /// </summary>
    public void ShowTeleprompter(string script)
    {
        if (string.IsNullOrWhiteSpace(script)) return;
        EnqueueState(() => RenderState(HudState.Answer, script.Trim(), interim: false, header: "Teleprompter"));
    }

    /// <summary>
    /// Returns true if the current foreground window fills its monitor (game or fullscreen video).
    /// </summary>
    public static bool IsFullscreenForegroundActive()
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == GetDesktopWindow()) return false;
            var cls = new char[64];
            var len = GetClassNameW(fg, cls, cls.Length);
            if (len > 0)
            {
                var name = new string(cls, 0, len);
                if (name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                {
                    return false;
                }
            }
            if (!GetWindowRect(fg, out var rect)) return false;
            var wid = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(fg);
            var area = DisplayArea.GetFromWindowId(wid, DisplayAreaFallback.Primary);
            if (area == null) return false;
            var b = area.OuterBounds;
            return rect.Left <= b.X && rect.Top <= b.Y
                && rect.Right >= b.X + b.Width && rect.Bottom >= b.Y + b.Height;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Legacy header-based status entry point. Emoji prefixes are stripped and mapped to typed states.</summary>
    public void ShowStatus(string header, string message)
    {
        var state = HudPresentation.InferState(header, message);
        EnqueueState(() => RenderState(state, message, interim: false, header: header));
    }

    /// <summary>Legacy text-wave entry point; prefer ShowListening/SetLevel.</summary>
    private bool _orbMode;

    /// <summary>
    /// Optional compact glowing orb mode (Jarvis-style circle instead of wide bar).
    /// </summary>
    public void SetOrbMode(bool enabled)
    {
        _orbMode = enabled;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_orbMode)
            {
                _capsule.CornerRadius = new CornerRadius(999);
                _capsule.MinWidth = 48;
                _capsule.MaxWidth = 48;
                _capsule.Padding = new Thickness(8);
                _bodyScroller.Visibility = Visibility.Collapsed;
            }
            else
            {
                _capsule.CornerRadius = new CornerRadius(22);
                _capsule.MinWidth = HudPresentation.CapsuleMinWidthDip;
                _capsule.MaxWidth = HudPresentation.CapsuleMaxWidthDip;
                _capsule.Padding = _bodyScroller.Visibility == Visibility.Visible
                    ? new Thickness(14, 10, 16, 10)
                    : new Thickness(12, 8, 14, 8);
                _bodyScroller.Visibility = Visibility.Visible;
            }
        });
    }

    public void SetWave(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowListening();
            return;
        }

        if (text.Contains("Transcrib", StringComparison.OrdinalIgnoreCase))
        {
            ShowThinking(text);
        }
        else if (text.Contains("Listening", StringComparison.OrdinalIgnoreCase))
        {
            ShowListening();
        }
        else
        {
            ShowActing(text);
        }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint LWA_ALPHA = 0x00000001;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
}
