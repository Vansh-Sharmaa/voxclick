using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Freefall.Windows.UI;

public sealed partial class SettingsWindow : Window
{
    private const int WindowWidth = 640;
    private const int WindowHeight = 520;

    private readonly AppState _state;
    private TabView _tabView = null!;
    private Frame _contentFrame = null!;

    public SettingsWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        SetupWindow();
    }

    private void InitializeComponent()
    {
        Title = "Freefall Settings";
        SystemBackdrop = new MicaBackdrop();
        
        this.SetSize(WindowWidth, WindowHeight);

        _tabView = new TabView
        {
            TabWidthMode = TabViewWidthMode.Equal,
            IsAddTabButtonVisible = false,
            TabItemsSource = new List<TabViewItem>
            {
                CreateTabItem("General", "GeneralSettings"),
                CreateTabItem("Models", "ModelsSettings"),
                CreateTabItem("Voice", "VoiceSettings"),
                CreateTabItem("Safety", "SafetySettings"),
                CreateTabItem("Privacy", "PrivacySettings"),
                CreateTabItem("Shortcuts", "ShortcutsSettings"),
                CreateTabItem("Advanced", "AdvancedSettings"),
            }
        };
        _tabView.SelectionChanged += TabView_SelectionChanged;

        _contentFrame = new Frame();
        
        var mainGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }
            }
        };
        Grid.SetRow(_tabView, 0);
        Grid.SetRow(_contentFrame, 1);
        mainGrid.Children.Add(_tabView);
        mainGrid.Children.Add(_contentFrame);

        Content = mainGrid;

        // Navigate to first tab
        _tabView.SelectedIndex = 0;
    }

    private TabViewItem CreateTabItem(string header, string tag)
    {
        return new TabViewItem
        {
            Header = header,
            Tag = tag,
            IconSource = new SymbolIconSource { Symbol = GetSymbolForTab(header) }
        };
    }

    private Symbol GetSymbolForTab(string header)
    {
        return header switch
        {
            "General" => Symbol.Home,
            "Models" => Symbol.Library,
            "Voice" => Symbol.Microphone,
            "Safety" => Symbol.ProtectedDocument,
            "Privacy" => Symbol.Permissions,
            "Shortcuts" => Symbol.Keyboard,
            "Advanced" => Symbol.Setting,
            _ => Symbol.Setting
        };
    }

    private void SetupWindow()
    {
        var bounds = Microsoft.UI.Windowing.DisplayArea.Primary?.WorkArea ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        var x = (bounds.Width - WindowWidth) / 2;
        var y = (bounds.Height - WindowHeight) / 2;
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32((int)x, (int)y, WindowWidth, WindowHeight));
    }

    private void TabView_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_tabView.SelectedItem is TabViewItem item && item.Tag is string tag)
        {
            _contentFrame.Navigate(Type.GetType($"Freefall.Windows.UI.{tag}Page"), _state);
        }
    }
}

// Settings Pages
public sealed partial class GeneralSettingsPage : Page
{
    public GeneralSettingsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 24 };

        // Startup section
        stack.Children.Add(CreateSection("Startup", new UIElement[]
        {
            CreateToggleSetting("Launch at login", "AutoStartBrain"),
            CreateToggleSetting("Check for updates daily", "UpdateDaily"),
        }));

        // Behavior section
        stack.Children.Add(CreateSection("Behavior", new UIElement[]
        {
            CreateToggleSetting("Show buddy (on-screen companion)", "ShowBuddy"),
            CreateToggleSetting("Buddy follows cursor", "FollowCursor"),
            CreateToggleSetting("Let model see Freefall's own windows", "LetModelSeeFreefall"),
            CreateNumberSetting("Buddy speed", "Speed", 0.1, 2.0, 0.1),
        }));

        // Drawings section
        stack.Children.Add(CreateSection("Drawings (Guide Mode)", new UIElement[]
        {
            CreateToggleSetting("Enable drawings", "DrawingOn"),
            CreateToggleSetting("Model sees drawings", "DrawingsVisible"),
        }));

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private Border CreateSection(string title, UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 8 };
        foreach (var child in children) inner.Children.Add(child);

        var section = new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius((double)Application.Current.Resources["CornerRadiusMedium"]),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    inner
                }
            }
        };
        return section;
    }

    private UIElement CreateToggleSetting(string label, string propertyName)
    {
        var toggle = new ToggleSwitch
        {
            Header = label,
            OnContent = "On",
            OffContent = "Off"
        };
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return toggle;
    }

    private UIElement CreateNumberSetting(string label, string propertyName, double min, double max, double step)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        
        var textBlock = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 200 };
        panel.Children.Add(textBlock);

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            StepFrequency = step,
            Width = 200,
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.SetBinding(Slider.ValueProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        panel.Children.Add(slider);

        var valueText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Width = 50 };
        valueText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Converter = new DoubleToStringConverter()
        });
        panel.Children.Add(valueText);

        return panel;
    }
}

public sealed partial class ModelsSettingsPage : Page
{
    private AppState? _state;
    private ComboBox _providerCombo = null!;
    private ComboBox _modelCombo = null!;
    private TextBox _customModelBox = null!;
    private Button _chatGptButton = null!;
    private TextBlock _keyStatusText = null!;

    public ModelsSettingsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 24 };

        // Provider selection
        stack.Children.Add(CreateSection("Model Provider", new UIElement[]
        {
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
            {
                new TextBlock { Text = "Provider:", VerticalAlignment = VerticalAlignment.Center, Width = 100 },
                CreateProviderCombo()
            }},
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
            {
                new TextBlock { Text = "Model:", VerticalAlignment = VerticalAlignment.Center, Width = 100 },
                CreateModelCombo()
            }},
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
            {
                new TextBlock { Text = "Custom:", VerticalAlignment = VerticalAlignment.Center, Width = 100 },
                CreateCustomModelBox()
            }},
            _keyStatusText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray) }
        }));

        // ChatGPT Plan
        stack.Children.Add(CreateSection("ChatGPT Plan", new UIElement[]
        {
            new TextBlock { Text = "Use your ChatGPT Plus/Pro/Team plan with no API key.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
            _chatGptButton = new Button
            {
                Content = "Connect ChatGPT Plan",
                Padding = new Thickness(16, 8, 16, 8),
                Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
            }
        }));

        // Model info
        stack.Children.Add(CreateSection("Model Information", new UIElement[]
        {
            new TextBlock { Text = "Freefall works with any model. One OpenRouter key gives you most models. OpenAI, Anthropic, and Gemini keys work directly.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
            CreateLinkButton("Get OpenRouter Key", "https://openrouter.ai/keys"),
            CreateLinkButton("Get OpenAI Key", "https://platform.openai.com/api-keys"),
            CreateLinkButton("Get Anthropic Key", "https://console.anthropic.com/"),
            CreateLinkButton("Get Gemini Key", "https://aistudio.google.com/apikey"),
        }));

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private UIElement CreateProviderCombo()
    {
        _providerCombo = new ComboBox
        {
            Width = 280,
            ItemsSource = new[] { "OpenRouter", "OpenAI", "Anthropic", "Gemini", "DeepSeek", "Vercel", "Ollama", "LM Studio", "vLLM", "ChatGPT", "Demo" },
            SelectedItem = "OpenRouter"
        };
        _providerCombo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.Provider)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        _providerCombo.SelectionChanged += ProviderCombo_SelectionChanged;
        return _providerCombo;
    }

    private UIElement CreateModelCombo()
    {
        _modelCombo = new ComboBox
        {
            Width = 380,
            IsEditable = true
        };
        _modelCombo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.Model)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return _modelCombo;
    }

    private UIElement CreateCustomModelBox()
    {
        _customModelBox = new TextBox
        {
            Width = 380,
            PlaceholderText = "Enter custom model ID (e.g., anthropic/claude-opus-5.5)"
        };
        _customModelBox.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.Model)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return _customModelBox;
    }

    private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_providerCombo.SelectedItem is string provider)
        {
            var models = GetModelsForProvider(provider);
            _modelCombo.ItemsSource = models;
            
            var state = App.Current.GetService<AppState>();
            if (state != null)
            {
                state.Model = BrainLaunch.DefaultModelForProvider(provider);
                UpdateKeyStatus();
            }
        }
    }

    private string[] GetModelsForProvider(string provider)
    {
        return provider switch
        {
            "OpenRouter" => new[] { "anthropic/claude-haiku-5.5", "anthropic/claude-opus-5.5", "openai/gpt-6-luna", "google/gemini-3.1-flash-lite", "meta-llama/llama-3.1-405b" },
            "OpenAI" => new[] { "gpt-6-luna", "gpt-5-turbo", "gpt-5", "o1-pro" },
            "Anthropic" => new[] { "claude-haiku-5.5", "claude-opus-5.5", "claude-sonnet-5.5" },
            "Gemini" => new[] { "gemini-3.1-flash-lite", "gemini-3.1-pro", "gemini-3.1-ultra" },
            "DeepSeek" => new[] { "deepseek-flash", "deepseek-chat", "deepseek-coder" },
            "Vercel" => new[] { "vercel/llama-3.1-70b", "vercel/llama-3.1-405b" },
            "Ollama" => new[] { "llama3.1", "llama3.1:70b", "nemotron3.5" },
            "LM Studio" => new[] { "local-model" },
            "vLLM" => new[] { "local-model" },
            "ChatGPT" => new[] { "chatgpt" },
            "Demo" => new[] { "demo" },
            _ => new[] { "custom" }
        };
    }

    private void UpdateKeyStatus()
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;

        var providerInfo = BrainLaunch.ProviderForName(state.Provider);
        if (providerInfo?.KeyAccount != null)
        {
            var hasKey = state.HasProviderKey(providerInfo.KeyAccount);
            _keyStatusText.Text = hasKey 
                ? $"✓ Key for {providerInfo.Name} is saved in Windows Credential Manager"
                : $"✗ No {providerInfo.KeyAccount} saved. Click to add in Credential Manager.";
            _keyStatusText.Foreground = new SolidColorBrush(hasKey ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.Red);
        }
        else
        {
            _keyStatusText.Text = $"{providerInfo?.Name ?? "This provider"} needs no API key (local or built-in).";
            _keyStatusText.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Green);
        }
    }

    private Border CreateSection(string title, UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 8 };
        foreach (var child in children) inner.Children.Add(child);

        var section = new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius((double)Application.Current.Resources["CornerRadiusMedium"]),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    inner
                }
            }
        };
        return section;
    }

    private UIElement CreateLinkButton(string text, string url)
    {
        var btn = new Button
        {
            Content = text,
            Padding = new Thickness(12, 6, 12, 6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
            BorderThickness = new Thickness(0)
        };
        btn.Click += (s, e) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        return btn;
    }
}

public sealed partial class VoiceSettingsPage : Page
{
    public VoiceSettingsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 24 };

        stack.Children.Add(CreateSection("Speech to Text", new UIElement[]
        {
            CreateToggleSetting("Voice stays on this PC (local Whisper)", "VoiceLocal"),
            CreateComboSetting("Language", "VoiceLanguage", new[] { "Auto", "English", "Spanish", "French", "German", "Portuguese", "Chinese", "Japanese", "Korean", "Arabic", "Hindi", "Russian" }),
            CreateComboSetting("STT Engine", "VoiceEngine", new[] { "System (default)", "OpenAI Whisper API", "DeepSeek ASR", "Gemini", "Whisper Local" }),
        }));

        stack.Children.Add(CreateSection("Spoken Replies", new UIElement[]
        {
            CreateToggleSetting("Speak replies aloud", "VoiceOn"),
            CreateComboSetting("Voice", "VoiceName", new[] { "System Default", "Alloy", "Echo", "Fable", "Onyx", "Nova", "Shimmer" }),
            CreateNumberSetting("Speech Rate", "VoiceRate", 0.25, 2.0, 0.05),
            new Button
            {
                Content = "Play Test Reply",
                Padding = new Thickness(16, 8, 16, 8),
                Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
            }.Also(b => b.Click += (s, e) => App.Current.GetService<AppState>()?.PlayTestReply())
        }));

        stack.Children.Add(CreateSection("Speech Models (Local)", new UIElement[]
        {
            new TextBlock { Text = "Download models for offline speech-to-text. Models stay on this PC.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
            {
                new Button { Content = "Parakeet v3 (670 MB, 25 langs)", Padding = new Thickness(12, 6, 12, 6) },
                new Button { Content = "Canary 180M Flash (580 MB, EN/FR/DE/ES)", Padding = new Thickness(12, 6, 12, 6) },
                new Button { Content = "Whisper Small (250 MB, 99 langs)", Padding = new Thickness(12, 6, 12, 6) },
                new Button { Content = "Whisper Turbo (1.1 GB, 99 langs)", Padding = new Thickness(12, 6, 12, 6) },
            }},
            new TextBlock { Text = "Models download from Hugging Face. After download, select in STT Engine above.", FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray) }
        }));

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private Border CreateSection(string title, UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 8 };
        foreach (var child in children) inner.Children.Add(child);

        var section = new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius((double)Application.Current.Resources["CornerRadiusMedium"]),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    inner
                }
            }
        };
        return section;
    }

    private UIElement CreateToggleSetting(string label, string propertyName)
    {
        var toggle = new ToggleSwitch
        {
            Header = label,
            OnContent = "On",
            OffContent = "Off"
        };
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return toggle;
    }

    private UIElement CreateComboSetting(string label, string propertyName, string[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 180 });
        
        var combo = new ComboBox
        {
            Width = 250,
            ItemsSource = items
        };
        combo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        panel.Children.Add(combo);
        return panel;
    }

    private UIElement CreateNumberSetting(string label, string propertyName, double min, double max, double step)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 180 });
        
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            StepFrequency = step,
            Width = 250,
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.SetBinding(Slider.ValueProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        panel.Children.Add(slider);
        return panel;
    }
}

public sealed partial class SafetySettingsPage : Page
{
    public SafetySettingsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 24 };

        stack.Children.Add(CreateSection("Confirmations", new UIElement[]
        {
            CreateToggleSetting("Ask before sending, deleting, paying, or entering credentials", "ConfirmRisky"),
            CreateNumberSetting("Confirmation countdown (seconds)", "Countdown", 1, 10, 1),
        }));

        stack.Children.Add(CreateSection("Drive Mode", new UIElement[]
        {
            CreateToggleSetting("Allow Drive mode (real mouse/keyboard control)", "DriveConsent"),
            new TextBlock { Text = "Drive mode moves your real mouse and types on your keyboard. You can take over anytime by moving the mouse or pressing a key.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
        }));

        stack.Children.Add(CreateSection("Stop Keys", new UIElement[]
        {
            new TextBlock { Text = "Esc twice within 1 second stops everything immediately. This cannot be disabled.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Orange), TextWrapping = TextWrapping.Wrap },
            CreateComboSetting("Pointer tolerance", "PointerTolerance", new[] { "Standard", "Assistive (gamepad/head pointer)" }),
        }));

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private Border CreateSection(string title, UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 8 };
        foreach (var child in children) inner.Children.Add(child);

        var section = new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius((double)Application.Current.Resources["CornerRadiusMedium"]),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    inner
                }
            }
        };
        return section;
    }

    private UIElement CreateToggleSetting(string label, string propertyName)
    {
        var toggle = new ToggleSwitch
        {
            Header = label,
            OnContent = "On",
            OffContent = "Off"
        };
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return toggle;
    }

    private UIElement CreateComboSetting(string label, string propertyName, string[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 250 });
        
        var combo = new ComboBox
        {
            Width = 250,
            ItemsSource = items
        };
        combo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        panel.Children.Add(combo);
        return panel;
    }

    private UIElement CreateNumberSetting(string label, string propertyName, double min, double max, double step)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 250 });
        
        var numberBox = new NumberBox
        {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            Width = 100,
            VerticalAlignment = VerticalAlignment.Center
        };
        numberBox.SetBinding(NumberBox.ValueProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        panel.Children.Add(numberBox);
        return panel;
    }
}

public sealed partial class PrivacySettingsPage : Page
{
    public PrivacySettingsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 24 };

        stack.Children.Add(CreateSection("Capture Mode", new UIElement[]
        {
            new RadioButtons
            {
                Header = "What Freefall captures",
                ItemsSource = new[] { "Full screen (all displays)", "Single app (Private mode)" },
                SelectedIndex = 0
            }.Also(rb => rb.SetBinding(RadioButtons.SelectedIndexProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Source = App.Current.GetService<AppState>(),
                Path = new PropertyPath(nameof(AppState.CaptureMode)),
                Converter = new CaptureModeToIndexConverter(),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
            })),
            new ComboBox
            {
                Header = "App for Private mode",
                Width = 300,
                PlaceholderText = "Select running app...",
                ItemsSource = GetRunningApps()
            }.Also(cb => cb.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Source = App.Current.GetService<AppState>(),
                Path = new PropertyPath(nameof(AppState.PrivateApp)),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
            }))
        }));

        stack.Children.Add(CreateSection("Data Sharing", new UIElement[]
        {
            CreateToggleSetting("Send per-app notes to model", "Companion.MemoryEnabled"),
            new TextBlock { Text = "Notes you add for specific apps are sent only while that app is in front.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray) }
        }));

        stack.Children.Add(CreateSection("Disclosure", new UIElement[]
        {
            new TextBlock { Text = "You can review and re-accept the data sharing disclosure.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray) },
            new Button { Content = "Review Disclosure", Padding = new Thickness(16, 8, 16, 8) }
        }));

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private string[] GetRunningApps()
    {
        // Return list of running apps with windows
        return new[] { "Notepad", "Calculator", "Settings", "File Explorer", "Terminal", "Browser" };
    }

    private Border CreateSection(string title, UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 8 };
        foreach (var child in children) inner.Children.Add(child);

        var section = new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius((double)Application.Current.Resources["CornerRadiusMedium"]),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    inner
                }
            }
        };
        return section;
    }

    private UIElement CreateToggleSetting(string label, string propertyName)
    {
        var toggle = new ToggleSwitch
        {
            Header = label,
            OnContent = "On",
            OffContent = "Off"
        };
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return toggle;
    }
}

public class CaptureModeToIndexConverter : Microsoft.UI.Xaml.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value?.ToString() == "app" ? 1 : 0;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        return (int)value == 1 ? "app" : "default";
    }
}

public sealed partial class ShortcutsSettingsPage : Page
{
    private readonly Dictionary<string, TextBlock> _valueTexts = new();

    public ShortcutsSettingsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 24 };

        stack.Children.Add(CreateSection("Global Shortcuts", new UIElement[]
        {
            new TextBlock { Text = "Hold to talk, tap to open, optional extra stop key.", FontSize = 13, Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"] },
            CreateShortcutSetting("Talk (hold)", "Talk"),
            CreateShortcutSetting("Open command box", "Open"),
            CreateShortcutSetting("Extra stop key", "Stop"),
        }));

        if (App.Current.GetService<AppState>()?.ShortcutNote != null)
        {
            stack.Children.Add(CreateSection("Shortcut Conflicts", new UIElement[]
            {
                new TextBlock { Text = App.Current.GetService<AppState>()!.ShortcutNote!, FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Orange), TextWrapping = TextWrapping.Wrap }
            }));
        }

        if (App.Current.GetService<AppState>()?.OpenShortcutNote != null)
        {
            stack.Children.Add(CreateSection("Open Shortcut Issue", new UIElement[]
            {
                new TextBlock { Text = App.Current.GetService<AppState>()!.OpenShortcutNote!, FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Red), TextWrapping = TextWrapping.Wrap }
            }));
        }

        if (App.Current.GetService<AppState>()?.TalkMovedNote != null)
        {
            stack.Children.Add(CreateSection("Note", new UIElement[]
            {
                new TextBlock { Text = App.Current.GetService<AppState>()!.TalkMovedNote!, FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap }
            }));
        }

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private Border CreateSection(string title, UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 8 };
        foreach (var child in children) inner.Children.Add(child);

        var section = new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius((double)Application.Current.Resources["CornerRadiusMedium"]),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    inner
                }
            }
        };
        return section;
    }

    private UIElement CreateShortcutSetting(string label, string propertyName)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelText = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(labelText, 0);
        grid.Children.Add(labelText);

        var valueText = new TextBlock
        {
            Text = CurrentDisplay(propertyName),
            FontFamily = new FontFamily("Consolas"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        _valueTexts[propertyName] = valueText;

        var valueBox = new Border
        {
            Width = 180,
            Height = 36,
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceBrush"],
            CornerRadius = new CornerRadius(6),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Child = valueText
        };
        Grid.SetColumn(valueBox, 1);
        grid.Children.Add(valueBox);

        var btn = new Button
        {
            Content = "Change",
            Padding = new Thickness(12, 6, 12, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
        btn.Click += (s, e) => OpenPicker(propertyName, label);
        Grid.SetColumn(btn, 2);
        grid.Children.Add(btn);

        return grid;
    }

    private string CurrentDisplay(string propertyName)
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return "None";
        return propertyName switch
        {
            "Talk" => state.Companion.Talk.Display,
            "Open" => state.Companion.Open?.Display ?? "None",
            "Stop" => state.Companion.Stop?.Display ?? "None",
            _ => "None"
        };
    }

    private void OpenPicker(string propertyName, string label)
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;
        ShortcutPickerWindow.Show(state, propertyName, label, RefreshValues);
    }

    private void RefreshValues()
    {
        foreach (var pair in _valueTexts)
        {
            pair.Value.Text = CurrentDisplay(pair.Key);
        }
    }
}

public sealed partial class AdvancedSettingsPage : Page
{
    public AdvancedSettingsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 24 };

        stack.Children.Add(CreateSection("Brain Connection", new UIElement[]
        {
            new TextBlock { Text = "WebSocket URL for the Freefall brain server.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray) },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
            {
                new TextBlock { Text = "Brain URL:", VerticalAlignment = VerticalAlignment.Center, Width = 100 },
                new TextBox
                {
                    Width = 400,
                    PlaceholderText = "ws://127.0.0.1:8765/v1/session"
                }.Also(tb => tb.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
                {
                    Source = App.Current.GetService<AppState>(),
                    Path = new PropertyPath(nameof(AppState.BrainUrl)),
                    Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
                }))
            }}
        }));

        stack.Children.Add(CreateSection("Pointer Lane (Optional)", new UIElement[]
        {
            new TextBlock { Text = "Connect to Dexter-1 server for visual grounding.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = "Set FREEFALL_POINTER=dexter and FREEFALL_DEXTER_URL=ws://host:port/ws", FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), FontFamily = new FontFamily("Consolas") }
        }));

        stack.Children.Add(CreateSection("Live Model", new UIElement[]
        {
            new TextBlock { Text = "Provider for Live mode (always-on voice + screen).", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray) },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
            {
                new TextBlock { Text = "Live Provider:", VerticalAlignment = VerticalAlignment.Center, Width = 120 },
                new ComboBox
                {
                    Width = 300,
                    ItemsSource = new[] { "gemini-live:gemini-2.5-flash-live", "openai-realtime:gpt-4o-realtime-preview", "qwen-omni:qwen-omni" }
                }.Also(cb => cb.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
                {
                    Source = App.Current.GetService<AppState>(),
                    Path = new PropertyPath(nameof(AppState.LiveProvider)),
                    Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
                }))
            }}
        }));

        stack.Children.Add(CreateSection("Reset", new UIElement[]
        {
            new Button { Content = "Clear All Settings", Padding = new Thickness(16, 8, 16, 8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Foreground = new SolidColorBrush(Microsoft.UI.Colors.Red) }
        }));

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private Border CreateSection(string title, UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 8 };
        foreach (var child in children) inner.Children.Add(child);

        var section = new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius((double)Application.Current.Resources["CornerRadiusMedium"]),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    inner
                }
            }
        };
        return section;
    }
}

// Extension method helper
public static class Extensions
{
    public static T Also<T>(this T obj, Action<T> action) { action(obj); return obj; }
}

public class DoubleToStringConverter : Microsoft.UI.Xaml.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is double d ? d.ToString("F1") : "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();
}