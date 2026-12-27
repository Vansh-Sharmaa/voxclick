using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Storage.Streams;
using VoxClick.Windows.UI;

namespace VoxClick.Windows;

public enum NotchDockState
{
    Hidden,
    Hello,
    Small,
    MusicPeek,
    Open,
}

/// <summary>
/// Apple Dynamic Island / Alcove-inspired top-edge notch with live album art,
/// 4-bar equalizer, segmented mini-workspace, tasks/focus timer, and outfits.
/// </summary>
public sealed class NotchDockWindow : Window
{
    private const int SmallWidthDip = 168;
    private const int SmallMusicWidthDip = 236;
    private const int SmallHeightDip = 30;
    private const int HelloWidthDip = 196;
    private const int HelloHeightDip = 32;
    private const int PeekWidthDip = 296;
    private const int PeekHeightDip = 46;
    private const int OpenWidthDip = 468;
    private const int OpenHeightDip = 312;

    private readonly AppState? _appState;
    private readonly NotchStateData _data;
    private readonly Border _capsule;
    private readonly CuteNixiFace _face;
    private readonly Border _miniArtBox;
    private readonly Image _miniArtImg;
    private readonly TextBlock _smallStatusText;
    private readonly TextBlock _smallSubText;
    private readonly StackPanel _eqPanel;
    private readonly Border[] _eqBars = new Border[4];
    private readonly TextBlock _timerChipText;
    private readonly Border _timerChip;

    private readonly Grid _openPanel;
    private readonly Button[] _tabButtons = new Button[4];
    private readonly Grid[] _tabPages = new Grid[4];

    // Music tab controls
    private readonly Border _albumArtBox;
    private readonly Image _albumArtImg;
    private readonly FontIcon _albumPlaceholder;
    private readonly TextBlock _trackTitle;
    private readonly TextBlock _trackArtist;
    private readonly FontIcon _playPauseIcon;
    private readonly Button[] _modeChips = new Button[3];
    private readonly TextBox _quickAskBox;

    // Tasks & Timer tab controls
    private readonly TextBox _taskInput;
    private readonly StackPanel _taskListPanel;
    private readonly TextBlock _focusTimerDisplay;
    private readonly Button _focusStartBtn;
    private readonly Button _streakBtn;

    // Style tab controls
    private readonly TextBlock _opacityLabel;
    private readonly TextBlock _outfitLabel;

    private EventHandler<object>? _renderHandler;
    private readonly EventHandler<object> _vsyncHandler;
    private readonly DispatcherQueueTimer _pollTimer;

    private NotchDockState _state = NotchDockState.Hello;
    private bool _suppressedByVoice;
    private bool _fullscreenHidden;
    private int _fsConsecutive;
    private bool _closed;
    private bool _focusable;

    // Animation state
    private double _capW = 104, _fromCapW = 104, _toCapW = HelloWidthDip;
    private double _capH = 8, _fromCapH = 8, _toCapH = HelloHeightDip;
    private long _animStartTick;
    private int _animDurationMs = 340;
    private bool _animating;
    private int _phase;
    private long _nextBlinkTick;
    private long _blinkEndTick;
    private long _heartUntilTick;
    private bool _musicPlaying;
    private bool _refreshingNowPlaying;
    private string _lastTrackKey = "";
    private string _cachedArtKey = "";
    private BitmapImage? _cachedArtBitmap;
    private string _cachedLyricsKey = "";
    private string? _cachedLyrics;
    private bool _cachedLyricsRetriedWithDur;
    private int _peekToken;

    // Focus timer state
    private static bool _morningBriefShown;
    private readonly SystemMonitorService _systemMonitor = new();
    private int _focusRemainingSec;
    private bool _focusRunning;
    private long _lastTimerTick;

    // Drag state
    private bool _dragging;
    private double _dragStartX;
    private int _dragStartOffset;

    public static NotchDockWindow? Current { get; private set; }

    public (double W, double H) CurrentSizeDip => (_capW, _capH);
    public bool IsDockVisible => !_closed && !_suppressedByVoice && !_fullscreenHidden && _state != NotchDockState.Hidden;

    public NotchDockWindow(AppState? appState = null)
    {
        Current = this;
        _appState = appState;
        _data = NotchTaskStore.Load();
        Title = "VoxClick Notch";

        var root = new Grid
        {
            Background = NotchSurfaceBrush(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        // Cute mascot face
        _face = new CuteNixiFace(0.88);

        // Mini album art for collapsed/peek notch
        _miniArtImg = new Image { Stretch = Stretch.UniformToFill };
        _miniArtBox = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = Brush(0xFF, 0x20, 0x20, 0x26),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _miniArtImg,
        };

        var leftSlot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        leftSlot.Children.Add(_face.Root);
        leftSlot.Children.Add(_miniArtBox);

        _smallStatusText = new TextBlock
        {
            Text = "Hello!",
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush(0xFF, 0xFA, 0xFA, 0xFA),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _smallSubText = new TextBlock
        {
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = 10.5,
            Foreground = Brush(0xAA, 0xA1, 0xA1, 0xAA),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed,
        };
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
        titleStack.Children.Add(_smallStatusText);
        titleStack.Children.Add(_smallSubText);

        // 4-bar equalizer
        _eqPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        for (var i = 0; i < _eqBars.Length; i++)
        {
            var bar = new Border
            {
                Width = 2.2,
                Height = 5,
                CornerRadius = new CornerRadius(1.1),
                Background = Brush(0xFF, 0x30, 0xD1, 0x58),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _eqBars[i] = bar;
            _eqPanel.Children.Add(bar);
        }

        _timerChipText = new TextBlock { FontFamily = new FontFamily(UiTokens.FontMonoFamily), FontSize = 10, Foreground = Brush(0xFF, 0xFA, 0xFA, 0xFA) };
        _timerChip = new Border
        {
            Background = Brush(0x20, 0xFF, 0xFF, 0xFF),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, 1, 5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _timerChipText,
        };

        var rightHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        rightHeader.Children.Add(_timerChip);
        rightHeader.Children.Add(_eqPanel);

        var headerRow = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(leftSlot, 0);
        headerRow.Children.Add(leftSlot);
        Grid.SetColumn(titleStack, 1);
        headerRow.Children.Add(titleStack);
        Grid.SetColumn(rightHeader, 2);
        headerRow.Children.Add(rightHeader);

        // Apple Segmented Pill Switcher
        var segTrack = new Border
        {
            Background = Brush(0x12, 0xFF, 0xFF, 0xFF),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3),
        };
        var tabBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        string[] tabNames = { "Now", "Tasks", "Apps", "Look" };
        for (var i = 0; i < tabNames.Length; i++)
        {
            var idx = i;
            var btn = new Button
            {
                Content = new TextBlock { Text = tabNames[i], FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 4, 12, 4),
                MinHeight = 24,
                BorderThickness = new Thickness(0),
            };
            btn.Click += (_, _) => SelectTab(idx);
            _tabButtons[i] = btn;
            tabBar.Children.Add(btn);
        }
        segTrack.Child = tabBar;

        var collapseBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE70E", FontSize = 11, Foreground = Brush(0xCC, 0xD4, 0xD4, 0xD8) },
            Background = Brush(0x14, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        collapseBtn.Click += (_, _) => SetState(NotchDockState.Small);

        var tabHeader = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Margin = new Thickness(0, 8, 0, 10),
        };
        Grid.SetColumn(segTrack, 0);
        tabHeader.Children.Add(segTrack);
        Grid.SetColumn(collapseBtn, 2);
        tabHeader.Children.Add(collapseBtn);

        var tabContentHost = new Grid();

        // Tab 0: Apple Now Playing Card + Quick Mode & Ask
        _albumPlaceholder = new FontIcon { Glyph = "\uE8D6", FontSize = 20, Foreground = Brush(0x99, 0xD4, 0xD4, 0xD8) };
        _albumArtImg = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        var artGrid = new Grid();
        artGrid.Children.Add(_albumPlaceholder);
        artGrid.Children.Add(_albumArtImg);
        _albumArtBox = new Border
        {
            Width = 54,
            Height = 54,
            CornerRadius = new CornerRadius(12),
            Background = Brush(0xFF, 0x1C, 0x1C, 0x22),
            Child = artGrid,
        };

        _trackTitle = new TextBlock
        {
            Text = "Nothing Playing",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush(0xFF, 0xFA, 0xFA, 0xFA),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _trackArtist = new TextBlock
        {
            Text = "Play music in Spotify, YouTube, or Apple Music",
            FontSize = 12,
            Foreground = Brush(0xAA, 0xA1, 0xA1, 0xAA),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var trackInfo = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        trackInfo.Children.Add(_trackTitle);
        trackInfo.Children.Add(_trackArtist);

        var prevBtn = IconCircleButton("\uE892", 30, 12, Brush(0x16, 0xFF, 0xFF, 0xFF), Brush(0xFF, 0xFA, 0xFA, 0xFA),
            () => _ = ControlMediaAsync(NowPlayingService.PreviousTrackAsync));
        _playPauseIcon = new FontIcon { Glyph = "\uE768", FontSize = 14, Foreground = Brush(0xFF, 0x09, 0x09, 0x0B) };
        var playPauseBtn = new Button
        {
            Content = _playPauseIcon,
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = Brush(0xFF, 0xFA, 0xFA, 0xFA),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };
        playPauseBtn.Click += (_, _) => _ = ControlMediaAsync(NowPlayingService.TogglePlayPauseAsync);
        var nextBtn = IconCircleButton("\uE893", 30, 12, Brush(0x16, 0xFF, 0xFF, 0xFF), Brush(0xFF, 0xFA, 0xFA, 0xFA),
            () => _ = ControlMediaAsync(NowPlayingService.NextTrackAsync));

        var mediaControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        mediaControls.Children.Add(prevBtn);
        mediaControls.Children.Add(playPauseBtn);
        mediaControls.Children.Add(nextBtn);

        var mediaCard = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Background = Brush(0x0E, 0xFF, 0xFF, 0xFF),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 10, 12, 10),
        };
        Grid.SetColumn(_albumArtBox, 0);
        mediaCard.Children.Add(_albumArtBox);
        Grid.SetColumn(trackInfo, 1);
        mediaCard.Children.Add(trackInfo);
        Grid.SetColumn(mediaControls, 2);
        mediaCard.Children.Add(mediaControls);

        var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        string[] modes = { "Command", "Dictate", "Write" };
        for (var i = 0; i < modes.Length; i++)
        {
            var m = modes[i];
            var mb = new Button
            {
                Content = new TextBlock { Text = m, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 4, 11, 4),
                BorderThickness = new Thickness(0),
            };
            mb.Click += (_, _) => SelectCoreMode(m);
            _modeChips[i] = mb;
            modeRow.Children.Add(mb);
        }
        var teleBtn = PillButton("Teleprompter", LaunchTeleprompterFromClipboard);
        teleBtn.Margin = new Thickness(6, 0, 0, 0);
        modeRow.Children.Add(teleBtn);
        var areaBtn = PillButton("Ask Area", LaunchAreaSnip);
        modeRow.Children.Add(areaBtn);

        _quickAskBox = new TextBox
        {
            PlaceholderText = "Ask VoxClick anything…",
            FontSize = 12,
            Background = Brush(0x10, 0xFF, 0xFF, 0xFF),
            Foreground = Brush(0xFF, 0xFA, 0xFA, 0xFA),
            BorderBrush = Brush(0x1C, 0xFF, 0xFF, 0xFF),
            CornerRadius = new CornerRadius(10),
            MinHeight = 32,
        };
        _quickAskBox.GotFocus += (_, _) => SetFocusable(true);
        _quickAskBox.LostFocus += (_, _) => SetFocusable(false);
        _quickAskBox.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter) { SubmitQuickAsk(); e.Handled = true; }
        };
        var askBtn = PillButton("Ask", SubmitQuickAsk);
        var askGrid = new Grid
        {
            ColumnSpacing = 6,
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            Margin = new Thickness(0, 8, 0, 0),
        };
        Grid.SetColumn(_quickAskBox, 0);
        askGrid.Children.Add(_quickAskBox);
        Grid.SetColumn(askBtn, 1);
        askGrid.Children.Add(askBtn);

        var tab0 = new StackPanel { Spacing = 4 };
        tab0.Children.Add(mediaCard);
        tab0.Children.Add(modeRow);
        tab0.Children.Add(askGrid);
        _tabPages[0] = new Grid { Children = { tab0 } };

        // Tab 1: Tasks & Focus Timer
        _focusTimerDisplay = new TextBlock
        {
            Text = "25:00",
            FontFamily = new FontFamily(UiTokens.FontMonoFamily),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush(0xFF, 0xFA, 0xFA, 0xFA),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _focusStartBtn = PillButton("Start 25m", ToggleFocusTimer);
        var focusResetBtn = PillButton("Reset", ResetFocusTimer);
        _streakBtn = PillButton($"Check-In ({_data.StreakCount}d)", DoDailyCheckIn);
        var focusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Background = Brush(0x0E, 0xFF, 0xFF, 0xFF),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 7, 10, 7),
        };
        focusRow.Children.Add(_focusTimerDisplay);
        focusRow.Children.Add(_focusStartBtn);
        focusRow.Children.Add(focusResetBtn);
        focusRow.Children.Add(_streakBtn);

        _taskInput = new TextBox
        {
            PlaceholderText = "Add quick task or reminder…",
            FontSize = 12,
            Background = Brush(0x10, 0xFF, 0xFF, 0xFF),
            Foreground = Brush(0xFF, 0xFA, 0xFA, 0xFA),
            BorderBrush = Brush(0x1C, 0xFF, 0xFF, 0xFF),
            CornerRadius = new CornerRadius(10),
            MinHeight = 30,
        };
        _taskInput.GotFocus += (_, _) => SetFocusable(true);
        _taskInput.LostFocus += (_, _) => SetFocusable(false);
        _taskInput.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter) { AddTaskFromInput(); e.Handled = true; }
        };
        var addTaskBtn = PillButton("Add", AddTaskFromInput);
        var inputGrid = new Grid
        {
            ColumnSpacing = 6,
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            Margin = new Thickness(0, 6, 0, 4),
        };
        Grid.SetColumn(_taskInput, 0);
        inputGrid.Children.Add(_taskInput);
        Grid.SetColumn(addTaskBtn, 1);
        inputGrid.Children.Add(addTaskBtn);

        _taskListPanel = new StackPanel { Spacing = 4 };
        var taskScroller = new ScrollViewer { Content = _taskListPanel, MaxHeight = 104, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var tab1 = new StackPanel { Spacing = 4 };
        tab1.Children.Add(focusRow);
        tab1.Children.Add(inputGrid);
        tab1.Children.Add(taskScroller);
        _tabPages[1] = new Grid { Children = { tab1 }, Visibility = Visibility.Collapsed };

        // Tab 2: Quick App Launcher
        var appsWrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 8) };
        appsWrap.Children.Add(PillButton("Browser", () => LaunchShell("https://www.google.com")));
        appsWrap.Children.Add(PillButton("Terminal", () => LaunchShell("wt.exe")));
        appsWrap.Children.Add(PillButton("Explorer", () => LaunchShell("explorer.exe")));
        appsWrap.Children.Add(PillButton("Notepad", () => LaunchShell("notepad.exe")));
        appsWrap.Children.Add(PillButton("Settings", () => LaunchShell("ms-settings:")));
        var tab2 = new StackPanel { Spacing = 6 };
        tab2.Children.Add(new TextBlock { Text = "Quick Launcher", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush(0xE4, 0xE4, 0xE7, 0xEB) });
        tab2.Children.Add(appsWrap);
        tab2.Children.Add(new TextBlock
        {
            Text = "Hold Ctrl+Space anywhere for voice commands, Q&A, or Guide mode.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush(0x99, 0xA1, 0xA1, 0xAA),
        });
        _tabPages[2] = new Grid { Children = { tab2 }, Visibility = Visibility.Collapsed };

        // Tab 3: Look & Outfits
        _opacityLabel = new TextBlock { Text = $"Notch Opacity: {_data.OpacityPercent}%", FontSize = 12, Foreground = Brush(0xFF, 0xE4, 0xE4, 0xE7) };
        var opacitySlider = new Slider { Minimum = 30, Maximum = 100, Value = _data.OpacityPercent, Width = 220 };
        opacitySlider.ValueChanged += (_, e) =>
        {
            _data.OpacityPercent = Math.Clamp((int)Math.Round(e.NewValue), 30, 100);
            _opacityLabel.Text = $"Notch Opacity: {_data.OpacityPercent}%";
            ApplyCurrentAlpha();
            VectorNotchWindow.SetOpacityPercent(_data.OpacityPercent);
            NotchTaskStore.Save(_data);
        };
        _outfitLabel = new TextBlock { Text = $"Outfit: {_data.Outfit}", FontSize = 11.5, Foreground = Brush(0xCC, 0xD4, 0xD4, 0xD8), Margin = new Thickness(0, 6, 0, 0) };
        var outfitRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var outfit in new[] { "None", "Headphones", "Shades", "Glasses", "Bow" })
        {
            var o = outfit;
            outfitRow.Children.Add(PillButton(o, () =>
            {
                _data.Outfit = o;
                _outfitLabel.Text = $"Outfit: {o}";
                VectorNotchWindow.SetOutfit(o);
                NotchTaskStore.Save(_data);
            }));
        }
        var reactRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        reactRow.Children.Add(PillButton("Heart Eyes", TriggerHeartEyes));
        Button? replyBtn = null;
        replyBtn = PillButton($"Reply: {_data.ReplyPlacement}", () =>
        {
            _data.ReplyPlacement = _data.ReplyPlacement == "Cursor" ? "Notch" : "Cursor";
            NotchTaskStore.Save(_data);
            if (replyBtn?.Content is TextBlock tb) tb.Text = $"Reply: {_data.ReplyPlacement}";
        });
        reactRow.Children.Add(replyBtn);
        reactRow.Children.Add(PillButton("Center Notch", () => { _data.HorizontalOffsetDip = 0; NotchTaskStore.Save(_data); UpdateWindowPlacement(); }));
        var tab3 = new StackPanel { Spacing = 5 };
        tab3.Children.Add(_opacityLabel);
        tab3.Children.Add(opacitySlider);
        tab3.Children.Add(_outfitLabel);
        tab3.Children.Add(outfitRow);
        tab3.Children.Add(reactRow);
        _tabPages[3] = new Grid { Children = { tab3 }, Visibility = Visibility.Collapsed };

        foreach (var page in _tabPages) tabContentHost.Children.Add(page);

        _openPanel = new Grid
        {
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } },
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(tabHeader, 0);
        _openPanel.Children.Add(tabHeader);
        Grid.SetRow(tabContentHost, 1);
        _openPanel.Children.Add(tabContentHost);

        var outerStack = new Grid
        {
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } },
        };
        Grid.SetRow(headerRow, 0);
        outerStack.Children.Add(headerRow);
        Grid.SetRow(_openPanel, 1);
        outerStack.Children.Add(_openPanel);

        _capsule = new Border
        {
            Background = NotchSurfaceBrush(),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0, 0, 16, 16),
            Padding = new Thickness(14, 5, 14, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = outerStack,
        };
        _capsule.PointerPressed += OnCapsulePointerPressed;
        _capsule.PointerMoved += OnCapsulePointerMoved;
        _capsule.PointerReleased += OnCapsulePointerReleased;
        _capsule.PointerCanceled += (_, _) => _dragging = false;
        _capsule.PointerCaptureLost += (_, _) => _dragging = false;
        headerRow.Background = Brush(0x01, 0x00, 0x00, 0x00);
        headerRow.PointerPressed += OnHeaderPointerPressed;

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

        ApplyWindowStyles();
        CaptureExclusion.Apply(WinRT.Interop.WindowNative.GetWindowHandle(this));

        _pollTimer = DispatcherQueue.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromMilliseconds(160);
        _pollTimer.IsRepeating = true;
        _pollTimer.Tick += (_, _) => OnPollTick();

        _nextBlinkTick = Environment.TickCount64 + 2200;
        RefreshModeChips();
        RefreshTaskList();
        SelectTab(0);

        _state = NotchDockState.Small;
        UpdateWindowPlacement();
        VectorNotchWindow.Initialize(() => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed && _appState != null)
            {
                (Application.Current as App)?.GetOrCreateWindow("commandBox", () => new CommandBoxWindow(_appState));
            }
        }), LaunchAreaSnip);

        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (!_morningBriefShown && !string.Equals(_data.LastCheckInDate, today, StringComparison.Ordinal))
        {
            _morningBriefShown = true;
            var activeCount = _data.Tasks.FindAll(t => !t.Done).Count;
            var taskLabel = activeCount == 1 ? "1 active task" : $"{activeCount} active tasks";
            VectorNotchWindow.ShowSystemPopup("brief", $"Good morning · {taskLabel}");
        }
        _vsyncHandler = (_, _) =>
        {
            if (!_closed) VectorNotchWindow.TickFromVSync();
        };
        CompositionTarget.Rendering += _vsyncHandler;
        _pollTimer.Start();

        Closed += (_, _) =>
        {
            _closed = true;
            if (Current == this) Current = null;
            StopRenderLoop();
            try { CompositionTarget.Rendering -= _vsyncHandler; } catch { }
            try { _pollTimer.Stop(); } catch { }
            VectorNotchWindow.Shutdown();
        };
    }

    public void SetSuppressedByVoice(bool suppressed)
    {
        if (_closed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            _suppressedByVoice = suppressed;
            SyncVisibility();
        });
    }

    public void TriggerHeartEyes()
    {
        _heartUntilTick = Environment.TickCount64 + 2400;
        if (_state == NotchDockState.Small) _smallStatusText.Text = "♥";
        VectorNotchWindow.TriggerHeartEyes();
    }

    private void SetState(NotchDockState next)
    {
        if (_closed) return;
        _state = next;
        var isOpen = next == NotchDockState.Open;
        var isPeek = next == NotchDockState.MusicPeek;
        _openPanel.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        _smallSubText.Visibility = isPeek ? Visibility.Visible : Visibility.Collapsed;
        _capsule.CornerRadius = new CornerRadius(0, 0, isOpen ? 22 : (isPeek ? 18 : 16), isOpen ? 22 : (isPeek ? 18 : 16));
        _capsule.Padding = isOpen ? new Thickness(16, 10, 16, 14) : (isPeek ? new Thickness(14, 6, 14, 8) : new Thickness(12, 4, 12, 6));

        if (!isOpen) SetFocusable(false);

        switch (next)
        {
            case NotchDockState.Hidden:
                SyncVisibility();
                break;
            case NotchDockState.Hello:
                _smallStatusText.Text = "Hello!";
                BeginMorph(HelloWidthDip, HelloHeightDip, 320);
                break;
            case NotchDockState.Small:
                UpdateSmallLabel();
                BeginMorph(_musicPlaying ? SmallMusicWidthDip : SmallWidthDip, SmallHeightDip, 280);
                break;
            case NotchDockState.MusicPeek:
                BeginMorph(PeekWidthDip, PeekHeightDip, 320);
                break;
            case NotchDockState.Open:
                _smallStatusText.Text = "VoxClick";
                BeginMorph(OpenWidthDip, OpenHeightDip, 340);
                _ = RefreshNowPlayingAsync();
                break;
        }
        SyncVisibility();
    }

    private void SyncVisibility()
    {
        if (_closed) return;
        VectorNotchWindow.SetFullscreenHidden(_fullscreenHidden);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        // VectorNotchWindow is the single unified top-edge Dynamic Island; keep this WinUI host window hidden.
        ShowWindowNoActivate(hwnd, SW_HIDE);
    }

    private void OnHeaderPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_capsule);
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (!GetCursorPos(out var cp)) return;
        _dragging = true;
        _dragStartX = cp.x;
        _dragStartOffset = _data.HorizontalOffsetDip;
        _capsule.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnCapsulePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_state == NotchDockState.Open) return;
        var pt = e.GetCurrentPoint(_capsule);
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (!GetCursorPos(out var cp)) return;
        _dragging = true;
        _dragStartX = cp.x;
        _dragStartOffset = _data.HorizontalOffsetDip;
        _capsule.CapturePointer(e.Pointer);
    }

    private void OnCapsulePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        if (!GetCursorPos(out var cp)) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) / 96.0 : 1.0;
        if (scale <= 0) scale = 1.0;
        var dx = (cp.x - _dragStartX) / scale;
        if (Math.Abs(dx) > 6)
        {
            _data.HorizontalOffsetDip = Math.Clamp(_dragStartOffset + (int)Math.Round(dx), -500, 500);
            UpdateWindowPlacement();
        }
    }

    private void OnCapsulePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        try { _capsule.ReleasePointerCapture(e.Pointer); } catch { }
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) / 96.0 : 1.0;
        if (scale <= 0) scale = 1.0;
        var dx = GetCursorPos(out var cp) ? (cp.x - _dragStartX) / scale : 0;
        if (Math.Abs(dx) <= 6)
        {
            SetState(_state == NotchDockState.Open ? NotchDockState.Small : NotchDockState.Open);
        }
        else
        {
            NotchTaskStore.Save(_data);
        }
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

    private void BeginMorph(double targetW, double targetH, int durationMs)
    {
        _fromCapW = _capW;
        _fromCapH = _capH;
        _toCapW = targetW;
        _toCapH = targetH;
        _animDurationMs = durationMs;
        _animStartTick = Environment.TickCount64;
        _animating = true;
        StartRenderLoop();
    }

    private void OnAnimTick()
    {
        if (_closed || !_animating) { StopRenderLoop(); return; }
        var t = HudMotion.Progress(Environment.TickCount64 - _animStartTick, _animDurationMs);
        var eased = HudMotion.EaseOutNotch(t);
        _capW = Math.Max(64, _fromCapW + (_toCapW - _fromCapW) * eased);
        _capH = Math.Max(18, _fromCapH + (_toCapH - _fromCapH) * eased);
        UpdateWindowPlacement();
        if (t >= 1.0)
        {
            _animating = false;
            _capW = _toCapW;
            _capH = _toCapH;
            UpdateWindowPlacement();
            StopRenderLoop();
        }
    }

    private void OnPollTick()
    {
        if (_closed) return;
        _phase++;
        var now = Environment.TickCount64;

        if (_phase % 6 == 0)
        {
            var fs = VoiceOverlayWindow.IsFullscreenForegroundActive();
            if (fs)
            {
                _fsConsecutive++;
                if (_fsConsecutive >= 3 && !_fullscreenHidden)
                {
                    _fullscreenHidden = true;
                    SyncVisibility();
                }
            }
            else
            {
                _fsConsecutive = 0;
                if (_fullscreenHidden)
                {
                    _fullscreenHidden = false;
                    SyncVisibility();
                }
            }
        }
        if (_phase % 12 == 0 && !_suppressedByVoice && !_fullscreenHidden && _state != NotchDockState.Hidden)
        {
            _ = RefreshNowPlayingAsync();
        }
        if (_focusRunning && now - _lastTimerTick >= 1000)
        {
            _lastTimerTick = now;
            if (_focusRemainingSec > 0)
            {
                _focusRemainingSec--;
                UpdateFocusTimerText();
                if (_focusRemainingSec == 0)
                {
                    _focusRunning = false;
                    _focusStartBtn.Content = new TextBlock { Text = "Start 25m", FontSize = 11.5 };
                    TriggerHeartEyes();
                }
            }
        }
        if (_musicPlaying && _eqPanel.Visibility == Visibility.Visible)
        {
            for (var i = 0; i < _eqBars.Length; i++)
            {
                var h = 4.0 + 9.0 * Math.Abs(Math.Sin(_phase * 0.42 + i * 1.1));
                _eqBars[i].Height = h;
                _eqBars[i].Opacity = 0.6 + 0.4 * ((h - 4.0) / 9.0);
            }
        }
        if (now >= _nextBlinkTick) { _blinkEndTick = now + 130; _nextBlinkTick = now + 3400; }
        UpdateFace(now < _blinkEndTick, now < _heartUntilTick);

        var sysPopup = _systemMonitor.PollOnce();
        if (sysPopup.HasValue)
        {
            VectorNotchWindow.ShowSystemPopup(sysPopup.Value.Kind, sysPopup.Value.Title, sysPopup.Value.Level01);
        }

        var agentNotice = CliNoticeStore.ConsumePendingPopup();
        if (agentNotice != null)
        {
            VectorNotchWindow.ShowSystemPopup("agent", $"{agentNotice.Source}: {agentNotice.Title}", null, 2800);
        }
    }

    private void UpdateFace(bool blinking, bool heart)
    {
        _face.Update(HudState.Answer, _phase, 0, blinking, heart, _musicPlaying, _data.Outfit);
    }

    private async Task RefreshNowPlayingAsync()
    {
        if (_closed || _refreshingNowPlaying) return;
        _refreshingNowPlaying = true;
        try
        {
            var info = await NowPlayingService.GetCurrentAsync(fetchLyrics: false);
            if (_closed) return;
            var key = info == null ? "" : $"{info.Title}|{info.Artist}";
            if (info != null && key.Length > 0 && (key != _cachedLyricsKey || (_cachedLyrics == null && info.DurationSeconds > 1 && !_cachedLyricsRetriedWithDur)))
            {
                _cachedLyricsKey = key;
                _cachedLyricsRetriedWithDur = info.DurationSeconds > 1;
                _cachedLyrics = await LyricsService.GetSyncedLrcAsync(info.Title, info.Artist, info.Album, info.DurationSeconds);
            }
            else if (key.Length == 0)
            {
                _cachedLyricsKey = "";
                _cachedLyrics = null;
                _cachedLyricsRetriedWithDur = false;
            }
            BitmapImage? art = null;
            if (key.Length > 0 && key == _cachedArtKey)
            {
                art = _cachedArtBitmap;
            }
            else if (info?.ThumbnailBytes is { Length: > 0 } bytes)
            {
                art = await DecodeBitmapOnUiAsync(bytes);
                _cachedArtKey = key;
                _cachedArtBitmap = art;
            }
            else
            {
                _cachedArtKey = key;
                _cachedArtBitmap = null;
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed) return;
                _musicPlaying = info?.IsPlaying ?? false;
                _eqPanel.Visibility = _musicPlaying ? Visibility.Visible : Visibility.Collapsed;
                VectorNotchWindow.SetMusicState(
                    _musicPlaying,
                    info?.Title ?? "",
                    info?.Artist,
                    info?.ThumbnailBytes,
                    _cachedLyrics,
                    info?.PositionSeconds ?? 0,
                    info?.DurationSeconds ?? 0,
                    info?.TimelineUpdatedAt);

                if (art != null)
                {
                    if (!ReferenceEquals(_albumArtImg.Source, art)) _albumArtImg.Source = art;
                    _albumArtImg.Visibility = Visibility.Visible;
                    _albumPlaceholder.Visibility = Visibility.Collapsed;
                    if (!ReferenceEquals(_miniArtImg.Source, art)) _miniArtImg.Source = art;
                    _miniArtBox.Visibility = _musicPlaying ? Visibility.Visible : Visibility.Collapsed;
                    _face.Root.Visibility = _musicPlaying && _state is NotchDockState.Small or NotchDockState.MusicPeek ? Visibility.Collapsed : Visibility.Visible;
                }
                else
                {
                    _albumArtImg.Visibility = Visibility.Collapsed;
                    _albumPlaceholder.Visibility = Visibility.Visible;
                    _miniArtBox.Visibility = Visibility.Collapsed;
                    _face.Root.Visibility = Visibility.Visible;
                }

                if (info == null)
                {
                    _trackTitle.Text = "Nothing Playing";
                    _trackArtist.Text = "Play music in Spotify, YouTube, or Apple Music";
                    _playPauseIcon.Glyph = "\uE768";
                }
                else
                {
                    _trackTitle.Text = info.Title;
                    _trackArtist.Text = string.IsNullOrWhiteSpace(info.Artist) ? "Playing" : info.Artist;
                    _playPauseIcon.Glyph = info.IsPlaying ? "\uE769" : "\uE768";
                    if (key != _lastTrackKey && info.IsPlaying && _state == NotchDockState.Small)
                    {
                        _lastTrackKey = key;
                        _smallStatusText.Text = info.Title;
                        _smallSubText.Text = _trackArtist.Text;
                        if (_state == NotchDockState.Open) TriggerMusicPeek();
                        return;
                    }
                    _lastTrackKey = key;
                }
                if (_state == NotchDockState.Small) UpdateSmallLabel();
            });
        }
        finally
        {
            _refreshingNowPlaying = false;
        }
    }

    private void TriggerMusicPeek()
    {
        var token = ++_peekToken;
        SetState(NotchDockState.MusicPeek);
        _ = Task.Run(async () =>
        {
            await Task.Delay(2600);
            if (_closed) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed || token != _peekToken || _state != NotchDockState.MusicPeek) return;
                SetState(NotchDockState.Small);
            });
        });
    }

    private Task<BitmapImage?> DecodeBitmapOnUiAsync(byte[] bytes)
    {
        var tcs = new TaskCompletionSource<BitmapImage?>();
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var ras = new InMemoryRandomAccessStream();
                await ras.WriteAsync(bytes.AsBuffer());
                ras.Seek(0);
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(ras);
                tcs.TrySetResult(bmp);
            }
            catch { tcs.TrySetResult(null); }
        });
        return tcs.Task;
    }

    private async Task ControlMediaAsync(Func<Task<bool>> action)
    {
        await action();
        await Task.Delay(180);
        await RefreshNowPlayingAsync();
    }

    private void UpdateSmallLabel()
    {
        if (Environment.TickCount64 < _heartUntilTick) { _smallStatusText.Text = "♥"; return; }
        if (_musicPlaying && !string.IsNullOrWhiteSpace(_trackTitle.Text) && _trackTitle.Text != "Nothing Playing")
        {
            _smallStatusText.Text = _trackTitle.Text;
            return;
        }
        _smallStatusText.Text = _data.CoreMode;
    }

    private void SelectTab(int index)
    {
        for (var i = 0; i < _tabPages.Length; i++)
        {
            var active = i == index;
            _tabPages[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            _tabButtons[i].Background = active ? Brush(0x28, 0xFF, 0xFF, 0xFF) : Brush(0x00, 0x00, 0x00, 0x00);
            if (_tabButtons[i].Content is TextBlock tb)
            {
                tb.Foreground = active ? Brush(0xFF, 0xFA, 0xFA, 0xFA) : Brush(0xAA, 0xA1, 0xA1, 0xAA);
            }
        }
    }

    private void SubmitQuickAsk()
    {
        var query = (_quickAskBox.Text ?? "").Trim();
        if (query.Length == 0) return;
        _quickAskBox.Text = "";
        SetFocusable(false);
        SetState(NotchDockState.Small);
        if (_appState != null) _ = _appState.ExecuteVoiceSegmentAsync(query);
    }

    private void DoDailyCheckIn()
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (_data.LastCheckInDate != today)
        {
            _data.StreakCount++;
            _data.LastCheckInDate = today;
            NotchTaskStore.Save(_data);
        }
        _streakBtn.Content = new TextBlock { Text = $"Check-In ({_data.StreakCount}d)", FontSize = 11.5 };
        TriggerHeartEyes();
    }

    private void SelectCoreMode(string mode)
    {
        _data.CoreMode = mode;
        NotchTaskStore.Save(_data);
        RefreshModeChips();
        if (_appState != null && string.Equals(mode, "Command", StringComparison.OrdinalIgnoreCase))
        {
            _appState.Mode = InputMode.Drive;
        }
    }

    private void RefreshModeChips()
    {
        string[] modes = { "Command", "Dictate", "Write" };
        for (var i = 0; i < modes.Length; i++)
        {
            var active = string.Equals(_data.CoreMode, modes[i], StringComparison.OrdinalIgnoreCase);
            _modeChips[i].Background = active ? Brush(0xFF, 0xFA, 0xFA, 0xFA) : Brush(0x14, 0xFF, 0xFF, 0xFF);
            if (_modeChips[i].Content is TextBlock tb)
            {
                tb.Foreground = active ? Brush(0xFF, 0x09, 0x09, 0x0B) : Brush(0xFF, 0xE4, 0xE4, 0xE7);
            }
        }
    }

    private void ToggleFocusTimer()
    {
        if (_focusRunning) { _focusRunning = false; _focusStartBtn.Content = new TextBlock { Text = "Resume", FontSize = 11.5 }; return; }
        if (_focusRemainingSec <= 0) _focusRemainingSec = 25 * 60;
        _focusRunning = true;
        _lastTimerTick = Environment.TickCount64;
        _focusStartBtn.Content = new TextBlock { Text = "Pause", FontSize = 11.5 };
        UpdateFocusTimerText();
    }

    private void ResetFocusTimer()
    {
        _focusRunning = false;
        _focusRemainingSec = 25 * 60;
        _focusStartBtn.Content = new TextBlock { Text = "Start 25m", FontSize = 11.5 };
        UpdateFocusTimerText();
    }

    private void UpdateFocusTimerText()
    {
        var text = $"{_focusRemainingSec / 60}:{_focusRemainingSec % 60:D2}";
        _focusTimerDisplay.Text = text;
        _timerChipText.Text = text;
        _timerChip.Visibility = _focusRunning || _focusRemainingSec is > 0 and < 1500 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddTaskFromInput()
    {
        var title = (_taskInput.Text ?? "").Trim();
        if (title.Length == 0) return;
        _data.Tasks.Insert(0, new NotchTaskItem { Title = title });
        _taskInput.Text = "";
        NotchTaskStore.Save(_data);
        RefreshTaskList();
    }

    private void RefreshTaskList()
    {
        _taskListPanel.Children.Clear();
        if (_data.Tasks.Count == 0)
        {
            _taskListPanel.Children.Add(new TextBlock { Text = "No tasks yet.", FontSize = 11.5, Foreground = Brush(0x88, 0xA1, 0xA1, 0xAA) });
            return;
        }
        foreach (var item in _data.Tasks)
        {
            var captured = item;
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            var check = new CheckBox { IsChecked = item.Done, MinWidth = 24 };
            check.Checked += (_, _) => { captured.Done = true; NotchTaskStore.Save(_data); };
            check.Unchecked += (_, _) => { captured.Done = false; NotchTaskStore.Save(_data); };
            var lbl = new TextBlock { Text = item.Title, FontSize = 12, Foreground = Brush(item.Done ? (byte)0x80 : (byte)0xFF, 0xE4, 0xE4, 0xE7), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var del = PillButton("×", () => { _data.Tasks.Remove(captured); NotchTaskStore.Save(_data); RefreshTaskList(); });
            Grid.SetColumn(check, 0); row.Children.Add(check);
            Grid.SetColumn(lbl, 1); row.Children.Add(lbl);
            Grid.SetColumn(del, 2); row.Children.Add(del);
            _taskListPanel.Children.Add(row);
        }
    }

    private void LaunchAreaSnip()
    {
        SetState(NotchDockState.Small);
        _ = new AreaSnipOverlay((rect, path) =>
        {
            if (_appState != null)
            {
                _ = _appState.ExecuteVoiceSegmentAsync(
                    $"Look at the selected screen area (X={rect.X}, Y={rect.Y}, W={rect.Width}, H={rect.Height}) saved at {path} and explain what it is.");
            }
        });
    }

    private async void LaunchTeleprompterFromClipboard()
    {
        try
        {
            var content = global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            var text = content.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text) ? await content.GetTextAsync() : "";
            if (string.IsNullOrWhiteSpace(text)) text = "Copy any script to your clipboard, then click Teleprompter to read it here.";
            SetState(NotchDockState.Small);
            var hud = new VoiceOverlayWindow();
            hud.ShowTeleprompter(text);
        }
        catch { }
    }

    private static void LaunchShell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    private static Button IconCircleButton(string glyph, double size, double fontSize, SolidColorBrush bg, SolidColorBrush fg, Action onClick)
    {
        var btn = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = fontSize, Foreground = fg },
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2.0),
            Background = bg,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Button PillButton(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 11.5, Foreground = Brush(0xFF, 0xE4, 0xE4, 0xE7) },
            Background = Brush(0x14, 0xFF, 0xFF, 0xFF),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 4, 9, 4),
            MinHeight = 26,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ApplyWindowStyles()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        const int GWL_EXSTYLE = -20;
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        ApplyCurrentAlpha();
        NotchWindowShape.DisableDwmBorder(hwnd);
        try { AppWindow.IsShownInSwitchers = false; } catch { }
    }

    private void SetFocusable(bool focusable)
    {
        if (_focusable == focusable || _closed) return;
        _focusable = focusable;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        const int GWL_EXSTYLE = -20;
        const int WS_EX_NOACTIVATE = 0x08000000;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, focusable ? (ex & ~WS_EX_NOACTIVATE) : (ex | WS_EX_NOACTIVATE));
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_FRAMECHANGED = 0x0020;
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    private void ApplyCurrentAlpha()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        var alpha = (byte)Math.Clamp((int)Math.Round(_data.OpacityPercent * 255.0 / 100.0), 76, 255);
        SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
    }

    private void UpdateWindowPlacement()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1.0;
        var physW = Math.Max(1, (int)Math.Ceiling(_capW * scale));
        var physH = Math.Max(1, (int)Math.Ceiling(_capH * scale));
        var radiusDip = _state == NotchDockState.Open ? 22 : (_state == NotchDockState.MusicPeek ? 18 : 16);
        var radiusPx = (int)Math.Round(radiusDip * scale);
        DisplayArea? area = null;
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            try
            {
                var wid = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(fg);
                area = DisplayArea.GetFromWindowId(wid, DisplayAreaFallback.Primary);
            }
            catch { }
        }
        var bounds = area?.OuterBounds ?? DisplayArea.Primary?.OuterBounds ?? new RectInt32(0, 0, 1920, 1080);
        var x = bounds.X + Math.Max(0, (bounds.Width - physW) / 2) + (int)Math.Round(_data.HorizontalOffsetDip * scale);
        x = Math.Clamp(x, bounds.X, bounds.X + Math.Max(0, bounds.Width - physW));
        NotchWindowShape.ApplyTopNotchGeometry(hwnd, x, bounds.Y, physW, physH, radiusPx);
    }

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
        new(global::Windows.UI.Color.FromArgb(a, r, g, b));

    private static LinearGradientBrush NotchSurfaceBrush()
    {
        var b = new LinearGradientBrush { StartPoint = new global::Windows.Foundation.Point(0.5, 0), EndPoint = new global::Windows.Foundation.Point(0.5, 1) };
        b.GradientStops.Add(new GradientStop { Color = global::Windows.UI.Color.FromArgb(0xFC, 0x05, 0x05, 0x06), Offset = 0 });
        b.GradientStops.Add(new GradientStop { Color = global::Windows.UI.Color.FromArgb(0xFE, 0x00, 0x00, 0x00), Offset = 1 });
        return b;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    private static int GetWindowLong(IntPtr hWnd, int nIndex) => (int)GetWindowLongPtr(hWnd, nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    private static void SetWindowLong(IntPtr hWnd, int nIndex, int value) => SetWindowLongPtr(hWnd, nIndex, new IntPtr(value));
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll", EntryPoint = "ShowWindow")] private static extern bool ShowWindowNoActivate(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint LWA_ALPHA = 0x00000001;
}
