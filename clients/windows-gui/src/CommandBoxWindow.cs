using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using global::Windows.System;

namespace VoxClick.Windows.UI;

public sealed partial class CommandBoxWindow : Window
{
    private const int WindowWidth = 720;
    private const int WindowHeight = 560;

    private static (InputMode Mode, string Label)[] ModeOptions => new[]
    {
        (InputMode.DryRun, Loc.Get("commandbox.modeDryRunName")),
        (InputMode.Background, Loc.Get("commandbox.modeBackgroundName")),
        (InputMode.Drive, Loc.Get("commandbox.modeDriveName")),
        (InputMode.Guide, Loc.Get("commandbox.modeGuideName")),
    };

    private static string[] ExampleCommands => new[]
    {
        Loc.Get("commandbox.exampleOne"),
        Loc.Get("commandbox.exampleTwo"),
        Loc.Get("commandbox.exampleThree"),
    };

    private readonly AppState _state;
    private TextBox _inputBox = null!;
    private Button _sendButton = null!;
    private Button _micButton = null!;
    private Grid? _dragRegion;
    private Ellipse _buddyIndicator = null!;
    private TextBlock _buddyText = null!;
    private StackPanel _recentTasks = null!;
    private StackPanel _liveSteps = null!;
    private StackPanel _inlineHost = null!;
    private TextBlock? _confirmCountdown;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _confirmTimer;
    private string? _confirmTimerId;
    private double _confirmRemaining;
    private StackPanel _contextHost = null!;
    private TextBlock _modeHint = null!;
    private TextBlock _activityHint = null!;
    private Button _approvalChip = null!;
    private Ellipse _connectionDot = null!;
    private readonly Dictionary<InputMode, Button> _modeButtons = new();
    private EventHandler<AppTheme>? _themeHandler;
    private System.ComponentModel.PropertyChangedEventHandler? _stateChangedHandler;
    private bool _closed;

    public CommandBoxWindow(AppState state)
    {
        _state = state;
        _state.InlineConfirmEnabled = true;
        InitializeComponent();
        SetupWindow();
        BindEvents();
        HookThemeChanges();
        UpdateUI();
    }

    private void InitializeComponent()
    {
        Title = Loc.Get("commandbox.title");
        SystemBackdrop = null;
        _modeButtons.Clear();

        var mainGrid = new Grid
        {
            Padding = new Thickness(20, 4, 20, 14),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };

        // ---- Header (custom title bar) --------------------------------
        var header = new Grid
        {
            Height = 44,
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };

        var dragRegion = new Grid
        {
            Height = 44,
            ColumnSpacing = 10,
            Background = ResolveBrush("Transparent"),
            VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };

        var markBadge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(9),
            Background = UiKit.Brush("AppAccentBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = AppIcons.Create(AppIconKind.Mark, 16, UiKit.Brush("AppAccentTextBrush")),
        };
        Grid.SetColumn(markBadge, 0);
        dragRegion.Children.Add(markBadge);

        var appTitle = UiKit.Text("VoxClick", UiTextStyle.CardTitle);
        appTitle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(appTitle, 1);
        dragRegion.Children.Add(appTitle);

        _buddyIndicator = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = UiKit.Brush("AppTextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _buddyText = UiKit.Text(Loc.Get("commandbox.ready"), UiTextStyle.Meta);
        _buddyText.VerticalAlignment = VerticalAlignment.Center;
        _buddyText.MaxWidth = 360;
        var statusLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Children = { _buddyIndicator, _buddyText },
        };
        Grid.SetColumn(statusLine, 2);
        dragRegion.Children.Add(statusLine);

        _dragRegion = dragRegion;
        Grid.SetColumn(dragRegion, 0);
        header.Children.Add(dragRegion);

        var settingsButton = UiKit.IconButton(AppIconKind.Settings, "Settings", OpenSettings, 32);
        var settingsAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = (global::Windows.System.VirtualKey)188, // OemComma
            Modifiers = global::Windows.System.VirtualKeyModifiers.Control,
        };
        settingsAccel.Invoked += (_, args) => { args.Handled = true; OpenSettings(); };
        settingsButton.KeyboardAccelerators.Add(settingsAccel);
        settingsButton.Margin = new Thickness(0, 0, 140, 0);
        Grid.SetColumn(settingsButton, 1);
        header.Children.Add(settingsButton);

        Grid.SetRow(header, 0);
        mainGrid.Children.Add(header);

        // ---- Composer card --------------------------------------------
        _inputBox = new TextBox
        {
            PlaceholderText = Loc.Get("commandbox.placeholder"),
            FontSize = 16,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            Foreground = UiKit.Brush("AppTextPrimaryBrush"),
            Background = ResolveBrush("Transparent"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 4, 2, 4),
            MinHeight = 36,
            AcceptsReturn = false,
            IsSpellCheckEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ApplyTextBoxResources(_inputBox);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_inputBox, Loc.Get("commandbox.placeholder"));
        _inputBox.PreviewKeyDown += InputBox_KeyDown;

        var segmentPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
        };
        foreach (var option in ModeOptions)
        {
            var label = new TextBlock
            {
                Text = option.Label,
                FontFamily = new FontFamily(UiTokens.FontTextFamily),
                FontSize = UiTokens.FontMeta,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var mode = option.Mode;
            var button = new Button
            {
                Content = label,
                MinWidth = 82,
                MinHeight = 28,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(7),
                VerticalAlignment = VerticalAlignment.Center,
            };
            button.Click += (_, _) =>
            {
                _state.SelectMode(mode);
                UpdateUI();
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Mode: {option.Label}");
            _modeButtons[mode] = button;
            segmentPanel.Children.Add(button);
        }
        var segmentBorder = new Border
        {
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = segmentPanel,
        };

        _modeHint = UiKit.Text(Loc.Get("commandbox.modeDrive"), UiTextStyle.Caption, wrap: true);

        _contextHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var regionButton = UiKit.IconButton(
            AppIconKind.Region,
            Loc.Get("commandbox.region"),
            PickRegion,
            32);
        var circleButton = UiKit.IconButton(
            AppIconKind.Pointer,
            "Circle an area on screen",
            PickCircleRegion,
            32);
        var referenceButton = UiKit.IconButton(
            AppIconKind.Image,
            Loc.Get("commandbox.image"),
            () => _ = PickReferenceAsync(),
            32);

        _micButton = new Button
        {
            Width = 40,
            Height = 40,
            MinWidth = 40,
            MinHeight = 40,
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = AppIcons.Create(AppIconKind.Mic, 18, UiKit.Brush("AppAccentTextBrush")),
        };
        StyleButton(
            _micButton,
            "AppAccentBrush", "AppAccentHoverBrush", "AppAccentPressedBrush",
            "AppAccentTextBrush", "AppAccentTextBrush",
            "Transparent", "Transparent", "Transparent",
            bordered: false);
        ToolTipService.SetToolTip(_micButton, Loc.Format("commandbox.voiceTip", _state.Companion.Talk.Display));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_micButton, Loc.Format("commandbox.voiceTip", _state.Companion.Talk.Display));
        _micButton.Click += (_, _) => StartLocalVoice();

        _sendButton = UiKit.SecondaryButton(Loc.Get("commandbox.send"), SendCommand, AppIconKind.Send);
        _sendButton.MinHeight = 36;
        _sendButton.Padding = new Thickness(14, 7, 14, 7);
        ToolTipService.SetToolTip(_sendButton, Loc.Get("commandbox.sendTip"));

        var actionRow = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(regionButton, 0);
        actionRow.Children.Add(regionButton);
        Grid.SetColumn(circleButton, 1);
        actionRow.Children.Add(circleButton);
        Grid.SetColumn(referenceButton, 2);
        actionRow.Children.Add(referenceButton);
        Grid.SetColumn(_contextHost, 3);
        actionRow.Children.Add(_contextHost);
        Grid.SetColumn(_micButton, 4);
        actionRow.Children.Add(_micButton);
        Grid.SetColumn(_sendButton, 5);
        actionRow.Children.Add(_sendButton);

        var composerStack = new StackPanel { Spacing = 10 };
        composerStack.Children.Add(_inputBox);
        composerStack.Children.Add(segmentBorder);
        composerStack.Children.Add(_modeHint);
        composerStack.Children.Add(actionRow);

        var composer = UiKit.Card(composerStack, padding: 16, radius: UiTokens.RadiusLarge, raised: true, bordered: true);
        composer.Margin = new Thickness(0, 10, 0, 12);
        Grid.SetRow(composer, 1);
        mainGrid.Children.Add(composer);

        // ---- Activity -------------------------------------------------
        var timelineGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        var timelineHeader = new Grid
        {
            Margin = new Thickness(2, 0, 2, 8),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        timelineHeader.Children.Add(UiKit.Text(Loc.Get("commandbox.activity"), UiTextStyle.CardTitle));
        var activityHint = UiKit.Text(Loc.Get("commandbox.activityHint"), UiTextStyle.Caption);
        activityHint.VerticalAlignment = VerticalAlignment.Center;
        _activityHint = activityHint;
        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        headerActions.Children.Add(activityHint);
        var historyButton = UiKit.IconButton(AppIconKind.History, Loc.Get("commandbox.history"), OpenHistory, 28);
        headerActions.Children.Add(historyButton);
        var todayButton = UiKit.IconButton(AppIconKind.Sun, Loc.Get("commandbox.today"), OpenToday, 28);
        headerActions.Children.Add(todayButton);
        var appsButton = UiKit.IconButton(AppIconKind.Folder, Loc.Get("commandbox.apps"), OpenApps, 28);
        headerActions.Children.Add(appsButton);
        Grid.SetColumn(headerActions, 1);
        timelineHeader.Children.Add(headerActions);
        Grid.SetRow(timelineHeader, 0);
        timelineGrid.Children.Add(timelineHeader);

        _inlineHost = new StackPanel { Spacing = 8 };
        Grid.SetRow(_inlineHost, 1);
        timelineGrid.Children.Add(_inlineHost);

        _liveSteps = new StackPanel { Spacing = 4 };
        Grid.SetRow(_liveSteps, 2);
        timelineGrid.Children.Add(_liveSteps);

        _recentTasks = new StackPanel { Spacing = 8 };
        var scrollViewer = new ScrollViewer
        {
            Content = _recentTasks,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(scrollViewer, 3);
        timelineGrid.Children.Add(scrollViewer);

        Grid.SetRow(timelineGrid, 2);
        mainGrid.Children.Add(timelineGrid);

        // ---- Footer ---------------------------------------------------
        var footer = new Grid
        {
            Margin = new Thickness(2, 10, 2, 0),
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };

        var footerLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _connectionDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = UiKit.Brush("AppTextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusText = UiKit.Text(Loc.Get("commandbox.notConnected"), UiTextStyle.Meta);
        statusText.Foreground = UiKit.Brush("AppTextMutedBrush");
        statusText.VerticalAlignment = VerticalAlignment.Center;
        statusText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = _state,
            Path = new PropertyPath(nameof(AppState.Status)),
            Converter = new StatusToStringConverter(),
        });

        var sendingText = UiKit.Text("", UiTextStyle.Meta);
        sendingText.Foreground = UiKit.Brush("AppTextSecondaryBrush");
        sendingText.VerticalAlignment = VerticalAlignment.Center;
        sendingText.MaxWidth = 200;
        sendingText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = _state,
            Path = new PropertyPath(nameof(AppState.SendingText)),
        });

        var stopText = UiKit.Text("", UiTextStyle.Meta);
        stopText.Foreground = UiKit.Brush("AppTextSecondaryBrush");
        stopText.VerticalAlignment = VerticalAlignment.Center;
        stopText.MaxWidth = 200;
        stopText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = _state,
            Path = new PropertyPath(nameof(AppState.StopNote)),
        });

        footerLeft.Children.Add(_connectionDot);
        footerLeft.Children.Add(statusText);
        footerLeft.Children.Add(sendingText);
        footerLeft.Children.Add(stopText);
        Grid.SetColumn(footerLeft, 0);
        footer.Children.Add(footerLeft);

        var footerRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _approvalChip = new Button
        {
            Content = Loc.Get("commandbox.approvalSmart"),
            FontSize = UiTokens.FontMeta,
            Padding = new Thickness(10, 4, 10, 4),
            MinHeight = 0,
            CornerRadius = new CornerRadius(UiTokens.RadiusPill),
            VerticalAlignment = VerticalAlignment.Center,
        };
        StyleButton(
            _approvalChip,
            "AppSurfaceRaisedBrush", "AppSurfaceHoverBrush", "AppSurfaceSunkenBrush",
            "AppTextSecondaryBrush", "AppTextPrimaryBrush",
            "AppBorderSubtleBrush", "AppBorderStrongBrush", "AppBorderStrongBrush");
        ToolTipService.SetToolTip(_approvalChip, Loc.Get("commandbox.approvalTip"));
        _approvalChip.Click += (_, _) => CycleApprovalMode();

        var shortcutHint = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                UiKit.Keycap(_state.Companion.Talk.Display),
            },
        };
        var shortcutLabel = UiKit.Text("voice", UiTextStyle.Caption);
        shortcutLabel.VerticalAlignment = VerticalAlignment.Center;
        shortcutHint.Children.Add(shortcutLabel);

        footerRight.Children.Add(_approvalChip);
        footerRight.Children.Add(shortcutHint);
        Grid.SetColumn(footerRight, 1);
        footer.Children.Add(footerRight);

        Grid.SetRow(footer, 3);
        mainGrid.Children.Add(footer);

        Content = UiKit.Root(mainGrid);
    }

    private static SolidColorBrush ResolveBrush(string key) =>
        string.Equals(key, "Transparent", StringComparison.Ordinal)
            ? new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0))
            : UiKit.Brush(key);

    private static void ApplyTextBoxResources(TextBox box)
    {
        var transparent = ResolveBrush("Transparent");
        var resources = box.Resources;
        resources["TextControlBackground"] = transparent;
        resources["TextControlBackgroundPointerOver"] = transparent;
        resources["TextControlBackgroundFocused"] = transparent;
        resources["TextControlBackgroundDisabled"] = transparent;
        resources["TextControlBorderBrush"] = transparent;
        resources["TextControlBorderBrushPointerOver"] = transparent;
        resources["TextControlBorderBrushFocused"] = transparent;
        resources["TextControlBorderBrushDisabled"] = transparent;
        resources["TextControlForeground"] = UiKit.Brush("AppTextPrimaryBrush");
        resources["TextControlForegroundPointerOver"] = UiKit.Brush("AppTextPrimaryBrush");
        resources["TextControlForegroundFocused"] = UiKit.Brush("AppTextPrimaryBrush");
        resources["TextControlPlaceholderForeground"] = UiKit.Brush("AppTextMutedBrush");
        resources["TextControlPlaceholderForegroundPointerOver"] = UiKit.Brush("AppTextMutedBrush");
        resources["TextControlPlaceholderForegroundFocused"] = UiKit.Brush("AppTextMutedBrush");
    }

    private static void StyleButton(
        Button button,
        string background, string hover, string pressed,
        string foreground, string foregroundHover,
        string border, string borderHover, string borderPressed,
        bool bordered = true,
        string? foregroundPressed = null,
        string? backgroundDisabled = null)
    {
        button.Background = ResolveBrush(background);
        button.Foreground = ResolveBrush(foreground);
        button.BorderBrush = ResolveBrush(border);
        button.BorderThickness = new Thickness(bordered ? 1 : 0);
        button.FontFamily = new FontFamily(UiTokens.FontTextFamily);
        button.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;

        var resources = button.Resources;
        resources["ButtonBackground"] = ResolveBrush(background);
        resources["ButtonBackgroundPointerOver"] = ResolveBrush(hover);
        resources["ButtonBackgroundPressed"] = ResolveBrush(pressed);
        resources["ButtonBackgroundDisabled"] = ResolveBrush(backgroundDisabled ?? "AppSurfaceRaisedBrush");
        resources["ButtonForeground"] = ResolveBrush(foreground);
        resources["ButtonForegroundPointerOver"] = ResolveBrush(foregroundHover);
        resources["ButtonForegroundPressed"] = ResolveBrush(foregroundPressed ?? foregroundHover);
        resources["ButtonForegroundDisabled"] = ResolveBrush("AppTextMutedBrush");
        resources["ButtonBorderBrush"] = ResolveBrush(border);
        resources["ButtonBorderBrushPointerOver"] = ResolveBrush(borderHover);
        resources["ButtonBorderBrushPressed"] = ResolveBrush(borderPressed);
        resources["ButtonBorderBrushDisabled"] = ResolveBrush("AppBorderSubtleBrush");
    }

    private void SetupWindow()
    {
        UiKit.ConfigureWindow(this, "VoxClick", WindowWidth, WindowHeight, resizable: false, center: true, mica: false, extendContentIntoTitleBar: true);
        SystemBackdrop = null;
        ApplyTitleBar();
        CaptureExclusion.Apply(this);
        Activated += (_, _) => _inputBox?.Focus(FocusState.Programmatic);
    }

    private void ApplyTitleBar()
    {
        if (_dragRegion == null) return;
        try
        {
            SetTitleBar(_dragRegion);
        }
        catch
        {
            // Custom title bar drag regions require Windows App SDK 1.4+.
        }
    }

    private void HookThemeChanges()
    {
        _themeHandler = (_, _) => DispatcherQueue.TryEnqueue(RebuildForTheme);
        ThemeManager.ThemeChanged += _themeHandler;
        Closed += (_, _) =>
        {
            _closed = true;
            if (_themeHandler != null)
            {
                ThemeManager.ThemeChanged -= _themeHandler;
                _themeHandler = null;
            }
            if (_stateChangedHandler != null)
            {
                _state.PropertyChanged -= _stateChangedHandler;
                _stateChangedHandler = null;
            }
        };
    }

    private void RebuildForTheme()
    {
        var text = _inputBox?.Text ?? string.Empty;
        var selection = _inputBox?.SelectionStart ?? 0;
        InitializeComponent();
        ApplyTitleBar();
        ThemeManager.ApplyToWindow(this);
        UpdateUI();
        _inputBox.Text = text;
        _inputBox.SelectionStart = Math.Min(selection, text.Length);
    }

    private void BindEvents()
    {
        _stateChangedHandler = (s, e) =>
        {
            if (_closed) return;
            if (e.PropertyName is nameof(AppState.Status) or nameof(AppState.Label) or nameof(AppState.LabelText) or nameof(AppState.Listening) or nameof(AppState.Live) or nameof(AppState.Tasks) or nameof(AppState.Steps) or nameof(AppState.CurrentConfirm) or nameof(AppState.CurrentRecovery) or nameof(AppState.ContextNote) or nameof(AppState.ApprovalMode) or nameof(AppState.Answer) or nameof(AppState.AnswerNote) or nameof(AppState.AnswerIsProblem) or nameof(AppState.ActiveGuide))
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_closed) UpdateUI();
                });
            }
        };
        _state.PropertyChanged += _stateChangedHandler;
    }

    private void UpdateUI()
    {
        if (_inputBox == null) return;

        // Status label + dot, monochrome: solid accent when active, muted when idle.
        var active = _state.Label is BuddyState.Listening or BuddyState.Thinking or BuddyState.Working or BuddyState.Done;
        _buddyIndicator.Fill = UiKit.Brush(active ? "AppAccentBrush" : "AppTextMutedBrush");
        _buddyText.Text = string.IsNullOrEmpty(_state.LabelText) ? _state.Label.ToString() : _state.LabelText!;
        _buddyText.Foreground = UiKit.Brush(active ? "AppTextPrimaryBrush" : "AppTextSecondaryBrush");

        if (_state.Label == BuddyState.Listening && !string.IsNullOrEmpty(_state.LabelText))
        {
            _inputBox.PlaceholderText = _state.LabelText!;
        }
        else
        {
            _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
        }

        UpdateModeUi();
        UpdateContextUi();
        UpdateApprovalUi();
        UpdateConnectionUi();
        UpdateMicButtonUi();
        UpdateInlineUi();
        UpdateStepsUi();
        UpdateTasksUi();
    }

    private void UpdateModeUi()
    {
        foreach (var (mode, button) in _modeButtons)
        {
            var selected = mode == _state.Mode;
            StyleButton(
                button,
                selected ? "AppAccentBrush" : "Transparent",
                selected ? "AppAccentHoverBrush" : "AppSurfaceHoverBrush",
                selected ? "AppAccentPressedBrush" : "AppSurfaceRaisedBrush",
                selected ? "AppAccentTextBrush" : "AppTextSecondaryBrush",
                selected ? "AppAccentTextBrush" : "AppTextPrimaryBrush",
                "Transparent", "Transparent", "Transparent",
                bordered: false,
                foregroundPressed: selected ? "AppAccentTextBrush" : "AppTextPrimaryBrush",
                backgroundDisabled: "Transparent");
            if (button.Content is TextBlock label)
            {
                label.Foreground = UiKit.Brush(selected ? "AppAccentTextBrush" : "AppTextSecondaryBrush");
                label.FontWeight = selected
                    ? Microsoft.UI.Text.FontWeights.SemiBold
                    : Microsoft.UI.Text.FontWeights.Normal;
            }
        }

        _modeHint.Text = _state.Mode switch
        {
            InputMode.DryRun => Loc.Get("commandbox.modeDryRun"),
            InputMode.Background => Loc.Get("commandbox.modeBackground"),
            InputMode.Drive => Loc.Get("commandbox.modeDrive"),
            InputMode.Guide => Loc.Get("commandbox.modeGuide"),
            _ => string.Empty,
        };
    }

    private void UpdateContextUi()
    {
        _contextHost.Children.Clear();
        var note = _state.ContextNote;
        if (string.IsNullOrWhiteSpace(note)) return;

        var icon = note.Contains("region", StringComparison.OrdinalIgnoreCase)
            ? AppIconKind.Region
            : AppIconKind.Image;
        _contextHost.Children.Add(UiKit.Chip(note, icon, ClearPendingContext));
    }

    private void ClearPendingContext()
    {
        _state.SetSelectedRegion(null);
        _state.ClearPendingContext();
        UpdateUI();
    }

    private void UpdateApprovalUi()
    {
        _approvalChip.Content = _state.ApprovalMode switch
        {
            "every" => Loc.Get("commandbox.approvalEvery"),
            "never" => Loc.Get("commandbox.approvalNever"),
            _ => Loc.Get("commandbox.approvalSmart")
        };
    }

    private void UpdateConnectionUi()
    {
        _connectionDot.Fill = UiKit.Brush(_state.Status switch
        {
            ConnectionStatus.Connected => "AppAccentBrush",
            ConnectionStatus.Connecting => "AppTextSecondaryBrush",
            _ => "AppTextMutedBrush",
        });
    }

    private void UpdateMicButtonUi()
    {
        if (_micButton == null) return;
        var recording = _isRecording;
        _micButton.Content = AppIcons.Create(
            recording ? AppIconKind.Stop : AppIconKind.Mic,
            recording ? 15 : 18,
            UiKit.Brush("AppAccentTextBrush"));
        ToolTipService.SetToolTip(
            _micButton,
            recording ? Loc.Format("commandbox.stopListening", "Ctrl+Space") : Loc.Format("commandbox.voiceTip", _state.Companion.Talk.Display));
    }

    private void UpdateStepsUi()
    {
        _liveSteps.Children.Clear();
        var visible = _state.Steps.Take(8).ToList();
        if (visible.Count == 0)
        {
            return;
        }

        var hasLanes = visible.Any(s => s.Parallel || !string.IsNullOrWhiteSpace(s.Lane));
        if (!hasLanes)
        {
            foreach (var step in visible)
            {
                _liveSteps.Children.Add(BuildStepRow(step));
            }
            return;
        }

        var lanes = new List<(string Lane, List<StepRecord> Steps)>();
        foreach (var step in visible)
        {
            var lane = string.IsNullOrWhiteSpace(step.Lane)
                ? (string.IsNullOrWhiteSpace(step.Worker) ? "agent" : step.Worker)
                : step.Lane;
            var bucket = lanes.FirstOrDefault(l => l.Lane == lane);
            if (bucket.Steps == null)
            {
                bucket = (lane, new List<StepRecord>());
                lanes.Add(bucket);
            }
            bucket.Steps.Add(step);
        }

        foreach (var (lane, steps) in lanes)
        {
            var running = steps.Count(s => s.Status == "running");
            var laneRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(2, 2, 0, 0),
                Children =
                {
                    UiKit.Text($"Lane · {lane}", UiTextStyle.Caption),
                    UiKit.Text(running > 0 ? $"{running} running" : "idle", UiTextStyle.Caption),
                },
            };
            _liveSteps.Children.Add(laneRow);
            foreach (var step in steps)
            {
                _liveSteps.Children.Add(BuildStepRow(step));
            }
        }
    }

    private FrameworkElement BuildStepRow(StepRecord step)
    {
        var visual = StepVisuals.For(step.AppName, step.Via, step.Worker);
        var badge = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Background = UiKit.Brush("AppSurfaceRaisedBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = AppIcons.Create(visual.Icon, 14, StepVisuals.BrushFor(visual.AccentHex)),
        };

        var title = UiKit.Text(step.Text, step.Status == "running" ? UiTextStyle.BodyStrong : UiTextStyle.Body);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(step.AppName)) details.Add(StepVisuals.AppLabel(step.AppName));
        if (!string.IsNullOrWhiteSpace(step.Worker)) details.Add(step.Worker);
        if (step.Parallel && !string.IsNullOrWhiteSpace(step.Lane)) details.Add(step.Lane);
        if (!string.IsNullOrWhiteSpace(step.Error)) details.Add(step.Error);
        var textStack = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title },
        };
        if (details.Count > 0)
        {
            var detail = UiKit.Text(string.Join(" · ", details), UiTextStyle.Caption);
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            textStack.Children.Add(detail);
        }

        FrameworkElement stateGlyph;
        if (step.Status == "running")
        {
            stateGlyph = new ProgressRing
            {
                IsActive = true,
                Width = 16,
                Height = 16,
                Foreground = UiKit.Brush("AppAccentBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        else if (step.Status == "failed")
        {
            stateGlyph = AppIcons.Create(AppIconKind.Alert, 15, StepVisuals.BrushFor("#EF4444"));
        }
        else
        {
            stateGlyph = AppIcons.Create(AppIconKind.Check, 15, StepVisuals.BrushFor("#10B981"));
        }

        var timing = StepVisuals.Duration(step.DurationMs ?? (step.TotalMs > 0 ? step.TotalMs : null));
        var timingText = UiKit.Text(timing, UiTextStyle.Caption);
        timingText.VerticalAlignment = VerticalAlignment.Center;

        var row = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(badge, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(stateGlyph, 2);
        Grid.SetColumn(timingText, 3);
        row.Children.Add(badge);
        row.Children.Add(textStack);
        row.Children.Add(stateGlyph);
        row.Children.Add(timingText);
        if (!string.IsNullOrWhiteSpace(step.Line))
        {
            ToolTipService.SetToolTip(row, step.Line);
        }
        return row;
    }

    private void UpdateInlineUi()
    {
        _inlineHost.Children.Clear();

        if (!string.IsNullOrWhiteSpace(_state.Answer))
        {
            _inlineHost.Children.Add(BuildAnswerCard());
        }

        var recovery = _state.CurrentRecovery;
        if (recovery != null)
        {
            _inlineHost.Children.Add(BuildRecoveryCard(recovery));
        }

        if (_state.ActiveGuide is { IsActive: true } guide && guide.CurrentStep != null)
        {
            _inlineHost.Children.Add(BuildGuideCard(guide));
        }

        var confirm = _state.CurrentConfirm;
        if (confirm == null)
        {
            StopConfirmTimer();
            return;
        }

        if (_confirmTimerId != confirm.Id)
        {
            StopConfirmTimer();
            _confirmTimerId = confirm.Id;
            _confirmRemaining = confirm.Countdown;
            var timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (timer != null)
            {
                timer.Interval = TimeSpan.FromSeconds(1);
                timer.Tick += (_, _) =>
                {
                    if (_state.CurrentConfirm?.Id != _confirmTimerId)
                    {
                        StopConfirmTimer();
                        return;
                    }
                    _confirmRemaining -= 1;
                    if (_confirmRemaining <= 0)
                    {
                        var id = _confirmTimerId;
                        StopConfirmTimer();
                        if (id != null) _state.AnswerConfirm(id, false);
                        UpdateUI();
                        return;
                    }
                    UpdateConfirmCountdown();
                };
                _confirmTimer = timer;
                timer.Start();
            }
        }

        _inlineHost.Children.Add(BuildConfirmCard(confirm));
        UpdateConfirmCountdown();
    }

    private void StopConfirmTimer()
    {
        if (_confirmTimer != null)
        {
            _confirmTimer.Stop();
            _confirmTimer = null;
        }
        _confirmTimerId = null;
        _confirmCountdown = null;
    }

    private void UpdateConfirmCountdown()
    {
        if (_confirmCountdown == null) return;
        _confirmCountdown.Text = _confirmRemaining > 0
            ? $"{Math.Ceiling(_confirmRemaining):F0}s"
            : Loc.Get("confirm.noAnswer");
    }

    private Border BuildGuideCard(GuideWalkthroughSession guide)
    {
        var step = guide.CurrentStep!;
        var title = UiKit.Text($"{guide.StepBanner}: {step.Instruction}", UiTextStyle.BodyStrong, wrap: true);
        var body = new StackPanel { Spacing = 8, Children = { title } };
        if (!string.IsNullOrWhiteSpace(guide.Notice))
        {
            body.Children.Add(UiKit.Text(guide.Notice, UiTextStyle.Caption, wrap: true));
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(UiKit.PrimaryButton("Next", () => _state.NextGuideStep()));
        actions.Children.Add(UiKit.GhostButton("Skip", () => _state.SkipGuideStep()));
        actions.Children.Add(UiKit.GhostButton("Exit", () => _state.ExitGuideWalkthrough()));
        body.Children.Add(actions);
        return UiKit.Card(body);
    }

    private FrameworkElement BuildConfirmCard(ConfirmPrompt prompt)
    {
        var title = UiKit.Text(Loc.Get("commandbox.permissionNeeded"), UiTextStyle.BodyStrong);
        _confirmCountdown = UiKit.Text("", UiTextStyle.Caption);
        _confirmCountdown.VerticalAlignment = VerticalAlignment.Center;
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(_confirmCountdown, 1);
        header.Children.Add(title);
        header.Children.Add(_confirmCountdown);

        var summary = UiKit.Text(prompt.Summary, UiTextStyle.Body, wrap: true);
        CheckBox? alwaysAllowCheck = null;
        if (!string.IsNullOrWhiteSpace(prompt.ScopeKey))
        {
            alwaysAllowCheck = new CheckBox
            {
                Content = Loc.Get("confirm.alwaysAllow"),
                IsChecked = false,
            };
        }
        var no = SettingsUi.SmallButton(Loc.Get("common.no"), () =>
        {
            _state.AnswerConfirm(prompt.Id, false);
            UpdateUI();
        });
        var yes = SettingsUi.SmallButton(Loc.Get("common.yes"), () =>
        {
            _state.AnswerConfirm(prompt.Id, true, alwaysAllowCheck?.IsChecked == true);
            UpdateUI();
        }, AppIconKind.Check, primary: true);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { no, yes },
        };

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(header);
        stack.Children.Add(summary);
        if (alwaysAllowCheck != null) stack.Children.Add(alwaysAllowCheck);
        stack.Children.Add(buttons);
        return new Border
        {
            Background = UiKit.Brush("AppSurfaceRaisedBrush"),
            BorderBrush = UiKit.Brush("AppAccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack,
        };
    }

    private FrameworkElement BuildAnswerCard()
    {
        var answer = _state.Answer ?? string.Empty;
        var title = UiKit.Text(Loc.Get("voice.answer"), UiTextStyle.BodyStrong);
        var dismiss = SettingsUi.SmallButton(Loc.Get("common.dismiss"), () =>
        {
            _state.Answer = null;
            UpdateUI();
        });
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(dismiss, 1);
        header.Children.Add(title);
        header.Children.Add(dismiss);

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(header);
        stack.Children.Add(UiKit.Text(answer, UiTextStyle.Body, wrap: true));
        if (!string.IsNullOrWhiteSpace(_state.AnswerNote))
        {
            stack.Children.Add(UiKit.Text(_state.AnswerNote!, UiTextStyle.Caption, wrap: true));
        }
        return new Border
        {
            Background = UiKit.Brush("AppSurfaceRaisedBrush"),
            BorderBrush = UiKit.Brush(_state.AnswerIsProblem ? "AppBorderStrongBrush" : "AppAccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack,
        };
    }

    private FrameworkElement BuildRecoveryCard(RecoveryCardRecord card)
    {
        var title = UiKit.Text(
            card.AutoResumed ? Loc.Get("commandbox.restarted") : Loc.Get("commandbox.recovered"),
            UiTextStyle.BodyStrong);
        var dismiss = SettingsUi.SmallButton(Loc.Get("common.dismiss"), () =>
        {
            _state.DismissRecovery();
            UpdateUI();
        });
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(dismiss, 1);
        header.Children.Add(title);
        header.Children.Add(dismiss);

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(header);
        if (!string.IsNullOrWhiteSpace(card.Summary))
        {
            stack.Children.Add(UiKit.Text(card.Summary, UiTextStyle.Body, wrap: true));
        }
        if (card.Resume.Count > 0)
        {
            stack.Children.Add(UiKit.Text(
                Loc.Get("commandbox.resumedSafely") + string.Join(", ", card.Resume.Select(s => s.Action + " " + s.StepId)),
                UiTextStyle.Caption,
                wrap: true));
        }
        if (card.Abandoned.Count > 0)
        {
            stack.Children.Add(UiKit.Text(
                Loc.Get("commandbox.notReplayed") + string.Join(", ", card.Abandoned.Select(s => s.Action + " " + s.StepId)),
                UiTextStyle.Caption,
                wrap: true));
        }
        return new Border
        {
            Background = UiKit.Brush("AppSurfaceRaisedBrush"),
            BorderBrush = UiKit.Brush("AppBorderStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack,
        };
    }

    private void UpdateTasksUi()
    {
        _recentTasks.Children.Clear();
        var running = _state.Tasks.Count(IsTaskRunning);
        var runningSteps = _state.Steps.Count(s => s.Status == "running");
        var parallel = _state.Steps.Any(s => s.Parallel && s.Status == "running");
        _activityHint.Text = runningSteps > 0
            ? (parallel ? Loc.Format("commandbox.runningParallel", runningSteps) : Loc.Format("commandbox.running", runningSteps))
            : (running > 0 ? Loc.Format("commandbox.running", running) : Loc.Get("commandbox.activityHint"));
        if (_state.Tasks.Count == 0)
        {
            _recentTasks.Children.Add(BuildEmptyState());
            return;
        }

        var ordered = _state.Tasks
            .OrderByDescending(IsTaskRunning)
            .ThenByDescending(t => t.Started)
            .Take(5);
        foreach (var task in ordered)
        {
            _recentTasks.Children.Add(BuildTaskRow(task));
        }
    }

    private static bool IsTaskRunning(TaskRecord task) =>
        task.State is "active" or "running" or "queued";

    private static string StateLabel(string? state)
    {
        if (string.IsNullOrWhiteSpace(state)) return Loc.Get("commandbox.task");
        var trimmed = state.Trim();
        return char.ToUpperInvariant(trimmed[0]) + trimmed[1..];
    }

    private FrameworkElement BuildTaskRow(TaskRecord task)
    {
        var running = IsTaskRunning(task);
        var active = running || string.Equals(task.State, "active", StringComparison.OrdinalIgnoreCase);
        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = UiKit.Brush(active ? "AppAccentBrush" : "AppTextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var title = UiKit.Text(task.Title, active ? UiTextStyle.BodyStrong : UiTextStyle.Body);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var prefix = task.Background ? Loc.Get("commandbox.backgroundPrefix") : "";
        var meta = UiKit.Text($"{prefix}{StateLabel(task.State)} · {task.Mode} · {task.Duration:F0}s", UiTextStyle.Caption);
        var texts = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, meta },
        };

        var grid = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        Grid.SetColumn(dot, 0);
        grid.Children.Add(dot);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 9, 12, 9),
            MinHeight = 0,
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
        };
        StyleButton(
            button,
            "AppSurfaceBrush", "AppSurfaceHoverBrush", "AppSurfaceRaisedBrush",
            "AppTextPrimaryBrush", "AppTextPrimaryBrush",
            active ? "AppBorderStrongBrush" : "AppBorderSubtleBrush",
            "AppBorderStrongBrush", "AppBorderStrongBrush",
            backgroundDisabled: "AppSurfaceBrush");
        button.Click += (_, _) => UsePrompt(task.Title);
        if (!running) return button;

        var row = new Grid
        {
            ColumnSpacing = 6,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(button, 0);
        row.Children.Add(button);

        var cancel = SettingsUi.SmallButton("Cancel", null, AppIconKind.Close);
        cancel.VerticalAlignment = VerticalAlignment.Center;
        cancel.Click += (_, _) => _state.CancelTask(task.Id);
        Grid.SetColumn(cancel, 1);
        row.Children.Add(cancel);
        return row;
    }

    private FrameworkElement BuildEmptyState()
    {
        var stack = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 440,
            Margin = new Thickness(0, 18, 0, 8),
        };

        var badge = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(14),
            Background = UiKit.Brush("AppSurfaceRaisedBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = AppIcons.Create(AppIconKind.Mark, 22, UiKit.Brush("AppTextPrimaryBrush")),
        };
        stack.Children.Add(badge);

        var title = UiKit.Text(Loc.Get("commandbox.whatShould"), UiTextStyle.CardTitle);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(title);

        var subtitle = UiKit.Text(
            Loc.Get("commandbox.emptySubtitle"),
            UiTextStyle.Secondary,
            wrap: true);
        subtitle.TextAlignment = TextAlignment.Center;
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(subtitle);

        var examples = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 6, 0, 0),
        };
        foreach (var example in ExampleCommands)
        {
            examples.Children.Add(BuildExampleButton(example));
        }
        stack.Children.Add(examples);

        return stack;
    }

    private FrameworkElement BuildExampleButton(string example)
    {
        var text = UiKit.Text(example, UiTextStyle.Body);
        var keycap = UiKit.Keycap("Enter");
        var row = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(text, 0);
        row.Children.Add(text);
        Grid.SetColumn(keycap, 1);
        row.Children.Add(keycap);

        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 8, 10, 8),
            MinHeight = 0,
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
        };
        StyleButton(
            button,
            "AppSurfaceBrush", "AppSurfaceHoverBrush", "AppSurfaceRaisedBrush",
            "AppTextPrimaryBrush", "AppTextPrimaryBrush",
            "AppBorderSubtleBrush", "AppBorderStrongBrush", "AppBorderStrongBrush",
            backgroundDisabled: "AppSurfaceBrush");
        button.Click += (_, _) => UsePrompt(example);
        return button;
    }

    private void UsePrompt(string text)
    {
        _inputBox.Text = text;
        _inputBox.Focus(FocusState.Programmatic);
        _inputBox.SelectionStart = _inputBox.Text.Length;
    }

    private void OpenSettings()
    {
        var app = Microsoft.UI.Xaml.Application.Current as App;
        app?.ParkWindow("commandBox");
        app?.GetOrCreateWindow("settings", () => new SettingsWindow(_state));
    }

    private void OpenHistory()
    {
        var app = Microsoft.UI.Xaml.Application.Current as App;
        app?.GetOrCreateWindow("runHistory", () => new RunHistoryWindow(_state));
    }

    private void OpenToday()
    {
        var app = Microsoft.UI.Xaml.Application.Current as App;
        app?.GetOrCreateWindow("today", () => new TodayWindow(_state));
    }

    private void OpenApps()
    {
        var app = Microsoft.UI.Xaml.Application.Current as App;
        app?.GetOrCreateWindow("apps", () => new AppCatalogWindow());
    }

    private void InputBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Shift).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            SendCommand();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            this.HideWindow();
        }
        else if (e.Key == VirtualKey.Space && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Control).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            StartLocalVoice();
        }
    }

    private volatile bool _isRecording;
    private volatile bool _stopRecordingRequested;

    public bool IsRecording => _isRecording;

    public void StartLocalVoice(bool fromWake = false, bool fromFollowUp = false)
    {
        if (_isRecording)
        {
            StartupLog.Note("voice", "stop requested");
            _stopRecordingRequested = true;
            return;
        }
        StartupLog.Note("voice", fromFollowUp ? "StartLocalVoice (follow-up)" : "StartLocalVoice");

        // Instant barge-in: talking cancels a running vision loop and any speech.
        _state?.BargeIn();
        _state?.OnVoiceTurnStarted();
        _isRecording = true;
        _stopRecordingRequested = false;
        MusicDuckingService.BeginDuck();
        DispatcherQueue.TryEnqueue(UpdateMicButtonUi);
        var trace = LatencyTrace.Begin("voice-stream");

        // StartLocalVoice is called on the UI thread (mic button, Ctrl+Space),
        // so the pill is created here with no race against the capture task.
        VoiceOverlayWindow? overlay = null;
        try
        {
            overlay = new VoiceOverlayWindow();
            var notchMode = NotchTaskStore.Load().CoreMode;
            overlay.SetModeLabel(notchMode is "Dictate" or "Write"
                ? notchMode
                : _state?.Mode switch
                {
                    InputMode.Drive => "Command",
                    InputMode.Guide => "Guide",
                    InputMode.Background => "Auto",
                    InputMode.DryRun => "Dry Run",
                    _ => null,
                });
            _state?.Overlay?.AdoptHud(overlay);
        }
        catch { }

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                // Live streaming mode: each command runs the moment it is
                // recognized while the user keeps talking. Only when the
                // in-process recognizer is unavailable does the old
                // record-then-transcribe batch path run.
                if (!await RunStreamingVoiceAsync(overlay, trace, fromWake, fromFollowUp))
                {
                    await RunBatchVoiceAsync(overlay);
                }
            }
            catch (Exception ex)
            {
                StartupLog.Write("voice task", ex);
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                    _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                    _buddyText.Text = Loc.Format("commandbox.micError", ex.Message);
                });
            }
            finally
            {
                try { MusicDuckingService.EndDuck(); } catch { }
                _isRecording = false;
                _stopRecordingRequested = false;
                _state?.OnVoiceTurnEnded();
                DispatcherQueue.TryEnqueue(UpdateMicButtonUi);
            }
        });
    }

    /// <summary>
    /// Continuous push-to-talk session: recognizes commands while the user is
    /// still speaking and executes each one immediately, in spoken order.
    /// Returns false when no in-process recognizer is available so the caller
    /// can fall back to the batch pipeline.
    /// </summary>
    private async Task<bool> RunStreamingVoiceAsync(VoiceOverlayWindow? overlay, LatencyTrace trace, bool fromWake, bool fromFollowUp = false)
    {
        var cts = new System.Threading.CancellationTokenSource();
        var windowLock = TargetWindowLock.CaptureForeground();
        var notchSettings = NotchTaskStore.Load();
        var coreMode = notchSettings.CoreMode;
        var dictationStyle = notchSettings.DictationStyle;
        var queue = System.Threading.Channels.Channel.CreateUnbounded<VoicePlanSignal>(
            new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });
        var inFlight = new List<System.Threading.Tasks.Task>();
        var inFlightGate = new object();
        var cancelRequested = 0;

        StreamingVoiceSession? session = null;
        try
        {
            session = new StreamingVoiceSession(
                hasPersonalCommand: t => _state.PersonalCommands.TryMatch(t, out _),
                personalPhrases: _state.PersonalCommands.Commands
                    .SelectMany(c => c.Phrases ?? new List<string>())
                    .ToList(),
                trace: trace,
                useWarmMic: !(_state?.HandsFree ?? false) && (_state?.HotMic ?? true),
                // A follow-up opens right after TTS: no pre-roll, so the
                // assistant's own last words are not replayed into the mic.
                usePreRoll: !fromWake && !fromFollowUp,
                // Gemini Live STT only when Gemini is the active model endpoint;
                // 9Router/OpenAI-compatible models use on-device STT instead.
                allowGeminiLive: (_state?.CurrentModelEndpoint().Protocol ?? ModelProtocol.Gemini) == ModelProtocol.Gemini);

            session.PartialTranscript += text => DispatcherQueue.TryEnqueue(() =>
            {
                _buddyText.Text = text;
                overlay?.ShowPartial(text);
            });
            session.PlanSignal += signal => { queue.Writer.TryWrite(signal); };

            if (!await session.StartAsync())
            {
                StartupLog.Note("voice", "streaming unavailable, falling back to batch");
                return false;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                _state?.PlayCue("listening");
                _buddyText.Text = Loc.Get("commandbox.listening");
                _inputBox.PlaceholderText = Loc.Get("commandbox.speakNow");
                var device = (session.DeviceName ?? "").Trim();
                if (device.Length > 0) _buddyText.Text = Loc.Format("commandbox.listeningDevice", device);
                overlay?.ShowListening();
            });

            // Non-blocking pump: signals are dispatched immediately (the
            // scheduler handles ordering/parallelism); only this pump drains
            // in-flight work before the session closes.
            var executedVoiceCommand = false;
            var pump = System.Threading.Tasks.Task.Run(async () =>
            {
                await foreach (var signal in queue.Reader.ReadAllAsync())
                {
                    if (cts.IsCancellationRequested) break;
                    try
                    {
                        if (signal.Kind != VoiceSignalKind.Speculative)
                        {
                            var text = signal.Text ?? string.Empty;
                            var display = text.Length > 64 ? text.Substring(0, 64) + "…" : text;
                            if (display.Length > 0)
                            {
                                DispatcherQueue.TryEnqueue(() =>
                                {
                                    overlay?.ShowActing(display);
                                    _buddyText.Text = display;
                                });
                            }
                            trace.Mark("cmd");
                            StartupLog.Transcript("voice exec", text);
                            VectorNotchWindow.RecordHistory(text);
                            var lower = text.Trim().TrimEnd('.', '!', '?', ',', ';').ToLowerInvariant();
                            if (lower is "stop" or "cancel" or "stop everything")
                            {
                                _stopRecordingRequested = true;
                                System.Threading.Volatile.Write(ref cancelRequested, 1);
                                StartupLog.Note("voice", "spoken cancel");
                                try { _state?.CancelVoiceTurn(signal.UtteranceId, text); } catch { }
                                try { cts.Cancel(); } catch { }
                                try { session?.Abort(); } catch { }
                                break;
                            }

                            var timerMatch = System.Text.RegularExpressions.Regex.Match(
                                lower,
                                @"(?:set\s+(?:a\s+)?)?timer\s+(?:for\s+)?(\d+)\s*(second|seconds|sec|minute|minutes|min|hour|hours|hr)");
                            if (timerMatch.Success && int.TryParse(timerMatch.Groups[1].Value, out var tVal) && tVal > 0)
                            {
                                var unit = timerMatch.Groups[2].Value;
                                var secs = unit.StartsWith("h") ? tVal * 3600 : (unit.StartsWith("m") ? tVal * 60 : tVal);
                                DispatcherQueue.TryEnqueue(() =>
                                {
                                    VectorNotchWindow.StartCountdown(secs, $"{tVal} {unit}");
                                    overlay?.ShowDone($"Timer set: {tVal} {unit}");
                                });
                                continue;
                            }

                            if (NotchReminderParser.TryParse(text, DateTimeOffset.Now, out var parsedRem))
                            {
                                DispatcherQueue.TryEnqueue(() =>
                                {
                                    VectorNotchWindow.AddReminder(parsedRem.DueAt, parsedRem.Title);
                                    overlay?.ShowDone($"Reminder: {parsedRem.Title}");
                                });
                                continue;
                            }

                            if (lower is "read this" or "read aloud")
                            {
                                NativeInput.SendKey("ctrl+c");
                                await System.Threading.Tasks.Task.Delay(120);
                                var tcs = new System.Threading.Tasks.TaskCompletionSource<string>();
                                DispatcherQueue.TryEnqueue(async () =>
                                {
                                    try
                                    {
                                        var content = global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                                        var clip = content.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)
                                            ? await content.GetTextAsync()
                                            : "";
                                        tcs.TrySetResult(clip ?? "");
                                    }
                                    catch
                                    {
                                        tcs.TrySetResult("");
                                    }
                                });
                                var clipText = await tcs.Task;
                                if (!string.IsNullOrWhiteSpace(clipText))
                                {
                                    _state?.Speak(clipText);
                                    DispatcherQueue.TryEnqueue(() => overlay?.ShowDone("Reading aloud"));
                                }
                                else
                                {
                                    DispatcherQueue.TryEnqueue(() => overlay?.ShowError("No text selected"));
                                }
                                continue;
                            }

                            if (lower is "add a glass" or "drank water")
                            {
                                var (g, goal) = NotchTaskStore.AddWaterGlass();
                                DispatcherQueue.TryEnqueue(() => overlay?.ShowDone($"Water: {g}/{goal}"));
                                continue;
                            }

                            var addAliasMatch = System.Text.RegularExpressions.Regex.Match(
                                lower,
                                @"^add\s+(.+?)\s+as\s+(.+)$");
                            if (addAliasMatch.Success)
                            {
                                var site = addAliasMatch.Groups[1].Value.Trim();
                                var alias = addAliasMatch.Groups[2].Value.Trim();
                                if (!string.IsNullOrWhiteSpace(site) && !string.IsNullOrWhiteSpace(alias))
                                {
                                    var st = NotchTaskStore.Load();
                                    st.SiteAliases[alias] = site;
                                    NotchTaskStore.Save(st);
                                    DispatcherQueue.TryEnqueue(() => overlay?.ShowDone($"Saved {alias}"));
                                    continue;
                                }
                            }

                            var openAliasMatch = System.Text.RegularExpressions.Regex.Match(
                                lower,
                                @"^open\s+(.+)$");
                            if (openAliasMatch.Success)
                            {
                                var alias = openAliasMatch.Groups[1].Value.Trim();
                                var st = NotchTaskStore.Load();
                                if (st.SiteAliases.TryGetValue(alias, out var site) && !string.IsNullOrWhiteSpace(site))
                                {
                                    var url = site.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                           || site.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                                        ? site
                                        : $"https://{site}";
                                    try
                                    {
                                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                                        DispatcherQueue.TryEnqueue(() => overlay?.ShowDone($"Opened {alias}"));
                                    }
                                    catch (Exception ex)
                                    {
                                        DispatcherQueue.TryEnqueue(() => overlay?.ShowError($"Failed to open {alias}: {ex.Message}"));
                                    }
                                    continue;
                                }
                            }

                            if (string.Equals(coreMode, "Dictate", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!windowLock.IsSameActiveWindow())
                                {
                                    DispatcherQueue.TryEnqueue(() => overlay?.ShowError("Focus changed — dictation stopped"));
                                    break;
                                }
                                if (DictationFormatter.IsScratchThat(text))
                                {
                                    NativeInput.SendKey("ctrl+z");
                                    DispatcherQueue.TryEnqueue(() => overlay?.ShowDone("Undid last dictation"));
                                    continue;
                                }
                                var notchState = NotchTaskStore.Load();
                                var formatted = DictationFormatter.Format(
                                    text,
                                    notchState.DictationStyle,
                                    notchState.PersonalDictionary,
                                    notchState.Snippets);
                                if (!string.IsNullOrWhiteSpace(formatted))
                                {
                                    NativeInput.SendText(formatted + " ");
                                    var words = formatted.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                                    if (words > 0)
                                    {
                                        notchState.TotalDictatedWords += words;
                                        NotchTaskStore.Save(notchState);
                                    }
                                    DispatcherQueue.TryEnqueue(() => overlay?.ShowDone($"Dictated: {display}"));
                                }
                                continue;
                            }

                            if (string.Equals(coreMode, "Write", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!windowLock.IsSameActiveWindow())
                                {
                                    DispatcherQueue.TryEnqueue(() => overlay?.ShowError("Focus changed — write stopped"));
                                    break;
                                }
                                if (!string.IsNullOrWhiteSpace(text) && _state != null)
                                {
                                    await _state.ExecuteVoiceSegmentAsync(
                                        $"Write or rewrite the selected text directly in the focused app without switching windows: {text}",
                                        cts.Token);
                                }
                                continue;
                            }
                        }

                        var work = RunSignalAsync(signal);
                        if (!work.IsCompleted)
                        {
                            lock (inFlightGate) inFlight.Add(work);
                        }
                        else
                        {
                            await work;
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { StartupLog.Write("stream voice exec", ex); }
                }

                System.Threading.Tasks.Task[] pending;
                lock (inFlightGate)
                {
                    pending = inFlight.Where(t => !t.IsCompleted).ToArray();
                }
                if (pending.Length > 0)
                {
                    if (System.Threading.Volatile.Read(ref cancelRequested) != 0)
                    {
                        // A spoken stop must not stay blocked behind a step
                        // that ignores cancellation; give it a brief grace.
                        try { await System.Threading.Tasks.Task.WhenAny(
                            System.Threading.Tasks.Task.WhenAll(pending),
                            System.Threading.Tasks.Task.Delay(120)); } catch { }
                    }
                    else
                    {
                        try { await System.Threading.Tasks.Task.WhenAll(pending); } catch { }
                    }
                }
            });

            async System.Threading.Tasks.Task RunSignalAsync(VoicePlanSignal signal)
            {
                try
                {
                    if (signal.Kind != VoiceSignalKind.Speculative)
                    {
                        executedVoiceCommand = true;
                    }
                    await _state.SubmitVoiceSignalAsync(signal, cts.Token);
                    if (signal.Kind != VoiceSignalKind.Speculative)
                    {
                        trace.Mark("exec");
                        StartupLog.Note("voice exec done", $"chars={(signal.Text ?? string.Empty).Length}");
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { StartupLog.Write("stream voice exec", ex); }
            }

            var started = Environment.TickCount64;
            var stopReason = "manual";
            while (!_stopRecordingRequested && Environment.TickCount64 - started < 60000 && session.IsRunning)
            {
                // Auto end-of-turn: trailing silence after speech ends the turn
                // without a second keypress; if nobody speaks at all the session
                // gives up after a few seconds. The threshold adapts to the
                // partial transcript (finished vs. still-continuing) and room noise.
                if (session.HasSpeech && session.MsSinceSpeech >= session.EndpointSilenceMs)
                {
                    stopReason = "silence";
                    break;
                }
                if (!session.HasSpeech && session.MsSinceSpeech >= StreamingVoiceSession.NoSpeechAutoStopMs)
                {
                    stopReason = "no-speech";
                    break;
                }

                var level = session.Level;
                DispatcherQueue.TryEnqueue(() => overlay?.SetLevel(level));
                await System.Threading.Tasks.Task.Delay(40);
            }
            if (System.Threading.Volatile.Read(ref cancelRequested) != 0)
            {
                stopReason = "cancel";
            }
            else if (stopReason == "manual" && !session.IsRunning)
            {
                stopReason = session.EndedReason == "mic-lost" ? "mic-lost" : "session-ended";
            }
            if (stopReason == "manual" && Environment.TickCount64 - started >= 60000) stopReason = "cap";
            StartupLog.Note("voice", $"loop exit reason={stopReason} heard={session.HasSpeech}");

            if (stopReason == "session-ended" && !session.HeardSpeech)
            {
                // The recognizer ended before any speech (for example the
                // speech service was denied microphone access): fall back to
                // the batch record-and-transcribe pipeline instead of doing
                // nothing at all.
                await session.StopAsync();
                queue.Writer.TryComplete();
                StartupLog.Note("voice", "streaming ended early; falling back to batch");
                return false;
            }

            if (stopReason == "cancel")
            {
                // The stop path already aborted recognition and cancelled the
                // plan/scheduler; close immediately without a final flush.
                trace.Mark("cancel");
                queue.Writer.TryComplete();
                try { await System.Threading.Tasks.Task.WhenAny(pump, System.Threading.Tasks.Task.Delay(150)); } catch { }
                cts.Cancel();
            }
            else
            {
                // Graceful stop: finalize the phrase being spoken (it still fires),
                // then let queued commands finish before closing the pill. Await
                // it: the local Whisper final pass can take seconds on a CPU and a
                // blocking Stop() froze this handler (and the pill) with it.
                await session.StopAsync();
                trace.Mark("stop");
                queue.Writer.TryComplete();
                try { await System.Threading.Tasks.Task.WhenAny(pump, System.Threading.Tasks.Task.Delay(4000)); } catch { }
                cts.Cancel();
            }

            if (stopReason == "mic-lost")
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _buddyText.Text = Loc.Get("commandbox.micDisconnected");
                    overlay?.ShowError(Loc.Get("commandbox.micDisconnected"));
                });
                await System.Threading.Tasks.Task.Delay(1500);
            }
            else if (!executedVoiceCommand && (stopReason is "no-speech" or "session-ended" or "silence") && !session.HeardSpeech)
            {
                var hadInput = session.MicHeardSignal;
                var device = session.DeviceName;
                var detail = hadInput
                    ? Loc.Format("commandbox.noSpeechDevice", device)
                    : Loc.Format("commandbox.noSoundDevice", device);
                DispatcherQueue.TryEnqueue(() =>
                {
                    _buddyText.Text = detail;
                    overlay?.ShowError(hadInput
                        ? Loc.Get("commandbox.heardNoWords")
                        : Loc.Get("commandbox.didntHear"));
                });
                await System.Threading.Tasks.Task.Delay(1200);
            }
            else if (stopReason == "cancel")
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _buddyText.Text = "Stopped";
                    overlay?.ShowDone("Stopped");
                });
                await System.Threading.Tasks.Task.Delay(40);
            }
            else
            {
                await System.Threading.Tasks.Task.Delay(180);
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                if (executedVoiceCommand && stopReason != "cancel" && stopReason != "mic-lost")
                {
                    // Keep the notch alive while the command/brain reply completes;
                    // ShowDone/ShowAnswer/ShowError own the linger and retract lifecycle.
                    if (overlay != null && !overlay.IsClosed && overlay.CurrentState == HudState.Listening)
                    {
                        overlay.ShowThinking(Loc.Get("commandbox.working"));
                    }
                }
                else
                {
                    try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                }
            });
            return true;
        }
        finally
        {
            try { session?.Dispose(); } catch { }
            try { cts.Dispose(); } catch { }
            trace.Log("voice-stream");
        }
    }

    /// <summary>Record-then-transcribe fallback used when streaming STT is unavailable.</summary>
    private async Task RunBatchVoiceAsync(VoiceOverlayWindow? overlay)
    {
        var trace = LatencyTrace.Begin("voice");
        StreamingMicCapture? recorder = null;
        System.IDisposable? warmSubscription = null;
        var fallbackPcm = new System.IO.MemoryStream();
        try
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _state?.PlayCue("listening");
                _buddyText.Text = Loc.Get("commandbox.listening");
                _inputBox.PlaceholderText = Loc.Get("commandbox.speakNow");
                overlay?.ShowListening();
            });

            // Device-aware, wall-clock-corrected capture (16 kHz mono PCM16).
            var vad = new VoiceActivityDetector
            {
                SilenceStopMs = 1200,
                StartTimeoutMs = 6000,
                MaxDurationMs = 15000,
                MinSpeechMs = 100,
                MinThreshold = 0.07,
                NoiseMargin = 0.06,
                MaxThreshold = 0.35,
                InitialNoiseFloor = 0.02,
            };
            var batchPeak = 0.0;
            var batchHeardSignal = false;
            void OnChunk(byte[]? chunk)
            {
                if (chunk == null || chunk.Length == 0) return;
                var level = AudioLevel.LevelPcm16(chunk);
                var frameMs = (int)Math.Round(chunk.Length / 2 * 1000.0 / StreamingMicCapture.SampleRate);
                if (frameMs <= 0) frameMs = 80;
                lock (fallbackPcm)
                {
                    if (level > batchPeak) batchPeak = level;
                    if (level > 0.015) batchHeardSignal = true;
                    fallbackPcm.Write(chunk, 0, chunk.Length);
                    vad.AddFrame(level, frameMs);
                }
            }

            // Reuse the already-open hot microphone so batch capture never opens
            // a second AudioGraph on a device the warm path is already holding.
            if (WarmMic.IsActive)
            {
                warmSubscription = WarmMic.Subscribe(OnChunk, replay: true);
                StartupLog.Note("voice batch", $"mic warm device='{WarmMic.DeviceName}'");
                trace.Mark("mic");
            }
            else
            {
                recorder = new StreamingMicCapture();
                recorder.ChunkReady += OnChunk;
                if (!await recorder.StartAsync())
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                        try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                        _buddyText.Text = Loc.Get("commandbox.micUnavailable");
                    });
                    return;
                }
                StartupLog.Note("voice batch", $"mic fresh device='{recorder.DeviceName}'");
                trace.Mark("mic");
            }

            var batchStarted = Environment.TickCount64;
            var frameIndex = 0;
            while (!_stopRecordingRequested && Environment.TickCount64 - batchStarted < 15050)
            {
                VadState vadState;
                lock (fallbackPcm) vadState = vad.State;
                if (vadState == VadState.Done) break;

                if (frameIndex % 2 == 0)
                {
                    var level = WarmMic.IsActive ? WarmMic.Level : (recorder?.Level ?? 0);
                    DispatcherQueue.TryEnqueue(() => overlay?.SetLevel(level));
                }
                frameIndex++;
                await System.Threading.Tasks.Task.Delay(80);
            }

            byte[] pcmSnapshot;
            bool vadHeard;
            string vadStop;
            bool heardSignal;
            double peak;
            lock (fallbackPcm)
            {
                pcmSnapshot = fallbackPcm.ToArray();
                vadHeard = vad.HasSpeech;
                vadStop = vad.StopReason;
                heardSignal = batchHeardSignal;
                peak = batchPeak;
            }
            var wavBytes = VoiceWav.FromPcm16(
                pcmSnapshot,
                StreamingMicCapture.SampleRate,
                StreamingMicCapture.Channels);
            try { warmSubscription?.Dispose(); } catch { }
            warmSubscription = null;
            if (recorder != null)
            {
                recorder.Stop();
                recorder.Dispose();
                recorder = null;
            }
            trace.Mark("record");
            StartupLog.Note("voice batch",
                $"vadHeard={vadHeard} stop='{vadStop}' signal={heardSignal} peak={peak:F3} pcmBytes={pcmSnapshot.Length}");

            if (!BatchVoiceGate.ShouldTranscribe(
                    wavBytes.Length, vadHeard, vadStop, heardSignal, _stopRecordingRequested))
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                    try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                    _buddyText.Text = Loc.Get("commandbox.didntCatch");
                });
                return;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                _buddyText.Text = Loc.Get("commandbox.transcribing");
                overlay?.ShowThinking(Loc.Get("commandbox.transcribing"));
            });

            var apiKey = CredentialManager.Read("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
            var activeEndpoint = _state?.CurrentModelEndpoint();
            var geminiActive = activeEndpoint == null || activeEndpoint.Protocol == ModelProtocol.Gemini;
            var hasKey = (geminiActive && !string.IsNullOrWhiteSpace(apiKey)) || (_state?.HasUsableModel() ?? false);

            // Local-first: transcribe on this PC in-process (no cloud round trip).
            LocalTranscript local;
            try { local = await LocalSpeech.TranscribeAsync(wavBytes); }
            catch { local = new LocalTranscript { Source = "error" }; }
            trace.Mark("stt");
            StartupLog.Note("voice stt",
                $"source={local.Source} ok={local.Ok} chars={local.Text.Length} conf={local.Confidence:F2}");

            var transcript = local.Text;
            var useLocalText = LocalSpeech.ShouldUseTranscript(local, hasKey, preferLocalOnly: !geminiActive);

            if (useLocalText)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                    _buddyText.Text = transcript;
                    try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                    _state?.Ask(transcript);
                });
                trace.Mark("route");
                trace.Log("voice-local");
                return;
            }

            if (hasKey && geminiActive)
            {
                // Local STT was unsure: fall back to the single-call audio
                // pipeline (Gemini transcribes and acts in one request).
                DispatcherQueue.TryEnqueue(() =>
                {
                    _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                    _buddyText.Text = Loc.Get("commandbox.working");
                    try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                    _state?.AskVoice(wavBytes);
                });
                trace.Mark("fallback");
                trace.Log("voice-fallback");
                return;
            }

            if (geminiActive && !string.IsNullOrWhiteSpace(transcript))
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                    try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                    _state?.Ask(transcript);
                });
                trace.Log("voice-local");
                return;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                _buddyText.Text = Loc.Get("commandbox.didntCatch");
            });
        }
        catch (Exception ex)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                try { overlay?.CloseSmoothly(onlyIfNotAnswer: true); } catch { }
                _inputBox.PlaceholderText = Loc.Get("commandbox.placeholder");
                _buddyText.Text = Loc.Format("commandbox.micError", ex.Message);
            });
        }
        finally
        {
            try { warmSubscription?.Dispose(); } catch { }
            try { recorder?.Dispose(); } catch { }
        }
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        SendCommand();
    }

    private void SendCommand()
    {
        var text = _inputBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        _inputBox.Text = "";
        _state.Ask(text);
    }

    private void CycleApprovalMode()
    {
        _state.ApprovalMode = _state.ApprovalMode switch
        {
            "smart" => "every",
            "every" => "never",
            _ => "smart"
        };
        UpdateUI();
    }

    /// <summary>Hides the box, lets the user circle an area on screen, then stores it as one-shot context.</summary>
    private void PickCircleRegion()
    {
        this.HideWindow();
        var lasso = new CircleLassoWindow(rect =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                this.ShowWindow();
                Activate();
                if (rect is { Width: > 0, Height: > 0 } r)
                {
                    _state.SetSelectedRegion(r);
                }
                UpdateUI();
            });
        });
        lasso.Activate();
    }

    /// <summary>Hides the box, lets the user drag a region, then stores it as one-shot context.</summary>
    private void PickRegion()
    {
        this.HideWindow();
        var picker = new RegionPickerWindow(rect =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                this.ShowWindow();
                Activate();
                if (rect is { Width: > 0, Height: > 0 } r)
                {
                    _state.SetSelectedRegion(r);
                }
                UpdateUI();
            });
        });
        picker.Activate();
    }

    /// <summary>Picks an image file and attaches it as one-shot reference context.</summary>
    private async System.Threading.Tasks.Task PickReferenceAsync()
    {
        try
        {
            var picker = new global::Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            const long maxBytes = 8_000_000;
            var info = new System.IO.FileInfo(file.Path);
            if (info.Length > maxBytes)
            {
                _buddyText.Text = Loc.Get("commandbox.imageTooLarge");
                return;
            }

            var bytes = await System.IO.File.ReadAllBytesAsync(file.Path);
            var base64 = Convert.ToBase64String(bytes);
            _state.SetPendingReferenceImage(base64, file.Name);
            UpdateUI();
        }
        catch (Exception ex)
        {
            _buddyText.Text = Loc.Format("commandbox.attachFailed", ex.Message);
        }
    }
}

public class StatusToStringConverter : Microsoft.UI.Xaml.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value switch
        {
            ConnectionStatus.Off => Loc.Get("commandbox.notConnected"),
            ConnectionStatus.Connecting => Loc.Get("commandbox.connecting"),
            ConnectionStatus.Connected => Loc.Get("commandbox.connected"),
            ConnectionStatus.Unreachable => Loc.Get("commandbox.connectionLost"),
            _ => Loc.Get("commandbox.unknown")
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();
}
