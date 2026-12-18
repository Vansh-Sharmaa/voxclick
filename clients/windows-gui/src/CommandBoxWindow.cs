using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using global::Windows.System;

namespace Freefall.Windows.UI;

public sealed partial class CommandBoxWindow : Window
{
    private const int WindowWidth = 640;
    private const int WindowHeight = 320;

    private readonly AppState _state;
    private TextBox _inputBox = null!;
    private Button _sendButton = null!;
    private ComboBox _modeSelector = null!;

    private static readonly Dictionary<string, InputMode> Modes = new()
    {
        ["Dry-run"] = InputMode.DryRun,
        ["Background"] = InputMode.Background,
        ["Drive"] = InputMode.Drive,
        ["Guide"] = InputMode.Guide
    };
    private Border _buddyIndicator = null!;
    private TextBlock _buddyText = null!;
    private StackPanel _recentTasks = null!;
    private Grid _mainGrid = null!;
    private TextBlock _contextText = null!;
    private Button _clearContextButton = null!;
    private Button _approvalChip = null!;

    public CommandBoxWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        SetupWindow();
        BindEvents();
        UpdateUI();
    }

    private void InitializeComponent()
    {
        Title = "VoxClick";
        SystemBackdrop = new MicaBackdrop();
        
        this.SetSize(WindowWidth, WindowHeight);

        _mainGrid = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 17, 19, 24)),
            Padding = new Thickness(14, 34, 14, 14),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto }
            }
        };

        // Floating pill bar
        var pillBorder = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 17, 19, 24)),
            BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 42, 47, 58)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var pillGrid = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };

        // Left: App icon badge
        var appBadge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 37, 99, 235)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE945",
                FontSize = 16,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
            }
        };
        Grid.SetColumn(appBadge, 0);
        pillGrid.Children.Add(appBadge);

        // Center: Input + status subtitle
        _inputBox = new TextBox
        {
            PlaceholderText = "Ask VoxClick...",
            FontSize = 15,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Padding = new Thickness(0, 2, 0, 2)
        };
        _inputBox.PreviewKeyDown += InputBox_KeyDown;
        StartWakeWordListener();

        _buddyIndicator = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 16, 185, 129)),
            VerticalAlignment = VerticalAlignment.Center
        };
        _buddyText = new TextBlock
        {
            Text = "Google Gemini · gemini-4-live",
            FontSize = 11,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center
        };
        var statusLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _buddyIndicator, _buddyText }
        };

        var centerStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _inputBox, statusLine }
        };
        Grid.SetColumn(centerStack, 1);
        pillGrid.Children.Add(centerStack);

        // Mode selector
        _modeSelector = new ComboBox
        {
            ItemsSource = Modes.Keys.ToList(),
            SelectedItem = "Drive",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        _modeSelector.SelectionChanged += ModeSelector_SelectionChanged;
        Grid.SetColumn(_modeSelector, 2);
        pillGrid.Children.Add(_modeSelector);

        // Region picker: select a crop of the screen for the next request
        var regionButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE123", FontSize = 15 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(regionButton, "Select a screen region for the next request");
        regionButton.Click += (_, _) => PickRegion();
        Grid.SetColumn(regionButton, 3);
        pillGrid.Children.Add(regionButton);

        // Reference image: attach a picture for the next request
        var referenceButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE8B9", FontSize = 15 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(referenceButton, "Attach a reference image to the next request");
        referenceButton.Click += async (_, _) => await PickReferenceAsync();
        Grid.SetColumn(referenceButton, 4);
        pillGrid.Children.Add(referenceButton);

        // Settings icon button (toggles inline settings inside the same window)
        var settingsButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE713", FontSize = 15 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(settingsButton, "Settings");
        Grid.SetColumn(settingsButton, 5);
        pillGrid.Children.Add(settingsButton);

        // Blue circular Mic button
        var micButton = new Button
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 37, 99, 235)),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = "\uE720", FontSize = 16 }
        };
        ToolTipService.SetToolTip(micButton, "Voice (Ctrl+Space)");
        micButton.Click += (s, e) => StartLocalVoice();
        Grid.SetColumn(micButton, 6);
        pillGrid.Children.Add(micButton);

        // Send button
        _sendButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE724", FontSize = 14 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(_sendButton, "Send (Enter)");
        _sendButton.Click += SendButton_Click;
        Grid.SetColumn(_sendButton, 7);
        pillGrid.Children.Add(_sendButton);

        pillBorder.Child = pillGrid;
        Grid.SetRow(pillBorder, 0);
        _mainGrid.Children.Add(pillBorder);

        // Recent tasks
        _recentTasks = new StackPanel { Spacing = 4 };
        var scrollViewer = new ScrollViewer
        {
            Content = _recentTasks,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 200
        };
        Grid.SetRow(scrollViewer, 1);
        _mainGrid.Children.Add(scrollViewer);

        // Inline Settings panel (toggled by gear icon)
        var inlineSettings = new Pivot
        {
            Visibility = Visibility.Collapsed,
            Items =
            {
                new PivotItem { Header = "Connection", Content = new ConnectionSettingsPage(_state) },
                new PivotItem { Header = "Permissions", Content = new PermissionsSettingsPage(_state) },
                new PivotItem { Header = "Preferences", Content = new PreferencesSettingsPage(_state) },
                new PivotItem { Header = "History", Content = new HistorySettingsPage(_state) },
                new PivotItem { Header = "App Notes", Content = new AppNotesSettingsPage() },
                new PivotItem { Header = "Practice", Content = new PracticeSettingsPage(_state) },
            }
        };
        Grid.SetRow(inlineSettings, 1);
        _mainGrid.Children.Add(inlineSettings);

        settingsButton.Click += (_, _) =>
        {
            bool show = inlineSettings.Visibility == Visibility.Collapsed;
            inlineSettings.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            scrollViewer.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            this.SetSize(show ? 760 : WindowWidth, show ? 560 : WindowHeight);
        };

        // Status bar
        var statusBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 8, 0, 0)
        };
        
        var statusText = new TextBlock
        {
            Text = "Not connected",
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            VerticalAlignment = VerticalAlignment.Center
        };
        statusText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = _state,
            Path = new PropertyPath(nameof(AppState.Status)),
            Converter = new StatusToStringConverter()
        });
        
        var sendingText = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Orange),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        sendingText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = _state,
            Path = new PropertyPath(nameof(AppState.SendingText))
        });

        statusBar.Children.Add(statusText);
        statusBar.Children.Add(sendingText);

        var stopText = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Orange),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        stopText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = _state,
            Path = new PropertyPath(nameof(AppState.StopNote))
        });
        statusBar.Children.Add(stopText);

        // Approval-mode chip: visible current preset, click cycles smart -> every -> never.
        _approvalChip = new Button
        {
            Content = "Approval: smart",
            FontSize = 11,
            Padding = new Thickness(6, 2, 6, 2),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(_approvalChip, "Click to switch approval mode: smart → every → never");
        _approvalChip.Click += (_, _) => CycleApprovalMode();
        statusBar.Children.Add(_approvalChip);

        // One-shot context (region / reference image) attached to the next request.
        _contextText = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 96, 165, 250)),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        _clearContextButton = new Button
        {
            Content = "Clear",
            FontSize = 11,
            Padding = new Thickness(6, 2, 6, 2),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center
        };
        _clearContextButton.Click += (_, _) =>
        {
            _state.SetSelectedRegion(null);
            _state.ClearPendingContext();
            UpdateUI();
        };
        statusBar.Children.Add(_contextText);
        statusBar.Children.Add(_clearContextButton);

        Grid.SetRow(statusBar, 3);
        _mainGrid.Children.Add(statusBar);

        Content = _mainGrid;
    }

    private void SetupWindow()
    {
        // Center on screen
        var bounds = Microsoft.UI.Windowing.DisplayArea.Primary?.WorkArea ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        var x = (bounds.Width - WindowWidth) / 2;
        var y = (bounds.Height - WindowHeight) / 2;
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32((int)x, (int)y, WindowWidth, WindowHeight));

        // Hide title bar
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;

        CaptureExclusion.Apply(this);

        Activated += (s, e) => _inputBox.Focus(FocusState.Programmatic);
    }

    private void BindEvents()
    {
        _state.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(AppState.Status) or nameof(AppState.Label) or nameof(AppState.LabelText) or nameof(AppState.Listening) or nameof(AppState.Live) or nameof(AppState.Tasks) or nameof(AppState.ContextNote) or nameof(AppState.ApprovalMode))
            {
                _ = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(UpdateUI);
            }
        };
    }

    private void UpdateUI()
    {
        // Update buddy indicator
        var color = _state.Label switch
        {
            BuddyState.Idle => Microsoft.UI.Colors.Gray,
            BuddyState.Listening => Microsoft.UI.Colors.Orange,
            BuddyState.Thinking => Microsoft.UI.Colors.Blue,
            BuddyState.Working => Microsoft.UI.Colors.Green,
            BuddyState.Waiting => Microsoft.UI.Colors.Yellow,
            BuddyState.Paused => Microsoft.UI.Colors.Orange,
            BuddyState.Error => Microsoft.UI.Colors.Red,
            BuddyState.Done => Microsoft.UI.Colors.Green,
            _ => Microsoft.UI.Colors.Gray
        };

        _buddyIndicator.Background = new SolidColorBrush(color);
        _buddyIndicator.BorderBrush = new SolidColorBrush(color);
        if (_buddyIndicator.Child is TextBlock indicatorText)
        {
            indicatorText.Foreground = new SolidColorBrush(color);
        }
        _buddyText.Text = string.IsNullOrEmpty(_state.LabelText) ? _state.Label.ToString() : _state.LabelText!;
        _buddyText.Foreground = new SolidColorBrush(color);

        if (_state.Label == BuddyState.Listening && !string.IsNullOrEmpty(_state.LabelText))
        {
            _inputBox.PlaceholderText = _state.LabelText!;
        }
        else if (_state.Label != BuddyState.Listening)
        {
            _inputBox.PlaceholderText = "Ask VoxClick...";
        }

        // Update mode selector
        _modeSelector.SelectedItem = Modes.FirstOrDefault(m => m.Value == _state.Mode).Key;

        // One-shot context line
        var contextNote = _state.ContextNote;
        _contextText.Text = string.IsNullOrEmpty(contextNote) ? "" : $"Context: {contextNote}";
        _clearContextButton.Visibility = string.IsNullOrEmpty(contextNote) ? Visibility.Collapsed : Visibility.Visible;

        // Approval-mode chip
        _approvalChip.Content = _state.ApprovalMode switch
        {
            "every" => "Approval: every action",
            "never" => "Approval: never ask",
            _ => "Approval: smart"
        };

        // Update recent tasks
        _recentTasks.Children.Clear();
        foreach (var task in _state.Tasks.Take(5))
        {
            var taskPanel = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 26, 29, 36)),
                BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 42, 47, 58)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 2, 0, 2),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = task.Title,
                            FontSize = 13,
                            FontWeight = task.State == "active" ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        },
                        new TextBlock
                        {
                            Text = $"{task.State} • {task.Mode} • {task.Duration:F0}s",
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray)
                        }
                    }
                }
            };
            taskPanel.PointerPressed += (_, _) =>
            {
                _inputBox.Text = task.Title;
                _inputBox.Focus(FocusState.Programmatic);
            };
            _recentTasks.Children.Add(taskPanel);
        }

        if (_state.Tasks.Count == 0)
        {
            _recentTasks.Children.Add(new TextBlock
            {
                Text = "No recent tasks",
                FontSize = 13,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 20)
            });
        }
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

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "mciSendStringA", CharSet = System.Runtime.InteropServices.CharSet.Ansi)]
    private static extern int mciSendString(string lpstrCommand, System.Text.StringBuilder lpstrReturnString, int uReturnLength, IntPtr hwndCallback);

    private bool _isRecording;
    private volatile bool _stopRecordingRequested;

    private void StartWakeWordListener()
    {
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    if (_isRecording)
                    {
                        await System.Threading.Tasks.Task.Delay(500);
                        continue;
                    }
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = "-NoProfile -Command \"Add-Type -AssemblyName System.Speech; $r = New-Object System.Speech.Recognition.SpeechRecognitionEngine; $c = New-Object System.Speech.Recognition.Choices; $c.Add([string[]]@('hey vox','hi vox','hey voxclick','hi voxclick','hey jarvis')); $r.LoadGrammar((New-Object System.Speech.Recognition.Grammar (New-Object System.Speech.Recognition.GrammarBuilder $c))); $r.SetInputToDefaultAudioDevice(); $res = $r.Recognize([TimeSpan]::FromSeconds(10)); if ($res -and $res.Confidence -ge 0.78) { Write-Output 'WAKE' }\"",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = System.Diagnostics.Process.Start(psi);
                    var output = proc?.StandardOutput.ReadToEnd().Trim() ?? "";
                    proc?.WaitForExit();
                    if (output == "WAKE" && !_isRecording)
                    {
                        DispatcherQueue.TryEnqueue(() => StartLocalVoice());
                        await System.Threading.Tasks.Task.Delay(3000);
                    }
                }
                catch
                {
                    await System.Threading.Tasks.Task.Delay(2000);
                }
            }
        });
    }

    public void StartLocalVoice()
    {
        if (_isRecording)
        {
            _stopRecordingRequested = true;
            return;
        }
        // Instant barge-in: talking cancels a running vision loop and any speech.
        _state?.BargeIn();
        _isRecording = true;
        _stopRecordingRequested = false;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var wavPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "voxclick_voice.wav");
            VoiceOverlayWindow? overlay = null;
            try
            {
                if (System.IO.File.Exists(wavPath)) System.IO.File.Delete(wavPath);

                DispatcherQueue.TryEnqueue(() =>
                {
                    _buddyText.Text = "Listening... Speak now!";
                    _inputBox.PlaceholderText = "Speak now...";
                    // The pill is click-through and never takes focus, so the
                    // recording does not pull focus from the user's window.
                    overlay = new VoiceOverlayWindow();
                });

                int err = mciSendString("open new Type waveaudio Alias voxrec", null, 0, IntPtr.Zero);
                if (err != 0) throw new Exception($"Mic open failed (MCI {err})");
                err = mciSendString("record voxrec", null, 0, IntPtr.Zero);
                if (err != 0) throw new Exception($"Mic record failed (MCI {err})");
                var frames = new[] { "● ○ ○  Listening (press again to stop)...", "○ ● ○  Listening (press again to stop)...", "○ ○ ●  Listening (press again to stop)...", "○ ● ○  Listening (press again to stop)..." };
                for (int i = 0; i < 20 && !_stopRecordingRequested; i++)
                {
                    var f = frames[i % frames.Length];
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _buddyText.Text = f;
                        overlay?.SetWave(f);
                    });
                    await System.Threading.Tasks.Task.Delay(250);
                }
                mciSendString("stop voxrec", null, 0, IntPtr.Zero);
                err = mciSendString($"save voxrec \"{wavPath}\"", null, 0, IntPtr.Zero);
                mciSendString("close voxrec", null, 0, IntPtr.Zero);
                if (err != 0) throw new Exception($"Mic save failed (MCI {err})");

                DispatcherQueue.TryEnqueue(() => _buddyText.Text = "Transcribing...");

                string text = "";
                var apiKey = CredentialManager.Read("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
                if (!string.IsNullOrWhiteSpace(apiKey) && System.IO.File.Exists(wavPath))
                {
                    // Single-call pipeline: the recorded audio goes together
                    // with the screen and the clickable UIA elements to the
                    // model in one request, so there is no separate
                    // transcription round trip.
                    var wavBytes = await System.IO.File.ReadAllBytesAsync(wavPath);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _inputBox.PlaceholderText = "Ask VoxClick...";
                        _buddyText.Text = "Working...";
                        try { overlay?.Close(); } catch { }
                        _state?.AskVoice(wavBytes);
                    });
                    return;
                }
                else if (System.IO.File.Exists(wavPath))
                {
                    var safePath = wavPath.Replace("'", "''");
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -Command \"Add-Type -AssemblyName System.Speech; $r = New-Object System.Speech.Recognition.SpeechRecognitionEngine; $r.LoadGrammar((New-Object System.Speech.Recognition.DictationGrammar)); $r.SetInputToWaveFile('{safePath}'); $res = $r.Recognize(); if ($res) {{ Write-Output $res.Text }}\"",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = System.Diagnostics.Process.Start(psi);
                    if (proc != null)
                    {
                        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                        var stderrTask = proc.StandardError.ReadToEndAsync();
                        if (!proc.WaitForExit(15000))
                        {
                            try { proc.Kill(true); } catch { }
                        }
                        else
                        {
                            text = stdoutTask.GetAwaiter().GetResult().Trim();
                        }
                    }
                }

                DispatcherQueue.TryEnqueue(() =>
                {
                    _inputBox.PlaceholderText = "Ask VoxClick...";
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        overlay?.ShowTranscript(text);
                        _inputBox.Text = text;
                        SendCommand();
                    }
                    else
                    {
                        overlay?.Close();
                        _buddyText.Text = "Didn't catch that. Try again.";
                    }
                });
                if (!string.IsNullOrWhiteSpace(text))
                {
                    await System.Threading.Tasks.Task.Delay(1500);
                    DispatcherQueue.TryEnqueue(() => { try { overlay?.Close(); } catch { } });
                }
            }
            catch (Exception ex)
            {
                mciSendString("close voxrec", null, 0, IntPtr.Zero);
                DispatcherQueue.TryEnqueue(() =>
                {
                    overlay?.Close();
                    _buddyText.Text = $"Mic: {ex.Message}";
                });
            }
            finally
            {
                _isRecording = false;
            }
        });
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        SendCommand();
    }

    private void ModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_modeSelector.SelectedItem is string modeLabel && Modes.TryGetValue(modeLabel, out var mode))
        {
            _state.SelectMode(mode);
        }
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
                _buddyText.Text = "Reference image is larger than 8 MB.";
                return;
            }

            var bytes = await System.IO.File.ReadAllBytesAsync(file.Path);
            var base64 = Convert.ToBase64String(bytes);
            _state.SetPendingReferenceImage(base64, file.Name);
            UpdateUI();
        }
        catch (Exception ex)
        {
            _buddyText.Text = $"Could not attach image: {ex.Message}";
        }
    }
}

public class StatusToStringConverter : Microsoft.UI.Xaml.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value switch
        {
            ConnectionStatus.Off => "Not connected",
            ConnectionStatus.Connecting => "Connecting...",
            ConnectionStatus.Connected => "Connected",
            ConnectionStatus.Unreachable => "Connection lost",
            _ => "Unknown"
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();
}