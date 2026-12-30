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
    private readonly Grid _topRow;
    private readonly Border _markBadge;
    private readonly MascotFace _face;
    private readonly Border _voiceSheen;
    private readonly Border _activityBar;
    private readonly Border _modeBadge;
    private readonly TextBlock _modeText;
    private readonly TextBlock _stateText;
    private readonly TextBlock _timerText;
    private readonly StackPanel _answerActions;
    private readonly Button _copyBtn;
    private readonly TextBlock _copyBtnText;
    private readonly Button _closeBtn;
    private readonly TextBlock _hintText;
    private readonly Grid _glyphHost;
    private readonly StackPanel _wavePanel;
    private readonly Border[] _waveBars = new Border[11];
    private readonly Border _bodyDivider;
    private readonly ScrollViewer _bodyScroller;
    private readonly TextBlock _questionText;
    private readonly TextBlock _bodyText;
    private readonly StackPanel _chartPanel;
    private readonly DispatcherQueueTimer _waveTimer;
    private EventHandler<object>? _renderHandler;
    private EventHandler<AppTheme>? _themeHandler;
    private HudState _state = HudState.Listening;
    private int _stateToken;
    private double _level;
    private double _smoothedLevel;
    private int _wavePhase;
    private long _listenStartTick;
    private long _nextBlinkTick;
    private long _blinkEndTick;
    private bool _bodyInterim;
    private bool _interactive;
    private string? _lastQuestion;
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
    private bool _enteringAnim;
    private int _currentHeightDip = MinHeightDip;
    private double _capW = 104, _fromCapW = 104, _toCapW = 276;
    private double _capH = 8, _fromCapH = 8, _toCapH = MinHeightDip;
    private bool _hasBodyNow;

    public VoiceOverlayWindow(bool showInitialListening = true)
    {
        Title = Loc.Get("voice.title");

        var root = new Grid
        {
            Background = NotchSurfaceBrush(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        _face = new MascotFace(1.0);
        _markBadge = new Border
        {
            Width = 30,
            Height = 26,
            CornerRadius = new CornerRadius(10),
            Background = NotchBrush(0x00, 0x00, 0x00, 0x00),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _face.Root,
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
            Spacing = 2.2,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        for (var i = 0; i < _waveBars.Length; i++)
        {
            var bar = new Border
            {
                Width = 2.2,
                Height = 3.5,
                CornerRadius = new CornerRadius(1.25),
                Background = WaveBarBrush(i, _waveBars.Length),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _waveBars[i] = bar;
            _wavePanel.Children.Add(bar);
        }

        var activityHost = new Grid
        {
            Width = 48,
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
            Foreground = NotchBrush(0xFF, 0xD4, 0xD4, 0xD8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _modeBadge = new Border
        {
            Background = NotchBrush(0x17, 0xFF, 0xFF, 0xFF),
            BorderBrush = NotchBrush(0x24, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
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

        _timerText = new TextBlock
        {
            Text = "0:00",
            FontFamily = new FontFamily(UiTokens.FontMonoFamily),
            FontSize = 10.5,
            Foreground = NotchBrush(0x99, 0x94, 0xA3, 0xB8),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        _copyBtnText = new TextBlock
        {
            Text = "Copy",
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = 10.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = NotchBrush(0xFF, 0xE2, 0xE8, 0xF0),
        };
        _copyBtn = new Button
        {
            Content = _copyBtnText,
            Background = NotchBrush(0x16, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 3, 10, 3),
            MinHeight = 24,
            MinWidth = 0,
        };
        _copyBtn.Click += (_, _) => CopyBodyToClipboard();

        _closeBtn = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uE711",
                FontSize = 10,
                Foreground = NotchBrush(0xCC, 0xD4, 0xD4, 0xD8),
            },
            Background = NotchBrush(0x16, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(0),
            Width = 24,
            Height = 24,
        };
        _closeBtn.Click += (_, _) => HidePill();

        _answerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Visibility = Visibility.Collapsed,
        };
        _answerActions.Children.Add(_copyBtn);
        _answerActions.Children.Add(_closeBtn);

        var rightHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        rightHost.Children.Add(_timerText);
        rightHost.Children.Add(_hintText);
        rightHost.Children.Add(_answerActions);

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
        _topRow = topRow;
        Grid.SetColumn(_markBadge, 0);
        topRow.Children.Add(_markBadge);
        Grid.SetColumn(activityHost, 1);
        topRow.Children.Add(activityHost);
        Grid.SetColumn(labelRow, 2);
        topRow.Children.Add(labelRow);
        Grid.SetColumn(rightHost, 3);
        topRow.Children.Add(rightHost);

        _questionText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = 11,
            Foreground = NotchBrush(0xCC, 0x94, 0xA3, 0xB8),
            MaxWidth = 488,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 4),
            Visibility = Visibility.Collapsed,
        };

        _bodyText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = UiTokens.FontBody,
            LineHeight = UiTokens.LineBody,
            Foreground = NotchBrush(0xFF, 0xF4, 0xF4, 0xF6),
            MaxWidth = 488,
            HorizontalAlignment = HorizontalAlignment.Left,
            TextAlignment = TextAlignment.Left,
        };

        _chartPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 4,
            Margin = new Thickness(0, 6, 0, 2),
            Visibility = Visibility.Collapsed,
        };

        var bodyStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
        };
        bodyStack.Children.Add(_questionText);
        bodyStack.Children.Add(_bodyText);
        bodyStack.Children.Add(_chartPanel);

        _bodyDivider = new Border
        {
            Height = 1,
            Background = NotchBrush(0x1E, 0xFF, 0xFF, 0xFF),
            Margin = new Thickness(0, 7, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        _bodyScroller = new ScrollViewer
        {
            Content = bodyStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsHitTestVisible = false,
            MaxHeight = 264,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 7, 0, 0),
        };

        _voiceSheen = new Border
        {
            Height = 1.5,
            CornerRadius = new CornerRadius(1),
            Background = NotchBrush(0xFF, 0xFF, 0xFF, 0xFF),
            Opacity = 0.0,
            Margin = new Thickness(24, 0, 24, 3),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _activityBar = new Border
        {
            Width = 56,
            Height = 2,
            CornerRadius = new CornerRadius(1),
            Background = NotchBrush(0xCC, 0xFA, 0xFA, 0xFA),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            RenderTransform = new TranslateTransform(),
            IsHitTestVisible = false,
        };

        var capsuleGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        Grid.SetRow(_voiceSheen, 0);
        capsuleGrid.Children.Add(_voiceSheen);
        Grid.SetRow(topRow, 0);
        capsuleGrid.Children.Add(topRow);
        Grid.SetRow(_activityBar, 0);
        capsuleGrid.Children.Add(_activityBar);
        Grid.SetRow(_bodyDivider, 1);
        capsuleGrid.Children.Add(_bodyDivider);
        Grid.SetRow(_bodyScroller, 2);
        capsuleGrid.Children.Add(_bodyScroller);

        _capsule = new Border
        {
            Background = NotchSurfaceBrush(),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0, 0, 20, 20),
            Padding = new Thickness(14, 5, 14, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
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

        _waveTimer = DispatcherQueue.CreateTimer();
        _waveTimer.Interval = TimeSpan.FromMilliseconds(24);
        _waveTimer.IsRepeating = true;
        _waveTimer.Tick += (_, _) => OnWaveTick();
        _listenStartTick = Environment.TickCount64;
        _nextBlinkTick = Environment.TickCount64 + 2400;

        RenderState(HudState.Listening, null, interim: false, header: "Listening", animate: false);

        // Seed from the resting notch size when visible so Ctrl+Space morphs seamlessly.
        var dock = NotchDockWindow.Current;
        var (seedW, seedH) = (dock != null && dock.IsDockVisible) ? dock.CurrentSizeDip : (104.0, 8.0);
        var start = TargetRect(MinHeightDip + 8);
        var (targetCapW, targetCapH) = TargetCapsuleSize(HudState.Listening, hasBody: false);
        _x = _fromX = start.X;
        _y = _fromY = start.Y;
        _w = _fromW = start.W;
        _h = _fromH = start.H;
        _capW = _fromCapW = seedW;
        _capH = _fromCapH = seedH;
        _toCapW = targetCapW;
        _toCapH = targetCapH;
        _capsule.Width = _capW;
        _capsule.Height = _capH;
        _topRow.Opacity = 0;
        _alpha = 200;
        ApplyGeometry(_x, _y, _w, _h, _alpha);

        // Delegate initial Listening pill to the unified anti-aliased VectorNotchWindow
        NotchDockWindow.Current?.SetSuppressedByVoice(true);
        if (showInitialListening)
        {
            VectorNotchWindow.ShowVoiceState(HudState.Listening, "Listening", null);
        }
        _visible = false;

        Closed += (_, _) =>
        {
            _closed = true;
            VectorNotchWindow.SetSuppressedByAnswer(false);
            VectorNotchWindow.EndVoiceToResting();
            NotchDockWindow.Current?.SetSuppressedByVoice(false);
            if (_themeHandler != null)
            {
                ThemeManager.ThemeChanged -= _themeHandler;
                _themeHandler = null;
            }
            StopRenderLoop();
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
        NotchWindowShape.DisableDwmBorder(hwnd);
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
        if (_state == HudState.Answer && string.Equals(_replyPlacement, "Cursor", StringComparison.OrdinalIgnoreCase))
        {
            if (GetCursorPos(out var pt))
            {
                var cx = Math.Clamp(pt.X + 18, bounds.X + 8, bounds.X + Math.Max(8, bounds.Width - physW - 8));
                var cy = Math.Clamp(pt.Y + 18, bounds.Y + 8, bounds.Y + Math.Max(8, bounds.Height - physH - 8));
                return (cx, cy, physW, physH);
            }
        }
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
        var scale = DpiScale();
        var notchPhysW = Math.Max(1, (int)Math.Ceiling(_capW * scale));
        var notchPhysH = Math.Max(1, (int)Math.Ceiling(_capH * scale));
        var notchX = x + (w - notchPhysW) / 2;
        var radiusDip = _orbMode ? 24 : (_hasBodyNow ? 22 : 20);
        var radiusPx = (int)Math.Round(radiusDip * scale);
        NotchWindowShape.ApplyTopNotchGeometry(hwnd, notchX, y, notchPhysW, notchPhysH, radiusPx);
        SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
    }

    private void RenderState(HudState state, string? body, bool interim, string? header, bool animate = true)
    {
        _state = state;
        var spec = HudPresentation.Spec(state);
        _stateText.Text = HudPresentation.ResolveLabel(state, header);
        var hasBody = !string.IsNullOrWhiteSpace(body);
        _hasBodyNow = hasBody;
        var isAnswer = state == HudState.Answer && hasBody;

        if (state == HudState.Listening && !hasBody)
        {
            _listenStartTick = Environment.TickCount64;
        }
        _timerText.Visibility = state == HudState.Listening && !hasBody ? Visibility.Visible : Visibility.Collapsed;
        _answerActions.Visibility = isAnswer ? Visibility.Visible : Visibility.Collapsed;
        _hintText.Text = spec.Hint;
        _hintText.Visibility = !isAnswer && hasBody && spec.Hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        SetInteractive(isAnswer);
        _bodyScroller.IsHitTestVisible = isAnswer;
        _bodyScroller.VerticalScrollBarVisibility = isAnswer ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        if (isAnswer && !string.IsNullOrWhiteSpace(_lastQuestion))
        {
            _questionText.Text = $"You asked: {_lastQuestion}";
            _questionText.Visibility = Visibility.Visible;
        }
        else
        {
            _questionText.Visibility = Visibility.Collapsed;
        }

        _wavePanel.Visibility = spec.ShowWaveform ? Visibility.Visible : Visibility.Collapsed;
        _glyphHost.Visibility = spec.ShowWaveform ? Visibility.Collapsed : Visibility.Visible;
        if (!spec.ShowWaveform)
        {
            UpdateGlyph();
        }

        _bodyDivider.Visibility = hasBody ? Visibility.Visible : Visibility.Collapsed;
        _bodyScroller.Visibility = hasBody ? Visibility.Visible : Visibility.Collapsed;
        _bodyText.Text = hasBody ? body!.Trim() : string.Empty;
        _bodyInterim = interim;
        _bodyText.Foreground = BodyBrush();
        if (isAnswer) TryRenderChart(_bodyText.Text);
        else _chartPanel.Visibility = Visibility.Collapsed;
        _capsule.BorderBrush = NotchRimBrush(state);
        _capsule.BorderThickness = state is HudState.Error ? new Thickness(1, 0, 1, 1) : new Thickness(0);
        _capsule.CornerRadius = new CornerRadius(0, 0, hasBody ? 22 : 20, hasBody ? 22 : 20);
        if (!_orbMode)
        {
            _capsule.MinWidth = 64;
            _capsule.MaxWidth = HudPresentation.CapsuleMaxWidthDip;
            _capsule.Padding = hasBody
                ? new Thickness(16, 6, 16, 12)
                : new Thickness(14, 5, 14, 7);
        }

        if (state == HudState.Answer)
        {
            _replyPlacement = NotchTaskStore.Load().ReplyPlacement;
        }
        if (NotchWebWindow.Instance is { } notch
            && !string.Equals(header, "Teleprompter", StringComparison.Ordinal)
            && (state != HudState.Answer || !string.Equals(_replyPlacement, "Cursor", StringComparison.OrdinalIgnoreCase)))
        {
            if (_visible)
            {
                _visible = false;
                var hwndHide = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (hwndHide != IntPtr.Zero) ShowWindowNoActivate(hwndHide, SW_HIDE);
            }
            switch (state)
            {
                case HudState.Listening:
                    notch.DispatchRawJson(System.Text.Json.JsonSerializer.Serialize(new { type = "listening", active = true, level = _level }));
                    if (!string.IsNullOrWhiteSpace(body)) notch.PushPhase(body, done: false);
                    break;
                case HudState.Thinking:
                case HudState.Acting:
                    notch.DispatchRawJson(System.Text.Json.JsonSerializer.Serialize(new { type = "listening", active = false }));
                    notch.PushPhase(string.IsNullOrWhiteSpace(body) ? HudPresentation.ResolveLabel(state, header) : body, done: false);
                    break;
                case HudState.Done:
                    notch.DispatchRawJson(System.Text.Json.JsonSerializer.Serialize(new { type = "listening", active = false }));
                    notch.PushPhase(string.IsNullOrWhiteSpace(body) ? "Done" : body, done: true);
                    break;
                case HudState.Error:
                    notch.DispatchRawJson(System.Text.Json.JsonSerializer.Serialize(new { type = "listening", active = false }));
                    notch.DispatchRawJson(System.Text.Json.JsonSerializer.Serialize(new { type = "error", message = body ?? "Something went wrong." }));
                    break;
                case HudState.Answer:
                    notch.DispatchRawJson(System.Text.Json.JsonSerializer.Serialize(new { type = "listening", active = false }));
                    if (!string.IsNullOrWhiteSpace(body)) notch.PushAnswer("VoxClick", body);
                    break;
                default:
                    notch.PushPhase(string.IsNullOrWhiteSpace(body) ? HudPresentation.ResolveLabel(state, header) : body, done: false);
                    break;
            }
            return;
        }
        if (state != HudState.Answer || !string.Equals(_replyPlacement, "Cursor", StringComparison.OrdinalIgnoreCase))
        {
            VectorNotchWindow.SetSuppressedByAnswer(false);
            if (_visible)
            {
                _visible = false;
                var hwndHide = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (hwndHide != IntPtr.Zero) ShowWindowNoActivate(hwndHide, SW_HIDE);
            }
            VectorNotchWindow.ShowVoiceState(state, HudPresentation.ResolveLabel(state, header), body);
            return;
        }
        VectorNotchWindow.SetSuppressedByAnswer(true);
        VectorNotchWindow.EndVoiceToResting();
        UpdateFaceExpression(state);

        if ((state == HudState.Listening || state == HudState.Thinking || state == HudState.Acting) && _visible) StartWaveTimer();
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
            if (state == HudState.Answer)
            {
                _replyPlacement = NotchTaskStore.Load().ReplyPlacement;
            }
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

    private static LinearGradientBrush NotchSurfaceBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new global::Windows.Foundation.Point(0.5, 0),
            EndPoint = new global::Windows.Foundation.Point(0.5, 1),
        };
        brush.GradientStops.Add(new GradientStop { Color = global::Windows.UI.Color.FromArgb(0xFC, 0x05, 0x05, 0x06), Offset = 0.0 });
        brush.GradientStops.Add(new GradientStop { Color = global::Windows.UI.Color.FromArgb(0xFE, 0x00, 0x00, 0x00), Offset = 1.0 });
        return brush;
    }

    private static Brush NotchRimBrush(HudState state) => state switch
    {
        HudState.Error => NotchBrush(0x66, 0xFF, 0x45, 0x3A),
        _ => NotchBrush(0x00, 0x00, 0x00, 0x00),
    };

    private static SolidColorBrush WaveBarBrush(int index, int total)
    {
        var mid = (total - 1) / 2.0;
        var dist = Math.Abs(index - mid) / Math.Max(1.0, mid);
        return dist switch
        {
            <= 0.28 => NotchBrush(0xFF, 0xFF, 0xFF, 0xFF), // pure white center
            <= 0.62 => NotchBrush(0xE8, 0xD4, 0xD4, 0xD8), // soft silver mid
            _ => NotchBrush(0xC8, 0x71, 0x71, 0x7A),       // muted zinc outer
        };
    }

    private SolidColorBrush StateGlyphBrush() => _state switch
    {
        HudState.Thinking => NotchBrush(0xFF, 0xD4, 0xD4, 0xD8),
        HudState.Acting => NotchBrush(0xFF, 0xFA, 0xFA, 0xFA),
        HudState.Done => NotchBrush(0xFF, 0x30, 0xD1, 0x58),
        HudState.NeedsPermission => NotchBrush(0xFF, 0xFF, 0xD6, 0x0A),
        HudState.Error => NotchBrush(0xFF, 0xFF, 0x45, 0x3A),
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
        var showActivity = state is HudState.Thinking or HudState.Acting;
        _activityBar.Visibility = showActivity ? Visibility.Visible : Visibility.Collapsed;
        if (showActivity && _activityBar.RenderTransform is TranslateTransform barTx)
        {
            var travel = Math.Max(40, _capW - 90);
            barTx.X = (0.5 + 0.5 * Math.Sin(_wavePhase * 0.14)) * travel;
            _activityBar.Opacity = 0.45 + 0.45 * Math.Abs(Math.Cos(_wavePhase * 0.14));
        }
        var voiceStyle = App.Current.GetService<AppState>()?.VoiceStyle ?? "";
        _face.Update(state, _wavePhase, _smoothedLevel, blinking, voiceStyle: voiceStyle);
    }

    private SolidColorBrush BodyBrush() =>
        _bodyInterim || _state is HudState.Thinking or HudState.Acting
            ? NotchBrush(0xCC, 0xCB, 0xD5, 0xE1)
            : NotchBrush(0xFF, 0xF8, 0xFA, 0xFC);

    private void ApplyTheme()
    {
        if (_closed) return;
        _capsule.Background = NotchSurfaceBrush();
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
            if (_timerText.Visibility == Visibility.Visible)
            {
                var secs = Math.Max(0, (int)((now - _listenStartTick) / 1000));
                _timerText.Text = $"{secs / 60}:{secs % 60:D2}";
            }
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
            var centerWeight = 1.0 - 0.44 * (Math.Abs(i - mid) / Math.Max(1.0, mid));
            var shape = 0.22 + 0.78 * Math.Abs(Math.Sin(_wavePhase * 0.34 + i * 0.85) * Math.Cos(_wavePhase * 0.20 + 0.5 + i * 0.26));
            var height = Math.Clamp(3.2 + 16.8 * shape * amplitude * centerWeight, 3, 20);
            _waveBars[i].Height = height;
            _waveBars[i].Opacity = 0.52 + 0.48 * ((height - 3.0) / 17.0);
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
            VectorNotchWindow.ShowVoiceState(_state, _stateText.Text, _bodyText.Text, clean);
            if (_visible && !_hideAfterAnim)
            {
                var (w, _) = TargetCapsuleSize(_state, _hasBodyNow);
                _toCapW = w;
                if (!_animating)
                {
                    _capW = w;
                    _capsule.Width = w;
                }
            }
        });
    }

    /// <summary>Feed the live microphone level (0..1) into the HUD waveform.</summary>
    public void SetLevel(double level)
    {
        if (_closed) return;
        VectorNotchWindow.SetLevel(level);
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

    private void SetInteractive(bool interactive)
    {
        if (_interactive == interactive || _closed) return;
        _interactive = interactive;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        const int GWL_EXSTYLE = -20;
        const int WS_EX_TRANSPARENT = 0x00000020;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        var next = interactive ? (ex & ~WS_EX_TRANSPARENT) : (ex | WS_EX_TRANSPARENT);
        SetWindowLong(hwnd, GWL_EXSTYLE, next);
    }

    private async void CopyBodyToClipboard()
    {
        try
        {
            var text = _bodyText.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            var pkg = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            pkg.SetText(text);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
            _copyBtnText.Text = "Copied";
            await Task.Delay(1400);
            if (!_closed) _copyBtnText.Text = "Copy";
        }
        catch { }
    }

    private void TryRenderChart(string text)
    {
        _chartPanel.Children.Clear();
        _chartPanel.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(text)) return;

        var items = new System.Collections.Generic.List<(string Label, double Value)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('-', '*', '•', ' ');
            var idx = line.IndexOf(':');
            if (idx <= 0 || idx >= line.Length - 1) continue;
            var label = line[..idx].Trim();
            var rest = line[(idx + 1)..].Trim().Split(' ')[0].TrimEnd('%');
            if (label.Length is > 0 and <= 24 && double.TryParse(rest, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val) && val >= 0)
            {
                items.Add((label, val));
            }
        }
        if (items.Count < 3 || items.Count > 8) return;

        double max = 0;
        foreach (var it in items) if (it.Value > max) max = it.Value;
        if (max <= 0) return;

        foreach (var (label, val) in items)
        {
            var row = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(88) },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = new GridLength(42) },
                },
            };
            var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = NotchBrush(0xCC, 0xD4, 0xD4, 0xD8), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var bar = new Border { Height = 7, Width = Math.Max(8, (val / max) * 240), CornerRadius = new CornerRadius(3.5), Background = NotchBrush(0xFF, 0x30, 0xD1, 0x58), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var num = new TextBlock { Text = val.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), FontSize = 10.5, FontFamily = new FontFamily(UiTokens.FontMonoFamily), Foreground = NotchBrush(0xAA, 0xA1, 0xA1, 0xAA), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lbl, 0); row.Children.Add(lbl);
            Grid.SetColumn(bar, 1); row.Children.Add(bar);
            Grid.SetColumn(num, 2); row.Children.Add(num);
            _chartPanel.Children.Add(row);
        }
        _chartPanel.Visibility = Visibility.Visible;
    }

    public void SetQuestion(string? question)
    {
        var q = (question ?? string.Empty).Trim();
        if (q.Length > 0) _lastQuestion = q;
    }

    private (double W, double H) TargetCapsuleSize(HudState state, bool hasBody)
    {
        if (_orbMode) return (48, 48);
        var hasMode = _modeBadge.Visibility == Visibility.Visible;
        if (!hasBody)
        {
            return (hasMode ? 326 : 284, MinHeightDip);
        }
        var w = state == HudState.Answer ? 520 : 468;
        var h = HudPresentation.EstimateHeightDip(state, _bodyText.Text);
        if (state == HudState.Answer && _questionText.Visibility == Visibility.Visible)
        {
            h = Math.Min(MaxHeightDip, h + 22);
        }
        return (w, h);
    }

    private void AnimateTo(int heightDip, bool ensureVisible)
    {
        if (_closed) return;
        _currentHeightDip = Math.Clamp(heightDip, MinHeightDip, MaxHeightDip);
        var (targetCapW, targetCapH) = TargetCapsuleSize(_state, _hasBodyNow);
        var winHeightDip = Math.Max(_currentHeightDip, (int)Math.Ceiling(Math.Max(_capH, targetCapH))) + 10;
        var target = TargetRect(winHeightDip);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        if (!_visible && ensureVisible)
        {
            _visible = true;
            _enteringAnim = true;
            _x = _fromX = target.X;
            _y = _fromY = target.Y;
            _w = _fromW = target.W;
            _h = _fromH = target.H;
            _capW = _fromCapW = 104;
            _capH = _fromCapH = 8;
            _capsule.Width = _capW;
            _capsule.Height = _capH;
            _topRow.Opacity = 0;
            _alpha = 200;
            _fromAlpha = 200;
            ApplyGeometry(_x, _y, _w, _h, _alpha);
            NotchDockWindow.Current?.SetSuppressedByVoice(true);
            ShowWindowNoActivate(hwnd, SW_SHOWNOACTIVATE);
            if (_state == HudState.Listening) StartWaveTimer();
            BeginAnimation(target, targetAlpha: 255, HudMotion.PillEnterMs, hidingAfter: false, fromAlpha: 200, targetCapW: targetCapW, targetCapH: targetCapH);
            return;
        }

        if (!_visible)
        {
            return;
        }

        _enteringAnim = false;
        _fromX = _x;
        _fromY = _y;
        _fromW = _w;
        _fromH = _h;
        _fromAlpha = _alpha;
        _fromCapW = _capW;
        _fromCapH = _capH;
        // Keep outer window tall enough immediately so spring overshoot never clips.
        if (target.H > _h)
        {
            _h = _fromH = target.H;
            ApplyGeometry(_x, _y, _w, _h, _alpha);
        }
        BeginAnimation(target, targetAlpha: 255, HudMotion.PillResizeMs, hidingAfter: false, fromAlpha: _alpha, targetCapW: targetCapW, targetCapH: targetCapH);
    }

    private void StartRenderLoop()
    {
        if (_closed || _renderHandler != null) return;
        _renderHandler = (_, _) => OnAnimTick();
        CompositionTarget.Rendering += _renderHandler;
    }

    private void StopRenderLoop()
    {
        if (_renderHandler == null) return;
        try { CompositionTarget.Rendering -= _renderHandler; } catch { }
        _renderHandler = null;
    }

    private void BeginAnimation((int X, int Y, int W, int H) target, byte targetAlpha, int durationMs, bool hidingAfter, byte fromAlpha, double targetCapW, double targetCapH)
    {
        _toX = target.X;
        _toY = target.Y;
        _toW = target.W;
        _toH = target.H;
        _toCapW = targetCapW;
        _toCapH = targetCapH;
        _toAlpha = targetAlpha;
        _fromAlpha = fromAlpha;
        _animDurationMs = Math.Max(1, durationMs);
        _hideAfterAnim = hidingAfter;
        _animStartTick = Environment.TickCount64;
        _animating = true;
        StartRenderLoop();
        OnAnimTick();
    }

    private void OnAnimTick()
    {
        if (_closed || !_animating)
        {
            StopRenderLoop();
            return;
        }

        var elapsed = Environment.TickCount64 - _animStartTick;
        var t = HudMotion.Progress(elapsed, _animDurationMs);
        var eased = _hideAfterAnim ? HudMotion.EaseInCubic(t) : HudMotion.EaseOutNotch(t);

        _x = HudMotion.LerpInt(_fromX, _toX, HudMotion.Clamp01(eased));
        _y = HudMotion.LerpInt(_fromY, _toY, HudMotion.Clamp01(eased));
        _w = HudMotion.LerpInt(_fromW, _toW, HudMotion.Clamp01(eased));
        _h = Math.Max((int)Math.Ceiling(_capH) + 10, _toH);
        _capW = Math.Max(48, _fromCapW + (_toCapW - _fromCapW) * eased);
        _capH = Math.Max(4, _fromCapH + (_toCapH - _fromCapH) * eased);
        _capsule.Width = _capW;
        _capsule.Height = _capH;

        if (_enteringAnim)
        {
            _alpha = HudMotion.LerpByte(_fromAlpha, _toAlpha, HudMotion.Clamp01(t / 0.30));
            _topRow.Opacity = HudMotion.Clamp01((t - 0.18) / 0.55);
            if (_bodyScroller.Visibility == Visibility.Visible)
            {
                _bodyScroller.Opacity = HudMotion.Clamp01((t - 0.30) / 0.55);
            }
        }
        else if (_hideAfterAnim)
        {
            _topRow.Opacity = 1.0 - HudMotion.Clamp01(t / 0.45);
            _bodyScroller.Opacity = 1.0 - HudMotion.Clamp01(t / 0.40);
            var alphaT = HudMotion.Clamp01((t - 0.62) / 0.38);
            _alpha = HudMotion.LerpByte(_fromAlpha, _toAlpha, alphaT);
        }
        else
        {
            _alpha = HudMotion.LerpByte(_fromAlpha, _toAlpha, HudMotion.Clamp01(t));
            _topRow.Opacity = 1.0;
            if (_bodyScroller.Visibility == Visibility.Visible)
            {
                _bodyScroller.Opacity = HudMotion.Clamp01(0.25 + t * 0.75);
            }
        }

        ApplyGeometry(_x, _y, _w, _h, _alpha);

        if (t >= 1.0)
        {
            _animating = false;
            _enteringAnim = false;
            _x = _toX;
            _y = _toY;
            _w = _toW;
            _h = _toH;
            _capW = _toCapW;
            _capH = _toCapH;
            _capsule.Width = _capW;
            _capsule.Height = _capH;
            _topRow.Opacity = _hideAfterAnim ? 0 : 1;
            _bodyScroller.Opacity = _hideAfterAnim ? 0 : 1;
            _alpha = _toAlpha;
            ApplyGeometry(_x, _y, _w, _h, _alpha);
            StopRenderLoop();

            if (_hideAfterAnim)
            {
                _hideAfterAnim = false;
                _visible = false;
                StopWaveTimer();
                NotchDockWindow.Current?.SetSuppressedByVoice(false);
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (hwnd != IntPtr.Zero)
                {
                    ShowWindowNoActivate(hwnd, SW_HIDE);
                }
            }
        }
    }

    public bool IsClosed => _closed;
    public HudState CurrentState => _state;

    /// <summary>Hides the HUD with a short fade-out, then reuses the window next time.</summary>
    public void HidePill()
    {
        DispatcherQueue.TryEnqueue(HidePillCore);
    }

    /// <summary>
    /// Smoothly retracts the notch into the top edge before closing the window.
    /// When <paramref name="onlyIfNotAnswer"/> is true, leaves an active Answer card open.
    /// </summary>
    public void CloseSmoothly(bool onlyIfNotAnswer = false)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            if (onlyIfNotAnswer && _state == HudState.Answer && _visible) return;
            HidePillCore();
            _ = CloseAfterRetractAsync();
        });
    }

    private async Task CloseAfterRetractAsync()
    {
        var token = _stateToken;
        try { await Task.Delay(HudMotion.PillExitMs + 45); } catch { return; }
        if (_closed || token != _stateToken) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || token != _stateToken) return;
            try { Close(); } catch { }
        });
    }

    private void HidePillCore()
    {
        if (_closed) return;
        VectorNotchWindow.SetSuppressedByAnswer(false);
        VectorNotchWindow.EndVoiceToResting();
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
        _lastQuestion = null;
        _enteringAnim = false;
        _fromX = _x;
        _fromY = _y;
        _fromW = _w;
        _fromH = _h;
        _fromCapW = _capW;
        _fromCapH = _capH;
        var target = (_x, _y, _w, _h);
        BeginAnimation(target, targetAlpha: 0, HudMotion.PillExitMs, hidingAfter: true, fromAlpha: _alpha, targetCapW: 96, targetCapH: 6);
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
        if (!string.IsNullOrWhiteSpace(text)) _lastQuestion = text.Trim();
        EnqueueState(() => RenderState(HudState.Listening, text, interim: true, header: "Listening"));
    }

    public void ShowTranscript(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) _lastQuestion = text.Trim();
        EnqueueState(() => RenderState(HudState.Listening, text, interim: false, header: "Listening"));
    }

    public void ShowThinking(string? detail = null)
    {
        EnqueueState(() => RenderState(HudState.Thinking, detail, interim: false, header: "Thinking"));
    }

    public void ShowActing(string action)
    {
        if (!string.IsNullOrWhiteSpace(action)) _lastQuestion ??= action.Trim();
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
    private string _replyPlacement = "Notch";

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
                _capsule.CornerRadius = new CornerRadius(0, 0, _hasBodyNow ? 22 : 20, _hasBodyNow ? 22 : 20);
                _capsule.MinWidth = HudPresentation.CapsuleMinWidthDip;
                _capsule.MaxWidth = HudPresentation.CapsuleMaxWidthDip;
                _capsule.Padding = _hasBodyNow
                    ? new Thickness(16, 6, 16, 12)
                    : new Thickness(14, 5, 14, 7);
                _bodyScroller.Visibility = _hasBodyNow ? Visibility.Visible : Visibility.Collapsed;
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
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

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
