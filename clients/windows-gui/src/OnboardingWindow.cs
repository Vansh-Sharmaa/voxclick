using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace Freefall.Windows.UI;

public sealed partial class OnboardingWindow : Window
{
    private readonly AppState _state;
    private Frame _frame = null!;
    private int _currentStep = 0;
    private readonly string[] _steps = { "Welcome", "Permissions", "Models", "Voice", "Shortcuts", "Disclosure", "Done" };

    public OnboardingWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        SetupWindow();
    }

    private void InitializeComponent()
    {
        Title = "Welcome to VoxClick";
        SystemBackdrop = new MicaBackdrop();

        var grid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto }, // Progress
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }, // Content
                new RowDefinition { Height = GridLength.Auto }, // Navigation
            }
        };

        // Progress indicator. These are kept as direct references: the old
        // XAML bindings pointed at collections that were never populated, so
        // the binding failure cleared the dot background and only bare
        // numbers remained, with no active-step highlight.
        var progressPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 12)
        };
        for (int i = 0; i < _steps.Length; i++)
        {
            var dot = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            _stepDots.Add(dot);
            progressPanel.Children.Add(dot);

            if (i < _steps.Length - 1)
            {
                var line = new Border
                {
                    Width = 20,
                    Height = 2,
                    CornerRadius = new CornerRadius(1),
                    Background = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
                    VerticalAlignment = VerticalAlignment.Center
                };
                _stepLines.Add(line);
                progressPanel.Children.Add(line);
            }
        }
        Grid.SetRow(progressPanel, 0);
        grid.Children.Add(progressPanel);

        // Content frame
        _frame = new Frame();
        Grid.SetRow(_frame, 1);
        grid.Children.Add(_frame);

        // Navigation buttons
        var navPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12, Margin = new Thickness(0, 16, 0, 24) };
        
        var backBtn = new Button
        {
            Content = "Back",
            Padding = new Thickness(24, 10, 24, 10),
            IsEnabled = false
        };
        backBtn.Click += (s, e) => GoBack();
        navPanel.Children.Add(backBtn);
        _backButton = backBtn;

        var nextBtn = new Button
        {
            Content = "Continue",
            Padding = new Thickness(24, 10, 24, 10),
            Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
        };
        nextBtn.Click += (s, e) => GoNext();
        navPanel.Children.Add(nextBtn);
        _nextButton = nextBtn;

        Grid.SetRow(navPanel, 2);
        grid.Children.Add(navPanel);

        Content = grid;

        // Navigate to first step
        _frame.Content = new WelcomeStepPage();
        UpdateProgressIndicators(0);
    }

    private Button _backButton = null!;
    private Button _nextButton = null!;
    private readonly List<Border> _stepDots = new();
    private readonly List<Border> _stepLines = new();

    private void SetupWindow()
    {
        const int widthDip = 560;
        const int heightDip = 720;

        // AppWindow works in physical pixels, so scale the intended DIP size by
        // the window's DPI. Without this, 125%/150% displays got a window that
        // was physically too small and the progress row overflowed off both
        // sides (448 DIP instead of 560 DIP on a 125% display).
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var bounds = Microsoft.UI.Windowing.DisplayArea.Primary?.WorkArea ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        var width = Math.Min((int)Math.Round(widthDip * scale), bounds.Width);
        var height = Math.Min((int)Math.Round(heightDip * scale), bounds.Height);
        var x = bounds.X + (bounds.Width - width) / 2;
        var y = bounds.Y + (bounds.Height - height) / 2;
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(x, y, width, height));

        // Keep the native title bar: the previous ExtendsContentIntoTitleBar
        // with no drag region hid the title and made the window hard to move.
        Closed += (s, e) =>
        {
            if (!_state.Onboarded)
            {
                // If user closes without completing, don't mark as onboarded
            }
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private void GoBack()
    {
        if (_currentStep > 0)
        {
            _currentStep--;
            NavigateToStep(_currentStep);
        }
    }

    private void GoNext()
    {
        if (_currentStep < _steps.Length - 1)
        {
            _currentStep++;
            NavigateToStep(_currentStep);
        }
        else
        {
            CompleteOnboarding();
        }
    }

    private void NavigateToStep(int step)
    {
        _backButton.IsEnabled = step > 0;
        _nextButton.Content = step == _steps.Length - 1 ? "Finish" : "Continue";

        Page page = step switch
        {
            0 => new WelcomeStepPage(),
            1 => new PermissionsStepPage(),
            2 => new ModelsStepPage(),
            3 => new VoiceStepPage(),
            4 => new ShortcutsStepPage(),
            5 => new DisclosureStepPage(),
            6 => new DoneStepPage(),
            _ => new WelcomeStepPage()
        };

        // The pages are built in code, so the XAML type provider does not know
        // them and Frame.Navigate would have to activate them by reflection.
        _frame.Content = page;
        UpdateProgressIndicators(step);
    }

    private void UpdateProgressIndicators(int activeStep)
    {
        var active = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"];
        var done = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryDarkBrush"];
        var inactive = (SolidColorBrush)Application.Current.Resources["BorderBrush"];

        for (int i = 0; i < _stepDots.Count; i++)
        {
            _stepDots[i].Background = i == activeStep ? active : i < activeStep ? done : inactive;
        }

        for (int i = 0; i < _stepLines.Count; i++)
        {
            _stepLines[i].Background = i < activeStep ? active : inactive;
        }
    }

    private void CompleteOnboarding()
    {
        _state.Onboarded = true;
        _state.Reconnect();
        Close();
    }
}

// Step Pages
public sealed partial class WelcomeStepPage : Page
{
    public WelcomeStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var stack = new StackPanel { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(24) };

        stack.Children.Add(new Border
        {
            Width = 120,
            Height = 120,
            CornerRadius = new CornerRadius(60),
            Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
            Child = new TextBlock { Text = "🤖", FontSize = 48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Welcome to VoxClick",
            FontSize = 28,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new TextBlock
        {
            Text = "The open-source voice and screen agent that works with any model. Talk, it clicks.",
            FontSize = 16,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        stack.Children.Add(new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius(12),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock { Text = "What VoxClick does", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                new TextBlock { Text = "• Streams your screen and voice to any AI model", FontSize = 13, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "• Acts while you're still speaking", FontSize = 13, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "• Works with OpenAI, Anthropic, Gemini, OpenRouter, local models", FontSize = 13, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "• Runs in background while you keep working", FontSize = 13, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "• Esc twice stops everything instantly", FontSize = 13, TextWrapping = TextWrapping.Wrap },
            }}
        });

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

public sealed partial class PermissionsStepPage : Page
{
    public PermissionsStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var stack = new StackPanel { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(24) };

        stack.Children.Add(new TextBlock
        {
            Text = "Permissions",
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new TextBlock
        {
            Text = "VoxClick needs these permissions to work:",
            FontSize = 14,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center
        });

        var permissions = new[]
        {
            ("Screen Capture", "See your screen to understand what's happening", "🖥️"),
            ("Microphone", "Hear your voice commands (hold Ctrl+Space)", "🎤"),
            ("Input Injection", "Click, type, and press keys for you", "⌨️"),
        };

        foreach (var (name, desc, icon) in permissions)
        {
            stack.Children.Add(new Border
            {
                Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
                CornerRadius = new CornerRadius(12),
                BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children =
                {
                    new TextBlock { Text = icon, FontSize = 28, VerticalAlignment = VerticalAlignment.Center },
                    new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4, Children =
                    {
                        new TextBlock { Text = name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                        new TextBlock { Text = desc, FontSize = 13, Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"] }
                    }}
                }}
            });
        }

        stack.Children.Add(new TextBlock
        {
            Text = "On Windows, these work automatically. No system prompts needed.",
            FontSize = 13,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Green),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

public sealed partial class ModelsStepPage : Page
{
    private AppState? _state;
    private ComboBox _providerCombo = null!;
    private ComboBox _modelCombo = null!;
    private TextBox _keyBox = null!;
    private TextBlock _keyHint = null!;

    public ModelsStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var stack = new StackPanel { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(24) };

        stack.Children.Add(new TextBlock
        {
            Text = "Pick a Model",
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Choose your AI provider and model. One OpenRouter key gives you most models.",
            FontSize = 14,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
        {
            new TextBlock { Text = "Provider:", VerticalAlignment = VerticalAlignment.Center, Width = 80 },
            CreateProviderCombo()
        }});

        stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
        {
            new TextBlock { Text = "Model:", VerticalAlignment = VerticalAlignment.Center, Width = 80 },
            CreateModelCombo()
        }});

        _keyBox = new TextBox { Width = 280, PlaceholderText = "Paste your API key here (saved securely)" };
        stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
        {
            new TextBlock { Text = "API Key:", VerticalAlignment = VerticalAlignment.Center, Width = 80 },
            _keyBox
        }});

        _keyHint = new TextBlock { FontSize = 12, Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"], TextWrapping = TextWrapping.Wrap };
        stack.Children.Add(_keyHint);

        stack.Children.Add(new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius(12),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock { Text = "No API key? Try these:", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                new Button { Content = "Use Demo Model (no key, offline)", Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Stretch }.Also(b => b.Click += (s, e) => UseDemo()),
                new Button { Content = "Use ChatGPT Plan (install Codex CLI)", Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Stretch }.Also(b => b.Click += (s, e) => UseChatGPT()),
                new Button { Content = "Use Local Model (Ollama/LM Studio)", Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Stretch }.Also(b => b.Click += (s, e) => UseLocal()),
            }}
        });

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement CreateProviderCombo()
    {
        _providerCombo = new ComboBox
        {
            Width = 280,
            ItemsSource = new[] { "OpenRouter", "OpenAI", "Anthropic", "Gemini", "DeepSeek", "Vercel", "Ollama", "LM Studio", "vLLM", "ChatGPT", "Demo" }
        };
        _providerCombo.SelectionChanged += ProviderCombo_SelectionChanged;
        return _providerCombo;
    }

    private UIElement CreateModelCombo()
    {
        _modelCombo = new ComboBox
        {
            Width = 280,
            IsEditable = true
        };
        return _modelCombo;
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
                state.Provider = provider;
                state.Model = BrainLaunch.DefaultModelForProvider(provider);
                UpdateKeyHint();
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

    private void UpdateKeyHint()
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;

        var providerInfo = BrainLaunch.ProviderForName(state.Provider);
        if (providerInfo?.KeyAccount != null)
        {
            _keyHint.Text = $"This model needs a {providerInfo.KeyAccount}. Paste it above or save it in Windows Credential Manager.";
        }
        else
        {
            _keyHint.Text = $"{providerInfo?.Name ?? "This provider"} needs no API key.";
        }
    }

    private void UseDemo()
    {
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            state.Provider = "Demo";
            state.Model = "demo";
            _providerCombo.SelectedItem = "Demo";
            _modelCombo.SelectedItem = "demo";
            _keyBox.Text = "";
            UpdateKeyHint();
        }
    }

    private void UseChatGPT()
    {
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            state.Provider = "ChatGPT";
            state.Model = "chatgpt";
            _providerCombo.SelectedItem = "ChatGPT";
            _modelCombo.SelectedItem = "chatgpt";
            _keyBox.Text = "";
            UpdateKeyHint();
        }
    }

    private void UseLocal()
    {
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            state.Provider = "Ollama";
            state.Model = "llama3.1";
            _providerCombo.SelectedItem = "Ollama";
            _modelCombo.SelectedItem = "llama3.1";
            _keyBox.Text = "";
            UpdateKeyHint();
        }
    }
}

public sealed partial class VoiceStepPage : Page
{
    public VoiceStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var stack = new StackPanel { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(24) };

        stack.Children.Add(new TextBlock
        {
            Text = "Voice Settings",
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Configure how VoxClick hears and speaks.",
            FontSize = 14,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius(12),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 12, Children =
            {
                new ToggleSwitch { Header = "Voice stays on this PC", OnContent = "Local (Whisper)", OffContent = "Cloud", IsOn = false }.Also(t => t.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding { Source = App.Current.GetService<AppState>(), Path = new PropertyPath(nameof(AppState.VoiceLocal)), Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay })),
                new TextBlock { Text = "When on, speech-to-text runs locally. No audio leaves this computer.", FontSize = 12, Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"], TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
                {
                    new TextBlock { Text = "Language:", VerticalAlignment = VerticalAlignment.Center, Width = 100 },
                    new ComboBox { Width = 200, ItemsSource = new[] { "Auto", "English", "Spanish", "French", "German", "Portuguese", "Chinese", "Japanese", "Korean" }, SelectedIndex = 0 }.Also(cb => cb.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding { Source = App.Current.GetService<AppState>(), Path = new PropertyPath(nameof(AppState.VoiceLanguage)), Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay }))
                }},
                new ToggleSwitch { Header = "Speak replies aloud", OnContent = "On", OffContent = "Off", IsOn = false }.Also(t => t.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding { Source = App.Current.GetService<AppState>(), Path = new PropertyPath(nameof(AppState.VoiceOn)), Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay })),
            }}
        });

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

public sealed partial class ShortcutsStepPage : Page
{
    private readonly Dictionary<string, TextBlock> _valueTexts = new();

    public ShortcutsStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var state = App.Current.GetService<AppState>();
        var stack = new StackPanel { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(24) };

        stack.Children.Add(new TextBlock
        {
            Text = "Shortcuts",
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Customize your global hotkeys.",
            FontSize = 14,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new Border
        {
            Width = 400,
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius(12),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 12, Children =
            {
                CreateShortcutRow("Talk (hold)", "Talk", state?.Companion.Talk.Display ?? "Ctrl+Space"),
                CreateShortcutRow("Open command box", "Open", state?.Companion.Open?.Display ?? "None"),
                CreateShortcutRow("Extra stop key", "Stop", state?.Companion.Stop?.Display ?? "None"),
            }}
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Hold the Talk shortcut to speak. Tap Open to show the command box. Esc twice always stops everything.",
            FontSize = 13,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement CreateShortcutRow(string label, string propertyName, string shortcut)
    {
        // A Grid with a star-sized label column: fixed widths used to add up
        // to more than the card's inner width and pushed the Change button
        // past the right edge, where it was clipped to "Char".
        var grid = new Grid { ColumnSpacing = 8 };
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
            Text = shortcut,
            FontFamily = new FontFamily("Consolas"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        _valueTexts[propertyName] = valueText;

        var valueBox = new Border
        {
            Width = 136,
            Height = 36,
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceBrush"],
            CornerRadius = new CornerRadius(6),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Child = valueText
        };
        Grid.SetColumn(valueBox, 1);
        grid.Children.Add(valueBox);

        var changeButton = new Button
        {
            Content = "Change",
            Padding = new Thickness(12, 4, 12, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        changeButton.Click += (s, e) => OpenPicker(propertyName, label);
        Grid.SetColumn(changeButton, 2);
        grid.Children.Add(changeButton);

        return grid;
    }

    private void OpenPicker(string propertyName, string label)
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;
        ShortcutPickerWindow.Show(state, propertyName, label, RefreshValues);
    }

    private void RefreshValues()
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;
        if (_valueTexts.TryGetValue("Talk", out var talk)) talk.Text = state.Companion.Talk.Display;
        if (_valueTexts.TryGetValue("Open", out var open)) open.Text = state.Companion.Open?.Display ?? "None";
        if (_valueTexts.TryGetValue("Stop", out var stop)) stop.Text = state.Companion.Stop?.Display ?? "None";
    }
}

public sealed partial class DisclosureStepPage : Page
{
    public DisclosureStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var stack = new StackPanel { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(24) };

        stack.Children.Add(new TextBlock
        {
            Text = "Data Sharing",
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Review what VoxClick sends and to whom.",
            FontSize = 14,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center
        });

        var state = App.Current.GetService<AppState>();
        var recipients = state?.GetRecipients(true) ?? new[] { "OpenRouter", "Google", "OpenAI" };

        var recipientsPanel = new StackPanel { Spacing = 4 };
        foreach (var r in recipients)
        {
            recipientsPanel.Children.Add(new TextBlock { Text = $"• {r}", FontSize = 13 });
        }

        stack.Children.Add(new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius(12),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 12, Children =
            {
                new TextBlock { Text = "While VoxClick runs, it streams your screen, voice, and app text to:", FontSize = 13, TextWrapping = TextWrapping.Wrap },
                recipientsPanel,
                new TextBlock { Text = "You can change this in Settings > Privacy.", FontSize = 12, Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"] }
            }}
        });

        stack.Children.Add(new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Child = new TextBlock { Text = "I understand and accept", FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center }
        }.Also(b => b.PointerPressed += (s, e) => AcceptDisclosure()));

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void AcceptDisclosure()
    {
        var state = App.Current.GetService<AppState>();
        state?.AcceptDisclosure();
    }
}

public sealed partial class DoneStepPage : Page
{
    public DoneStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var stack = new StackPanel { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(24) };

        stack.Children.Add(new Border
        {
            Width = 100,
            Height = 100,
            CornerRadius = new CornerRadius(50),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Green),
            Child = new TextBlock { Text = "✓", FontSize = 48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }
        });

        stack.Children.Add(new TextBlock
        {
            Text = "You're All Set!",
            FontSize = 28,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextAlignment = TextAlignment.Center
        });

        stack.Children.Add(new TextBlock
        {
            Text = "VoxClick is ready. Click the tray icon or press Ctrl+Shift+Space to open the command box. Hold Ctrl+Space to talk.",
            FontSize = 14,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"],
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        stack.Children.Add(new Border
        {
            Background = (SolidColorBrush)Application.Current.Resources["SurfaceElevatedBrush"],
            CornerRadius = new CornerRadius(12),
            BorderBrush = (SolidColorBrush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock { Text = "Try saying:", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                new TextBlock { Text = "\"Open Notepad\"", FontSize = 13, FontFamily = new FontFamily("Consolas") },
                new TextBlock { Text = "\"Type hello world\"", FontSize = 13, FontFamily = new FontFamily("Consolas") },
                new TextBlock { Text = "\"Scroll down\"", FontSize = 13, FontFamily = new FontFamily("Consolas") },
                new TextBlock { Text = "\"Click the search box\"", FontSize = 13, FontFamily = new FontFamily("Consolas") },
            }}
        });

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}