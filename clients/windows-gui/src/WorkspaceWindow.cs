using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace VoxClick.Windows.UI;

/// <summary>
/// Unified split workspace: a collapsible navigation sidebar, a conversation
/// stream with a bottom composer, and a resizable right pane hosting either the
/// document viewer or the live lesson stage side-by-side. Pane sizes and
/// visibility persist to <c>&lt;data_dir&gt;/workspace-layout.json</c>.
/// </summary>
public sealed class WorkspaceWindow : Window
{
    public static WorkspaceWindow? Instance { get; private set; }

    /// <summary>Raised when the user sends a prompt from the workspace composer.</summary>
    public event Action<string>? PromptSubmitted;
    public event Action<string, IReadOnlyList<string>>? JobSubmitted;

    internal sealed class WorkspaceLayout
    {
        public double SidebarWidth { get; set; } = 240;
        public double DocumentWidth { get; set; } = 520;
        public bool SidebarOpen { get; set; } = true;
        public bool RightPaneOpen { get; set; } = true;
    }

    private const double MinSidebarWidth = 180;
    private const double MaxSidebarWidth = 380;
    private const double MinDocumentWidth = 320;
    private const double MaxDocumentWidth = 760;
    private const double SplitterWidth = 4;

    private readonly string _layoutPath = Path.Combine(AppPaths.DataDirectory, "workspace-layout.json");

    private double _sidebarWidth = 240;
    private double _documentWidth = 520;
    private bool _sidebarOpen = true;
    private bool _rightPaneOpen = true;

    private readonly ColumnDefinition _sidebarColumn = new();
    private readonly ColumnDefinition _sidebarSplitterColumn = new();
    private readonly ColumnDefinition _centerColumn = new();
    private readonly ColumnDefinition _rightSplitterColumn = new();
    private readonly ColumnDefinition _rightColumn = new();

    private readonly Grid _mainGrid;
    private readonly Border _sidebarPane;
    private readonly Border _sidebarSplitter;
    private readonly Grid _rightPane;
    private readonly Border _rightSplitter;
    private readonly StackPanel _sidebarItems = new() { Spacing = 4 };
    private readonly StackPanel _messages = new() { Spacing = 10 };
    private readonly ScrollViewer _conversationScroll;
    private readonly TextBox _input;
    private readonly List<string> _attachedFiles = new();
    private readonly StackPanel _attachmentStrip = new() { Orientation = Orientation.Horizontal, Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly TextBlock _rightPaneTitle;
    private readonly TextBlock _rightPlaceholder;

    private readonly DocumentViewerPanel _documentPanel;
    private readonly LessonStagePanel _lessonPanel;
    private readonly StackPanel _slashMenu = new() { Orientation = Orientation.Horizontal, Spacing = 6, Visibility = Visibility.Collapsed };
    private Border? _activeJobChip;
    private StackPanel? _activeJobSteps;
    private TextBlock? _activeJobElapsed;
    private DispatcherTimer? _activeJobTimer;
    private DateTimeOffset _activeJobStart;

    private bool _draggingSidebar;
    private bool _draggingRight;
    private double _dragStartX;
    private double _dragStartWidth;

    private WorkspaceWindow()
    {
        LoadLayout();

        UiKit.ConfigureWindow(
            this,
            "VoxClick — Workspace",
            1320,
            820,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        // --- Top bar -----------------------------------------------------
        var sidebarToggle = UiKit.IconButton(AppIconKind.ChevronLeft, "Toggle sidebar", ToggleSidebar);
        var rightToggle = UiKit.IconButton(AppIconKind.ChevronRight, "Toggle right pane", ToggleRightPane);
        var refreshSidebar = UiKit.IconButton(AppIconKind.Refresh, "Refresh sidebar", RefreshSidebar);

        var topTitle = UiKit.Text("Workspace", UiTextStyle.Section);
        topTitle.VerticalAlignment = VerticalAlignment.Center;

        var topBarGrid = new Grid
        {
            Padding = new Thickness(10, 6, 10, 6),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(sidebarToggle, 0);
        Grid.SetColumn(topTitle, 1);
        Grid.SetColumn(rightToggle, 2);
        Grid.SetColumn(refreshSidebar, 3);
        topBarGrid.Children.Add(sidebarToggle);
        topBarGrid.Children.Add(topTitle);
        topBarGrid.Children.Add(rightToggle);
        topBarGrid.Children.Add(refreshSidebar);

        var topBar = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid,
        };

        // --- Left sidebar ------------------------------------------------
        var sidebarHeader = new Grid
        {
            Padding = new Thickness(14, 10, 8, 6),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        var sidebarHeading = UiKit.Text("Library", UiTextStyle.CardTitle);
        sidebarHeading.VerticalAlignment = VerticalAlignment.Center;
        var sidebarRefresh = UiKit.IconButton(AppIconKind.Refresh, "Refresh sidebar", RefreshSidebar);
        Grid.SetColumn(sidebarHeading, 0);
        Grid.SetColumn(sidebarRefresh, 1);
        sidebarHeader.Children.Add(sidebarHeading);
        sidebarHeader.Children.Add(sidebarRefresh);

        var sidebarScroll = new ScrollViewer
        {
            Content = _sidebarItems,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(8, 0, 8, 12),
        };

        var sidebarLayout = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        Grid.SetRow(sidebarHeader, 0);
        Grid.SetRow(sidebarScroll, 1);
        sidebarLayout.Children.Add(sidebarHeader);
        sidebarLayout.Children.Add(sidebarScroll);

        _sidebarPane = new Border
        {
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sidebarLayout,
        };

        _sidebarSplitter = CreateSplitter();
        _sidebarSplitter.PointerPressed += SidebarSplitter_PointerPressed;
        _sidebarSplitter.PointerMoved += SidebarSplitter_PointerMoved;
        _sidebarSplitter.PointerReleased += SidebarSplitter_PointerReleased;
        _sidebarSplitter.PointerCaptureLost += SidebarSplitter_PointerCaptureLost;

        // --- Center conversation stream ---------------------------------
        var conversationHeader = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 10, 18, 10),
            Child = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    UiKit.Text("Conversation", UiTextStyle.CardTitle),
                    UiKit.Text("Unified workspace stream", UiTextStyle.Meta),
                },
            },
        };

        _conversationScroll = new ScrollViewer
        {
            Content = _messages,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(18, 14, 18, 18),
        };

        _input = new TextBox
        {
            PlaceholderText = "Ask VoxClick… (type / for commands)",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 44,
            MaxHeight = 140,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _input.KeyDown += Input_KeyDown;
        _input.TextChanged += (_, _) => UpdateSlashMenu();
        BuildSlashMenu();

        var micButton = UiKit.IconButton(AppIconKind.Mic, "Voice input");
        var attachButton = UiKit.IconButton(AppIconKind.Plus, "Attach PDF, Excel, or text file");
        attachButton.Click += (_, _) => _ = AttachFileAsync();
        var sendButton = UiKit.SecondaryButton("Send", SendCurrentPrompt, AppIconKind.Send);

        var composerRow = new Grid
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
        Grid.SetColumn(micButton, 0);
        Grid.SetColumn(attachButton, 1);
        Grid.SetColumn(_input, 2);
        Grid.SetColumn(sendButton, 3);
        composerRow.Children.Add(micButton);
        composerRow.Children.Add(attachButton);
        composerRow.Children.Add(_input);
        composerRow.Children.Add(sendButton);

        var composerStack = new StackPanel { Spacing = 8 };
        composerStack.Children.Add(_slashMenu);
        composerStack.Children.Add(_attachmentStrip);
        composerStack.Children.Add(composerRow);

        var composer = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 10, 14, 12),
            Child = composerStack,
        };

        var centerPane = new Grid
        {
            Background = UiKit.Brush("AppCanvasBrush"),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        Grid.SetRow(conversationHeader, 0);
        Grid.SetRow(_conversationScroll, 1);
        Grid.SetRow(composer, 2);
        centerPane.Children.Add(conversationHeader);
        centerPane.Children.Add(_conversationScroll);
        centerPane.Children.Add(composer);

        // --- Right pane --------------------------------------------------
        _rightPaneTitle = UiKit.Text("Workspace pane", UiTextStyle.CardTitle);
        _rightPaneTitle.VerticalAlignment = VerticalAlignment.Center;

        var rightClose = UiKit.GhostButton("Close", CloseActive);
        var rightHeader = new Grid
        {
            Padding = new Thickness(14, 8, 10, 8),
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(_rightPaneTitle, 0);
        Grid.SetColumn(rightClose, 1);
        rightHeader.Children.Add(_rightPaneTitle);
        rightHeader.Children.Add(rightClose);

        _documentPanel = new DocumentViewerPanel();
        _documentPanel.Visibility = Visibility.Collapsed;
        _documentPanel.TitleChanged += t => _rightPaneTitle.Text = t;

        _lessonPanel = new LessonStagePanel();
        _lessonPanel.Visibility = Visibility.Collapsed;
        _lessonPanel.TitleChanged += t => _rightPaneTitle.Text = t;

        _rightPlaceholder = UiKit.Text("Open a document or start a lesson to see it beside the chat.", UiTextStyle.Secondary, wrap: true);
        _rightPlaceholder.HorizontalAlignment = HorizontalAlignment.Center;
        _rightPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        _rightPlaceholder.TextAlignment = TextAlignment.Center;

        var rightContentHost = new Grid
        {
            Background = UiKit.Brush("AppCanvasBrush"),
        };
        rightContentHost.Children.Add(_rightPlaceholder);
        rightContentHost.Children.Add(_documentPanel);
        rightContentHost.Children.Add(_lessonPanel);

        _rightPane = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        Grid.SetRow(rightHeader, 0);
        Grid.SetRow(rightContentHost, 1);
        _rightPane.Children.Add(rightHeader);
        _rightPane.Children.Add(rightContentHost);

        _rightSplitter = CreateSplitter();
        _rightSplitter.PointerPressed += RightSplitter_PointerPressed;
        _rightSplitter.PointerMoved += RightSplitter_PointerMoved;
        _rightSplitter.PointerReleased += RightSplitter_PointerReleased;
        _rightSplitter.PointerCaptureLost += RightSplitter_PointerCaptureLost;

        // --- Main three-pane grid ---------------------------------------
        _mainGrid = new Grid
        {
            Background = UiKit.Brush("AppCanvasBrush"),
            ColumnDefinitions =
            {
                _sidebarColumn,
                _sidebarSplitterColumn,
                _centerColumn,
                _rightSplitterColumn,
                _rightColumn,
            },
        };
        Grid.SetColumn(_sidebarPane, 0);
        Grid.SetColumn(_sidebarSplitter, 1);
        Grid.SetColumn(centerPane, 2);
        Grid.SetColumn(_rightSplitter, 3);
        Grid.SetColumn(_rightPane, 4);
        _mainGrid.Children.Add(_sidebarPane);
        _mainGrid.Children.Add(_sidebarSplitter);
        _mainGrid.Children.Add(centerPane);
        _mainGrid.Children.Add(_rightSplitter);
        _mainGrid.Children.Add(_rightPane);

        var root = new Grid
        {
            Background = UiKit.Brush("AppCanvasBrush"),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(_mainGrid, 1);
        root.Children.Add(topBar);
        root.Children.Add(_mainGrid);

        UiKit.ApplyControlResources(root);
        UiKit.AddEscapeAccelerator(root, CloseActive);
        Content = root;

        ApplyLayout();
        RefreshSidebar();
        AppendMessage("VoxClick", "Workspace ready. Ask a question, open a document, or start a lesson.");

        Closed += (_, _) =>
        {
            SaveLayoutNow();
            _documentPanel.StopWatching();
            _lessonPanel.Close();
            if (ReferenceEquals(Instance, this)) Instance = null;
        };
    }

    // --- Public API ------------------------------------------------------

    /// <summary>
    /// Appends a chat message to the conversation stream. Safe to call from any
    /// thread; marshals to the UI thread. Returns false when the window is gone.
    /// </summary>
    public bool AppendMessage(string role, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => AppendMessage(role, text));
            return true;
        }
        AppendMessageCore(role, text);
        return true;
    }

    /// <summary>
    /// Renders a <c>result.card</c> payload as an inline card in the stream.
    /// Safe to call from any thread.</summary>
    public void AddResultCard(JsonElement data)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => AddResultCard(data));
            return;
        }

        string answer = "";
        var artifacts = new List<string>();
        var nextActions = new List<string>();
        try
        {
            if (data.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String)
                answer = a.GetString() ?? "";
            if (data.TryGetProperty("artifacts", out var art) && art.ValueKind == JsonValueKind.Array)
                foreach (var it in art.EnumerateArray())
                {
                    var s = it.ValueKind == JsonValueKind.String ? it.GetString() : it.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) artifacts.Add(s!);
                }
            if (data.TryGetProperty("next_actions", out var na) && na.ValueKind == JsonValueKind.Array)
                foreach (var it in na.EnumerateArray())
                {
                    var s = it.ValueKind == JsonValueKind.String ? it.GetString() : it.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) nextActions.Add(s!);
                }
        }
        catch
        {
            // Malformed card: fall back to a plain bubble below.
        }

        StopActiveJobTimer();
        var existingArtifacts = artifacts.Where(IsExistingFile).ToList();
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(UiKit.ChangeSummaryCard(answer, existingArtifacts, OpenDocument));
        foreach (var path in artifacts.Where(p => !IsExistingFile(p)))
            body.Children.Add(UiKit.Text(path, UiTextStyle.Caption, wrap: true));

        if (nextActions.Count > 0)
        {
            body.Children.Add(UiKit.Text("Next", UiTextStyle.Caption));
            var nextRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var action in nextActions.Take(3))
            {
                var label = action;
                var button = UiKit.SecondaryButton(label, () =>
                {
                    _input.Text = label;
                    SendCurrentPrompt();
                });
                button.Padding = new Thickness(10, 4, 10, 4);
                nextRow.Children.Add(button);
            }
            body.Children.Add(nextRow);
        }

        if (_activeJobChip is { } activeChip)
        {
            activeChip.Background = UiKit.Brush("AppSurfaceRaisedBrush");
            activeChip.BorderBrush = UiKit.Brush("AppAccentBrush");
            activeChip.Child = body;
            _activeJobChip = null;
            _activeJobSteps = null;
            _activeJobElapsed = null;
        }
        else
        {
            var card = new Border
            {
                Background = UiKit.Brush("AppSurfaceRaisedBrush"),
                BorderBrush = UiKit.Brush("AppAccentBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(UiTokens.RadiusLarge),
                Padding = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxWidth = 640,
                Child = body,
            };
            _messages.Children.Add(card);
        }
        ScrollStreamToBottom();
    }

    /// <summary>Appends a live tool-call card to the active running job tracker.</summary>
    public void AppendJobStep(string toolName, string detail, UiStatusTone tone = UiStatusTone.Neutral, string? durationLabel = null)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => AppendJobStep(toolName, detail, tone, durationLabel));
            return;
        }
        if (_activeJobSteps == null) return;
        _activeJobSteps.Children.Add(UiKit.ToolCallCard(toolName, detail, tone, durationLabel));
        ScrollStreamToBottom();
    }

    /// <summary>Updates the active running job chip in place if the job fails.</summary>
    public void FailActiveJob(string error)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => FailActiveJob(error));
            return;
        }

        StopActiveJobTimer();
        if (_activeJobChip is { } activeChip)
        {
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(UiKit.PhasePill("Job failed", UiStatusTone.Error));
            body.Children.Add(UiKit.Text(string.IsNullOrWhiteSpace(error) ? "Autonomous job failed." : error, UiTextStyle.Body, wrap: true));
            activeChip.BorderBrush = UiKit.Brush("AppDangerBrush");
            activeChip.Child = body;
            _activeJobChip = null;
            _activeJobSteps = null;
            _activeJobElapsed = null;
            ScrollStreamToBottom();
            return;
        }

        AppendMessage("VoxClick", error);
    }

    private static bool IsExistingFile(string path)
    {
        try { return File.Exists(path); } catch { return false; }
    }

    /// <summary>Shows the single workspace window, creating it on first use.</summary>
    public static WorkspaceWindow EnsureShown()
    {
        if (Instance == null)
        {
            Instance = new WorkspaceWindow();
        }

        try { Instance.Activate(); } catch { }
        return Instance;
    }

    /// <summary>
    /// Loads a file into the right-pane document viewer. Uses the brain's
    /// structured document CLI and falls back to plain text preview.
    /// </summary>
    public async void OpenDocument(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OpenDocument(path));
            return;
        }

        var fullPath = path.Trim().Trim('"');
        if (!File.Exists(fullPath))
        {
            AppendMessage("VoxClick", $"Could not find document: {fullPath}");
            return;
        }

        var name = Path.GetFileName(fullPath);
        ShowDocumentPane(name);

        BrainCli.Result? res = null;
        try
        {
            res = await BrainCli.RunAsync("document", fullPath, "--structured", "--json");
        }
        catch
        {
            // Fall through to the plain-text preview below.
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (res != null && res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout))
            {
                try
                {
                    _documentPanel.LoadStructuredJson(res.Stdout, fullPath);
                    return;
                }
                catch
                {
                    // Malformed structured payload: use plain text instead.
                }
            }

            try
            {
                _documentPanel.LoadText(name, File.ReadAllText(fullPath));
            }
            catch (Exception ex)
            {
                _documentPanel.LoadText(name, $"Unable to preview file: {ex.Message}");
            }
        });
    }

    /// <summary>Loads a live lesson URL into the right-pane stage panel.</summary>
    public void OpenLesson(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OpenLesson(url, title));
            return;
        }

        ShowLessonPane(title);
        _lessonPanel.LoadUrl(url, title);
    }

    /// <summary>Hides the active right-pane surface and closes the right pane.</summary>
    public void CloseActive()
    {
        try { _documentPanel.StopWatching(); } catch { }
        _documentPanel.Visibility = Visibility.Collapsed;
        _lessonPanel.Visibility = Visibility.Collapsed;
        _rightPlaceholder.Visibility = Visibility.Visible;
        _rightPaneTitle.Text = "Workspace pane";
        _rightPaneOpen = false;
        ApplyLayout();
        ScheduleSaveLayout();
    }

    // --- Pane management -------------------------------------------------

    private Border CreateSplitter()
    {
        return new Border
        {
            Background = UiKit.Brush("AppBorderSubtleBrush"),
            Width = SplitterWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ManipulationMode = Microsoft.UI.Xaml.Input.ManipulationModes.None,
        };
    }

    private void ToggleSidebar()
    {
        _sidebarOpen = !_sidebarOpen;
        ApplyLayout();
        ScheduleSaveLayout();
    }

    private void ToggleRightPane()
    {
        _rightPaneOpen = !_rightPaneOpen;
        ApplyLayout();
        ScheduleSaveLayout();
    }

    private void EnsureRightPaneOpen()
    {
        if (!_rightPaneOpen)
        {
            _rightPaneOpen = true;
            ApplyLayout();
            ScheduleSaveLayout();
        }
    }

    private void ShowDocumentPane(string title)
    {
        _documentPanel.Visibility = Visibility.Visible;
        _lessonPanel.Visibility = Visibility.Collapsed;
        _rightPlaceholder.Visibility = Visibility.Collapsed;
        _rightPaneTitle.Text = string.IsNullOrWhiteSpace(title) ? "Document" : title;
        EnsureRightPaneOpen();
    }

    private void ShowLessonPane(string title)
    {
        _lessonPanel.Visibility = Visibility.Visible;
        _documentPanel.Visibility = Visibility.Collapsed;
        _documentPanel.StopWatching();
        _rightPlaceholder.Visibility = Visibility.Collapsed;
        _rightPaneTitle.Text = string.IsNullOrWhiteSpace(title) ? "Lesson" : title;
        EnsureRightPaneOpen();
    }

    private void ApplyLayout()
    {
        _sidebarWidth = Clamp(_sidebarWidth, MinSidebarWidth, MaxSidebarWidth);
        _documentWidth = Clamp(_documentWidth, MinDocumentWidth, MaxDocumentWidth);

        _sidebarColumn.Width = _sidebarOpen ? new GridLength(_sidebarWidth) : new GridLength(0);
        _sidebarPane.Visibility = _sidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        _sidebarSplitterColumn.Width = _sidebarOpen ? new GridLength(SplitterWidth) : new GridLength(0);
        _sidebarSplitter.Visibility = _sidebarOpen ? Visibility.Visible : Visibility.Collapsed;

        _centerColumn.Width = new GridLength(1, GridUnitType.Star);

        _rightSplitterColumn.Width = _rightPaneOpen ? new GridLength(SplitterWidth) : new GridLength(0);
        _rightSplitter.Visibility = _rightPaneOpen ? Visibility.Visible : Visibility.Collapsed;
        _rightColumn.Width = _rightPaneOpen ? new GridLength(_documentWidth) : new GridLength(0);
        _rightPane.Visibility = _rightPaneOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- Splitter dragging ----------------------------------------------

    private void SidebarSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement el) return;
        _draggingSidebar = true;
        _dragStartX = e.GetCurrentPoint(_mainGrid).Position.X;
        _dragStartWidth = _sidebarWidth;
        el.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void SidebarSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingSidebar) return;
        var x = e.GetCurrentPoint(_mainGrid).Position.X;
        _sidebarWidth = Clamp(_dragStartWidth + (x - _dragStartX), MinSidebarWidth, MaxSidebarWidth);
        ApplyLayout();
        e.Handled = true;
    }

    private void SidebarSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingSidebar) return;
        _draggingSidebar = false;
        if (sender is UIElement el) el.ReleasePointerCapture(e.Pointer);
        ScheduleSaveLayout();
        e.Handled = true;
    }

    private void SidebarSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingSidebar) return;
        _draggingSidebar = false;
        ScheduleSaveLayout();
    }

    private void RightSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement el) return;
        _draggingRight = true;
        _dragStartX = e.GetCurrentPoint(_mainGrid).Position.X;
        _dragStartWidth = _documentWidth;
        el.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void RightSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingRight) return;
        var x = e.GetCurrentPoint(_mainGrid).Position.X;
        _documentWidth = Clamp(_dragStartWidth - (x - _dragStartX), MinDocumentWidth, MaxDocumentWidth);
        ApplyLayout();
        e.Handled = true;
    }

    private void RightSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingRight) return;
        _draggingRight = false;
        if (sender is UIElement el) el.ReleasePointerCapture(e.Pointer);
        ScheduleSaveLayout();
        e.Handled = true;
    }

    private void RightSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingRight) return;
        _draggingRight = false;
        ScheduleSaveLayout();
    }

    // --- Conversation stream ---------------------------------------------

    private void Input_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        SendCurrentPrompt();
    }

    private async System.Threading.Tasks.Task AttachFileAsync()
    {
        try
        {
            var picker = new global::Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null || string.IsNullOrWhiteSpace(file.Path)) return;
            if (!_attachedFiles.Contains(file.Path, StringComparer.OrdinalIgnoreCase))
            {
                _attachedFiles.Add(file.Path);
                RefreshAttachmentStrip();
            }
        }
        catch
        {
            AppendMessage("VoxClick", "Could not open file picker.");
        }
    }

    private void RefreshAttachmentStrip()
    {
        _attachmentStrip.Children.Clear();
        _attachmentStrip.Visibility = _attachedFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var path in _attachedFiles.ToList())
        {
            var captured = path;
            var chip = new Button
            {
                Content = $"{Path.GetFileName(captured)} ×",
                Padding = new Thickness(8, 3, 8, 3),
            };
            chip.Click += (_, _) =>
            {
                _attachedFiles.Remove(captured);
                RefreshAttachmentStrip();
            };
            _attachmentStrip.Children.Add(chip);
        }
    }

    private static bool LooksLikeAutonomousJob(string text, int attachmentCount)
    {
        if (attachmentCount > 0) return true;
        if (text.StartsWith("job:", StringComparison.OrdinalIgnoreCase)) return true;
        return System.Text.RegularExpressions.Regex.IsMatch(
            text,
            @"\b(?:excel|xlsx|spreadsheet|csv|pdf report|generate report|find \d+ jobs|research report)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private void SendCurrentPrompt()
    {
        var text = _input.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        var attached = _attachedFiles.ToList();
        _attachedFiles.Clear();
        RefreshAttachmentStrip();
        _input.Text = string.Empty;

        var display = attached.Count > 0
            ? $"{text}\n[Attached: {string.Join(", ", attached.Select(Path.GetFileName))}]"
            : text;
        AppendMessage("You", display);

        if (LooksLikeAutonomousJob(text, attached.Count) && JobSubmitted != null)
        {
            var cleanGoal = text.StartsWith("job:", StringComparison.OrdinalIgnoreCase) ? text[4..].Trim() : text;
            ShowRunningJobChip(cleanGoal);
            try
            {
                JobSubmitted.Invoke(cleanGoal, attached);
            }
            catch { }
            return;
        }

        try
        {
            PromptSubmitted?.Invoke(text);
        }
        catch
        {
            // A subscriber failure must not break the workspace UI.
        }
    }

    private void AppendMessageCore(string role, string text)
    {
        var isUser = string.Equals(role, "You", StringComparison.OrdinalIgnoreCase);
        var bubble = new Border
        {
            Background = UiKit.Brush(isUser ? "AppSurfaceRaisedBrush" : "AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 640,
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    UiKit.Text(role, UiTextStyle.Caption),
                    UiKit.Text(text, UiTextStyle.Body, wrap: true),
                },
            },
        };
        _messages.Children.Add(bubble);
        ScrollStreamToBottom();
    }

    private void ShowRunningJobChip(string goal)
    {
        StopActiveJobTimer();
        var shortGoal = goal.Length > 80 ? goal[..77] + "…" : goal;
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ring = new ProgressRing { IsActive = true, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(ring, 0);
        header.Children.Add(ring);

        var goalText = UiKit.Text($"Running: {shortGoal}", UiTextStyle.BodyStrong, wrap: true);
        Grid.SetColumn(goalText, 1);
        header.Children.Add(goalText);

        _activeJobElapsed = UiKit.Text("0s", UiTextStyle.MonoSmall);
        _activeJobElapsed.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_activeJobElapsed, 2);
        header.Children.Add(_activeJobElapsed);

        _activeJobSteps = new StackPanel { Spacing = 6 };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(header);
        body.Children.Add(UiKit.PhasePill("Autonomous job in progress", UiStatusTone.Pending));
        body.Children.Add(_activeJobSteps);

        var chip = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppAccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusLarge),
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 640,
            Child = body,
        };
        _activeJobChip = chip;
        _messages.Children.Add(chip);
        ScrollStreamToBottom();

        _activeJobStart = DateTimeOffset.UtcNow;
        _activeJobTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _activeJobTimer.Tick += (_, _) =>
        {
            if (_activeJobElapsed != null)
            {
                var secs = Math.Max(0, (int)(DateTimeOffset.UtcNow - _activeJobStart).TotalSeconds);
                _activeJobElapsed.Text = $"{secs}s";
            }
        };
        _activeJobTimer.Start();
    }

    private void StopActiveJobTimer()
    {
        if (_activeJobTimer != null)
        {
            try { _activeJobTimer.Stop(); } catch { }
            _activeJobTimer = null;
        }
    }

    private void BuildSlashMenu()
    {
        var commands = new (string Label, string Template)[]
        {
            ("/job", "job: "),
            ("/explain", "explain "),
            ("/blackout", "blackout status"),
            ("/rag", "docs ask "),
            ("/browser", "browser "),
        };
        foreach (var (label, template) in commands)
        {
            var captured = template;
            var btn = UiKit.SecondaryButton(label, () =>
            {
                _input.Text = captured;
                _input.SelectionStart = _input.Text.Length;
                _slashMenu.Visibility = Visibility.Collapsed;
                _input.Focus(FocusState.Programmatic);
            });
            btn.Padding = new Thickness(10, 4, 10, 4);
            _slashMenu.Children.Add(btn);
        }
    }

    private void UpdateSlashMenu()
    {
        var text = _input.Text ?? string.Empty;
        _slashMenu.Visibility = text.StartsWith("/", StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ScrollStreamToBottom()
    {
        try
        {
            _conversationScroll.UpdateLayout();
            _conversationScroll.ChangeView(null, _conversationScroll.ScrollableHeight, null);
        }
        catch { }
    }

    // --- Sidebar contents ------------------------------------------------

    public void RefreshSidebar()
    {
        _sidebarItems.Children.Clear();
        try { AddQuickViews(); } catch { }
        try { AddRecentConversations(); } catch { }
        try { AddJobWorkspaces(); } catch { }
        try { AddLessonBundles(); } catch { }
    }

    private void AddQuickViews()
    {
        AddSectionHeader("Quick views");
        _sidebarItems.Children.Add(CreateSidebarButton("Morning Briefing", () => ShowInlineCliCardAsync("Morning Briefing", "briefing")));
        _sidebarItems.Children.Add(CreateSidebarButton("Continuity", () => ShowInlineCliCardAsync("Continuity", "memory", "continuity")));
        _sidebarItems.Children.Add(CreateSidebarButton("Run History", ShowInlineRunHistory));
    }

    private async void ShowInlineCliCardAsync(string title, params string[] cliArgs)
    {
        try
        {
            var res = await BrainCli.RunAsync(cliArgs).ConfigureAwait(false);
            var text = res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout)
                ? res.Stdout.Trim()
                : (string.IsNullOrWhiteSpace(res.Stderr) ? $"No {title.ToLowerInvariant()} data available." : res.Stderr.Trim());
            DispatcherQueue.TryEnqueue(() =>
            {
                var body = new StackPanel { Spacing = 6 };
                body.Children.Add(UiKit.PhasePill(title, res.ExitCode == 0 ? UiStatusTone.Success : UiStatusTone.Neutral));
                body.Children.Add(UiKit.Text(text, UiTextStyle.Body, wrap: true));
                _messages.Children.Add(new Border
                {
                    Background = UiKit.Brush("AppSurfaceRaisedBrush"),
                    BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(UiTokens.RadiusLarge),
                    Padding = new Thickness(14, 12, 14, 12),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    MaxWidth = 640,
                    Child = body,
                });
                ScrollStreamToBottom();
            });
        }
        catch (Exception ex)
        {
            DispatcherQueue.TryEnqueue(() => AppendMessage("VoxClick", $"{title} unavailable: {ex.Message}"));
        }
    }

    private void ShowInlineRunHistory()
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(UiKit.PhasePill("Recent Runs", UiStatusTone.Neutral));
        var added = 0;
        try
        {
            var history = new RunHistoryStore().Load();
            foreach (var run in history.Runs.Take(6))
            {
                var title = string.IsNullOrWhiteSpace(run.Title) ? run.RunId : run.Title;
                var detail = string.IsNullOrWhiteSpace(run.Task) ? title : run.Task;
                var tone = string.Equals(run.State, "error", StringComparison.OrdinalIgnoreCase)
                    ? UiStatusTone.Error
                    : UiStatusTone.Success;
                body.Children.Add(UiKit.ToolCallCard(title, detail, tone, run.State));
                added++;
            }
        }
        catch { }
        if (added == 0)
            body.Children.Add(UiKit.Text("No runs recorded yet.", UiTextStyle.Meta));

        _messages.Children.Add(new Border
        {
            Background = UiKit.Brush("AppSurfaceRaisedBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusLarge),
            Padding = new Thickness(14, 12, 14, 12),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 640,
            Child = body,
        });
        ScrollStreamToBottom();
    }

    private void AddRecentConversations()
    {
        AddSectionHeader("Recent conversations");
        var start = _sidebarItems.Children.Count;

        try
        {
            var history = new RunHistoryStore().Load();
            foreach (var run in history.Runs.Take(8))
            {
                var label = string.IsNullOrWhiteSpace(run.Title) ? run.RunId : run.Title;
                var prompt = string.IsNullOrWhiteSpace(run.Task) ? label : run.Task;
                _sidebarItems.Children.Add(CreateSidebarButton(label, () => AppendMessage("You", prompt)));
            }
        }
        catch { }

        if (_sidebarItems.Children.Count == start)
        {
            _sidebarItems.Children.Add(UiKit.Text("No recent conversations.", UiTextStyle.Meta));
        }
    }

    private void AddJobWorkspaces()
    {
        AddSectionHeader("Job workspaces");
        var start = _sidebarItems.Children.Count;

        var jobsDir = AppPaths.JobsDirectory;
        if (!Directory.Exists(jobsDir))
        {
            _sidebarItems.Children.Add(UiKit.Text("No job workspaces yet.", UiTextStyle.Meta));
            return;
        }

        var workIndex = Path.Combine(jobsDir, "WORK.md");
        if (File.Exists(workIndex))
        {
            _sidebarItems.Children.Add(CreateSidebarButton("WORK.md index", () => OpenDocument(workIndex)));
        }

        foreach (var dir in Directory.EnumerateDirectories(jobsDir)
                     .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                     .Take(10))
        {
            var fullDir = dir;
            var label = Path.GetFileName(fullDir);
            var report = Path.Combine(fullDir, "report.md");
            var target = File.Exists(report) ? report : Path.Combine(fullDir, "WORK.md");
            _sidebarItems.Children.Add(CreateSidebarButton(label, () =>
            {
                if (File.Exists(target)) OpenDocument(target);
                else AppendMessage("VoxClick", $"Job workspace: {label}");
            }));
        }

        if (_sidebarItems.Children.Count == start)
        {
            _sidebarItems.Children.Add(UiKit.Text("No job workspaces yet.", UiTextStyle.Meta));
        }
    }

    private void AddLessonBundles()
    {
        AddSectionHeader("Lesson bundles");
        var start = _sidebarItems.Children.Count;

        var lessonsDir = AppPaths.LessonsDirectory;
        if (!Directory.Exists(lessonsDir))
        {
            _sidebarItems.Children.Add(UiKit.Text("No saved lessons yet.", UiTextStyle.Meta));
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(lessonsDir)
                     .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                     .Take(12))
        {
            var bundleFile = Path.Combine(dir, "lesson.json");
            if (!File.Exists(bundleFile)) continue;

            var lessonTitle = Path.GetFileName(dir);
            var lessonUrl = "";
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(bundleFile));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(t.GetString()))
                    {
                        lessonTitle = t.GetString()!;
                    }
                    if (root.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                    {
                        lessonUrl = u.GetString() ?? "";
                    }
                }
            }
            catch { }

            var label = lessonTitle;
            var url = lessonUrl;
            _sidebarItems.Children.Add(CreateSidebarButton(label, () =>
            {
                if (!string.IsNullOrWhiteSpace(url)) OpenLesson(url, label);
                else AppendMessage("VoxClick", $"Saved lesson bundle: {label}");
            }));
        }

        if (_sidebarItems.Children.Count == start)
        {
            _sidebarItems.Children.Add(UiKit.Text("No saved lessons yet.", UiTextStyle.Meta));
        }
    }

    private void AddSectionHeader(string title)
    {
        if (_sidebarItems.Children.Count > 0)
        {
            _sidebarItems.Children.Add(new Border { Height = 6 });
        }
        var header = UiKit.Text(title, UiTextStyle.Meta);
        header.Margin = new Thickness(4, 6, 4, 2);
        _sidebarItems.Children.Add(header);
    }

    private static Button CreateSidebarButton(string label, Action onClick)
    {
        var button = UiKit.GhostButton(label, onClick);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.MinWidth = 0;
        ToolTipService.SetToolTip(button, label);
        return button;
    }

    // --- Layout persistence ---------------------------------------------

    internal static WorkspaceLayout? ReadLayout(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            return JsonSerializer.Deserialize<WorkspaceLayout>(File.ReadAllText(path), options);
        }
        catch
        {
            // Corrupt or unreadable layout files fall back to defaults.
            return null;
        }
    }

    internal static WorkspaceLayout SanitizeLayout(WorkspaceLayout layout)
    {
        layout.SidebarWidth = Clamp(layout.SidebarWidth, MinSidebarWidth, MaxSidebarWidth);
        layout.DocumentWidth = Clamp(layout.DocumentWidth, MinDocumentWidth, MaxDocumentWidth);
        return layout;
    }

    private void LoadLayout()
    {
        var layout = ReadLayout(_layoutPath);
        if (layout == null) return;
        SanitizeLayout(layout);

        _sidebarWidth = layout.SidebarWidth;
        _documentWidth = layout.DocumentWidth;
        _sidebarOpen = layout.SidebarOpen;
        _rightPaneOpen = layout.RightPaneOpen;
    }

    private void ScheduleSaveLayout()
    {
        var layout = new WorkspaceLayout
        {
            SidebarWidth = _sidebarWidth,
            DocumentWidth = _documentWidth,
            SidebarOpen = _sidebarOpen,
            RightPaneOpen = _rightPaneOpen,
        };
        var path = _layoutPath;
        _ = Task.Run(() => WriteLayout(path, layout));
    }

    private void SaveLayoutNow()
    {
        WriteLayout(_layoutPath, new WorkspaceLayout
        {
            SidebarWidth = _sidebarWidth,
            DocumentWidth = _documentWidth,
            SidebarOpen = _sidebarOpen,
            RightPaneOpen = _rightPaneOpen,
        });
    }

    internal static void WriteLayout(string path, WorkspaceLayout layout)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(layout, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            });
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Layout persistence is a convenience and must never crash the app.
        }
    }

    private static double Clamp(double value, double min, double max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return min;
        return Math.Max(min, Math.Min(max, value));
    }
}
