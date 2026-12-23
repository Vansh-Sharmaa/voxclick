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
    private readonly TextBlock _stateText;
    private readonly TextBlock _hintText;
    private readonly Grid _glyphHost;
    private readonly StackPanel _wavePanel;
    private readonly Border[] _waveBars = new Border[7];
    private readonly ScrollViewer _bodyScroller;
    private readonly TextBlock _bodyText;
    private readonly DispatcherQueueTimer _animTimer;
    private readonly DispatcherQueueTimer _waveTimer;
    private EventHandler<AppTheme>? _themeHandler;
    private HudState _state = HudState.Listening;
    private int _stateToken;
    private double _level;
    private int _wavePhase;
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

        _markBadge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = UiKit.Brush("AppAccentBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = AppIcons.Create(AppIconKind.Mark, 13, UiKit.Brush("AppAccentTextBrush")),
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
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        for (var i = 0; i < _waveBars.Length; i++)
        {
            var bar = new Border
            {
                Width = 2.5,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = UiKit.Brush("AppAccentBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _waveBars[i] = bar;
            _wavePanel.Children.Add(bar);
        }

        var activityHost = new Grid
        {
            Width = 34,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
        };
        activityHost.Children.Add(_glyphHost);
        activityHost.Children.Add(_wavePanel);

        _stateText = UiKit.Text(Loc.Get("voice.listening"), UiTextStyle.BodyStrong);
        _stateText.VerticalAlignment = VerticalAlignment.Center;

        _hintText = UiKit.Text(Loc.Get("voice.release"), UiTextStyle.Caption);
        _hintText.FontSize = 11;
        _hintText.Opacity = 0.7;
        _hintText.VerticalAlignment = VerticalAlignment.Center;
        _hintText.HorizontalAlignment = HorizontalAlignment.Right;
        _hintText.Margin = new Thickness(10, 0, 0, 0);

        var topRow = new Grid
        {
            ColumnSpacing = 8,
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
        Grid.SetColumn(_stateText, 2);
        topRow.Children.Add(_stateText);
        Grid.SetColumn(_hintText, 3);
        topRow.Children.Add(_hintText);

        _bodyText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = UiTokens.FontBody,
            LineHeight = UiTokens.LineBody,
            Foreground = UiKit.Brush("AppTextPrimaryBrush"),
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
            Background = UiKit.Brush("AppHudSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(12, 8, 14, 8),
            MinWidth = HudPresentation.CapsuleMinWidthDip,
            MaxWidth = HudPresentation.CapsuleMaxWidthDip,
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
        _waveTimer.Interval = TimeSpan.FromMilliseconds(50);
        _waveTimer.IsRepeating = true;
        _waveTimer.Tick += (_, _) => OnWaveTick();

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
        var work = area?.WorkArea ?? DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
        return (
            work.X + Math.Max(0, (work.Width - physW) / 2),
            work.Y + (int)Math.Round(HudPresentation.TopOffsetDip * scale),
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
        _hintText.Text = spec.Hint;
        _hintText.Visibility = spec.Hint.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        _wavePanel.Visibility = spec.ShowWaveform ? Visibility.Visible : Visibility.Collapsed;
        _glyphHost.Visibility = spec.ShowWaveform ? Visibility.Collapsed : Visibility.Visible;
        if (!spec.ShowWaveform)
        {
            UpdateGlyph();
        }

        var hasBody = !string.IsNullOrWhiteSpace(body);
        _bodyScroller.Visibility = hasBody ? Visibility.Visible : Visibility.Collapsed;
        _bodyText.Text = hasBody ? body!.Trim() : string.Empty;
        _bodyInterim = interim;
        _bodyText.Foreground = BodyBrush();
        _capsule.CornerRadius = new CornerRadius(hasBody ? 18 : 22);
        if (!_orbMode)
        {
            _capsule.Padding = hasBody
                ? new Thickness(14, 10, 16, 10)
                : new Thickness(12, 8, 14, 8);
        }

        if (state == HudState.Listening && _visible) StartWaveTimer();
        else StopWaveTimer();
        if (spec.ShowWaveform)
        {
            _wavePhase = 0;
            UpdateWaveBars();
        }

        var token = ++_stateToken;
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

    private static string IconBrushFor(HudState state) =>
        state is HudState.Thinking or HudState.Acting ? "AppTextSecondaryBrush" : "AppTextPrimaryBrush";

    private void UpdateGlyph()
    {
        _glyphHost.Children.Clear();
        _glyphHost.Children.Add(AppIcons.Create(IconFor(_state), 16, UiKit.Brush(IconBrushFor(_state))));
    }

    private SolidColorBrush BodyBrush() => UiKit.Brush(
        _bodyInterim || _state is HudState.Thinking or HudState.Acting
            ? "AppTextSecondaryBrush"
            : "AppTextPrimaryBrush");

    private void ApplyTheme()
    {
        if (_closed) return;
        _markBadge.Background = UiKit.Brush("AppAccentBrush");
        _markBadge.Child = AppIcons.Create(AppIconKind.Mark, 13, UiKit.Brush("AppAccentTextBrush"));
        _capsule.Background = UiKit.Brush("AppHudSurfaceBrush");
        _capsule.BorderBrush = UiKit.Brush("AppBorderStrongBrush");
        _stateText.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        _hintText.Foreground = UiKit.Brush("AppTextMutedBrush");
        foreach (var bar in _waveBars)
        {
            bar.Background = UiKit.Brush("AppAccentBrush");
        }
        _bodyText.Foreground = BodyBrush();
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
        UpdateWaveBars();
    }

    private void UpdateWaveBars()
    {
        if (_closed) return;
        var drive = Math.Clamp(_level, 0, 1);
        var amplitude = 0.35 + Math.Pow(drive, 0.7) * 0.65;
        var mid = (_waveBars.Length - 1) / 2.0;
        for (var i = 0; i < _waveBars.Length; i++)
        {
            var centerWeight = 1.0 - 0.35 * (Math.Abs(i - mid) / Math.Max(1.0, mid));
            var shape = 0.25 + 0.75 * Math.Abs(Math.Sin(_wavePhase * 0.55 + i * 1.15) * Math.Cos(_wavePhase * 0.33 + 0.9 + i * 0.35));
            var height = 3.5 + 14.5 * shape * amplitude * centerWeight;
            _waveBars[i].Height = Math.Clamp(height, 3, 18);
        }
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
