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
    private const int WindowWidth = 420;
    private const int WindowHeight = 380;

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
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto }, // Buddy indicator
                new RowDefinition { Height = GridLength.Auto }, // Input area
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }, // Recent tasks
                new RowDefinition { Height = GridLength.Auto }, // Status bar
            },
            Margin = new Thickness(16)
        };

        // Buddy indicator row
        _buddyIndicator = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                Text = "🤖",
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        _buddyText = new TextBlock
        {
            Text = "Ready",
            FontSize = 13,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            Margin = new Thickness(40, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Center
        };
        var buddyPanel = new StackPanel { Orientation = Orientation.Horizontal };
        buddyPanel.Children.Add(_buddyIndicator);
        buddyPanel.Children.Add(_buddyText);
        Grid.SetRow(buddyPanel, 0);
        _mainGrid.Children.Add(buddyPanel);

        // Input area
        var inputGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Margin = new Thickness(0, 0, 0, 8)
        };

        _inputBox = new TextBox
        {
            PlaceholderText = "Ask VoxClick to do something...",
            FontSize = 14,
            Padding = new Thickness(12, 10, 12, 10),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8, 0, 0, 8)
        };
        _inputBox.KeyDown += InputBox_KeyDown;
        Grid.SetColumn(_inputBox, 0);
        inputGrid.Children.Add(_inputBox);

        _modeSelector = new ComboBox
        {
            Width = 110,
            FontSize = 12,
            Padding = new Thickness(8, 6, 8, 6),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            BorderThickness = new Thickness(1, 1, 0, 1),
            CornerRadius = new CornerRadius(0),
            ItemsSource = new[] { "Dry-run", "Background", "Drive", "Guide" },
            SelectedItem = _state.Mode.ToString()
        };
        _modeSelector.SelectionChanged += ModeSelector_SelectionChanged;
        Grid.SetColumn(_modeSelector, 1);
        inputGrid.Children.Add(_modeSelector);

        _sendButton = new Button
        {
            Content = "Send",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Padding = new Thickness(16, 10, 16, 10),
            Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0, 8, 8, 0)
        };
        _sendButton.Click += SendButton_Click;
        Grid.SetColumn(_sendButton, 2);
        inputGrid.Children.Add(_sendButton);

        Grid.SetRow(inputGrid, 1);
        _mainGrid.Children.Add(inputGrid);

        // Recent tasks
        _recentTasks = new StackPanel { Spacing = 4 };
        var scrollViewer = new ScrollViewer
        {
            Content = _recentTasks,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 200
        };
        Grid.SetRow(scrollViewer, 2);
        _mainGrid.Children.Add(scrollViewer);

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

        Activated += (s, e) => _inputBox.Focus(FocusState.Programmatic);
    }

    private void BindEvents()
    {
        _state.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(AppState.Status) or nameof(AppState.Label) or nameof(AppState.LabelText) or nameof(AppState.Listening) or nameof(AppState.Live) or nameof(AppState.Tasks))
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

        _buddyIndicator.BorderBrush = new SolidColorBrush(color);
        (_buddyIndicator.Child as TextBlock)!.Foreground = new SolidColorBrush(color);
        _buddyText.Text = string.IsNullOrEmpty(_state.LabelText) ? _state.Label.ToString() : _state.LabelText!;
        _buddyText.Foreground = new SolidColorBrush(color);

        // Update mode selector
        _modeSelector.SelectedItem = Modes.FirstOrDefault(m => m.Value == _state.Mode).Key;

        // Update recent tasks
        _recentTasks.Children.Clear();
        foreach (var task in _state.Tasks.Take(5))
        {
            var taskPanel = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 6, 8, 6),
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
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        SendCommand();
    }

    private void ModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_modeSelector.SelectedItem is string modeLabel && Modes.TryGetValue(modeLabel, out var mode))
        {
            _state.Mode = mode;
        }
    }

    private void SendCommand()
    {
        var text = _inputBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        _inputBox.Text = "";
        _state.Ask(text);
        this.HideWindow();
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