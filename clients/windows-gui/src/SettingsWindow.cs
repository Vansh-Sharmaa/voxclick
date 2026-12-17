using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Freefall.Windows.UI;

public sealed partial class SettingsWindow : Window
{
    private const int WindowWidth = 760;
    private const int WindowHeight = 560;

    private readonly AppState _state;
    private NavigationView _navView = null!;
    private Frame _contentFrame = null!;

    public SettingsWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        SetupWindow();
        CaptureExclusion.Apply(this);
    }

    private void InitializeComponent()
    {
        Title = "VoxClick Settings";
        SystemBackdrop = new MicaBackdrop();
        
        this.SetSize(WindowWidth, WindowHeight);

        _navView = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            OpenPaneLength = 190,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            IsPaneToggleButtonVisible = false,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 17, 19, 24))
        };

        var items = new (string Label, string Tag, Symbol Icon)[]
        {
            ("Connection", "ConnectionSettings", Symbol.Globe),
            ("Permissions", "PermissionsSettings", Symbol.Permissions),
            ("Preferences", "PreferencesSettings", Symbol.Setting),
            ("History", "HistorySettings", Symbol.Clock),
            ("App Notes", "AppNotesSettings", Symbol.Edit),
            ("Practice", "PracticeSettings", Symbol.Play),
            ("General", "GeneralSettings", Symbol.Home),
            ("Models", "ModelsSettings", Symbol.Library),
            ("Voice", "VoiceSettings", Symbol.Microphone),
            ("Safety", "SafetySettings", Symbol.ProtectedDocument),
            ("Privacy", "PrivacySettings", Symbol.Permissions),
            ("Shortcuts", "ShortcutsSettings", Symbol.Keyboard),
            ("Advanced", "AdvancedSettings", Symbol.Manage),
        };
        foreach (var (label, tag, icon) in items)
        {
            _navView.MenuItems.Add(new NavigationViewItem
            {
                Content = label,
                Tag = tag,
                Icon = new SymbolIcon(icon)
            });
        }

        _contentFrame = new Frame();
        _navView.Content = _contentFrame;
        _navView.SelectionChanged += NavView_SelectionChanged;

        var cancelButton = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(16, 8, 16, 8)
        };
        cancelButton.Click += (s, e) => Close();

        var saveButton = new Button
        {
            Content = "Save changes",
            Style = Application.Current.Resources["AccentButtonStyle"] as Style,
            Padding = new Thickness(16, 8, 16, 8)
        };
        saveButton.Click += (s, e) => Close();

        var footerGrid = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 17, 19, 24)),
            BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 42, 47, 58)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 12, 24, 16),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };
        Grid.SetColumn(cancelButton, 0);
        cancelButton.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(saveButton, 1);
        footerGrid.Children.Add(cancelButton);
        footerGrid.Children.Add(saveButton);

        var mainGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto }
            }
        };
        Grid.SetRow(_navView, 0);
        Grid.SetRow(footerGrid, 1);
        mainGrid.Children.Add(_navView);
        mainGrid.Children.Add(footerGrid);

        Content = mainGrid;

        // Navigate to first item
        _navView.SelectedItem = _navView.MenuItems[0];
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
            "Connection" => Symbol.Globe,
            "Permissions" => Symbol.Permissions,
            "Preferences" => Symbol.Setting,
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

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            Page? page = tag switch
            {
                "ConnectionSettings" => new ConnectionSettingsPage(_state),
                "PermissionsSettings" => new PermissionsSettingsPage(_state),
                "PreferencesSettings" => new PreferencesSettingsPage(_state),
                "HistorySettings" => new HistorySettingsPage(_state),
                "AppNotesSettings" => new AppNotesSettingsPage(),
                "PracticeSettings" => new PracticeSettingsPage(_state),
                "GeneralSettings" => new GeneralSettingsPage(),
                "ModelsSettings" => new ModelsSettingsPage(),
                "VoiceSettings" => new VoiceSettingsPage(),
                "SafetySettings" => new SafetySettingsPage(),
                "PrivacySettings" => new PrivacySettingsPage(),
                "ShortcutsSettings" => new ShortcutsSettingsPage(),
                "AdvancedSettings" => new AdvancedSettingsPage(),
                _ => null
            };
            if (page != null)
            {
                _contentFrame.Content = page;
            }
        }
    }
}

// Settings Pages
public sealed partial class ConnectionSettingsPage : Page
{
    private readonly AppState _state;

    public ConnectionSettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 16 };

        // Provider
        var providerCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var providers = new[]
        {
            "Google Gemini",
            "Gemini Live · Google AI Studio",
            "OpenAI",
            "Anthropic",
            "OpenRouter",
            "DeepSeek",
            "Ollama (Local)"
        };
        foreach (var p in providers) providerCombo.Items.Add(p);
        var savedProvider = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("Provider", providers[0]);
        providerCombo.SelectedItem = providers.Contains(savedProvider) ? savedProvider : providers[0];
        providerCombo.SelectionChanged += (s, e) =>
        {
            if (providerCombo.SelectedItem is string val)
            {
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("Provider", val);
                if (_state != null) _state.Provider = val;
            }
        };
        stack.Children.Add(CreateLabeledControl("Provider", providerCombo));

        // API Key
        var keyBox = new PasswordBox
        {
            PlaceholderText = "Saved in your key store",
            Password = CredentialManager.Read("GEMINI_API_KEY")
                ?? ((Application.Current as App)?.GetService<SettingsManager>()!).Get("ApiKey", "")
        };
        keyBox.PasswordChanged += (s, e) =>
        {
            ((Application.Current as App)?.GetService<SettingsManager>()!).Set("ApiKey", keyBox.Password);
            if (!string.IsNullOrWhiteSpace(keyBox.Password))
                CredentialManager.Write("GEMINI_API_KEY", keyBox.Password);
        };
        stack.Children.Add(CreateLabeledControl("API Key", keyBox));

        // Model
        var modelCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var models = new[]
        {
            "gemini-3.1-flash-lite",
            "gemini-2.5-flash",
            "gemini-2.5-pro",
            "gemini-4-live · Voice",
            "gemini-3.8-live · Voice",
            "gpt-4o",
            "gpt-4o-realtime",
            "claude-3-7-sonnet"
        };
        foreach (var m in models) modelCombo.Items.Add(m);
        var savedModel = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("Model", models[0]);
        modelCombo.SelectedItem = models.Contains(savedModel) ? savedModel : models[0];
        modelCombo.SelectionChanged += (s, e) =>
        {
            if (modelCombo.SelectedItem is string val)
            {
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("Model", val);
                if (_state != null) _state.Model = val;
            }
        };
        stack.Children.Add(CreateLabeledControl("Model", modelCombo));

        // Base URL
        var baseUrlBox = new TextBox
        {
            PlaceholderText = "Optional custom endpoint URL",
            Text = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("BaseUrl", "")
        };
        baseUrlBox.TextChanged += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("BaseUrl", baseUrlBox.Text);
        stack.Children.Add(CreateLabeledControl("Base URL", baseUrlBox));

        // Language
        var langCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var languages = new[] { "Auto-detect", "English", "Spanish", "French", "German", "Japanese", "Chinese", "Hindi" };
        foreach (var l in languages) langCombo.Items.Add(l);
        var savedLang = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("Language", languages[0]);
        langCombo.SelectedItem = languages.Contains(savedLang) ? savedLang : languages[0];
        langCombo.SelectionChanged += (s, e) =>
        {
            if (langCombo.SelectedItem is string val)
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("Language", val);
        };
        stack.Children.Add(CreateLabeledControl("Language", langCombo));

        // Processing speed
        var speedCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var speeds = new[] { "Balanced", "Fast", "Thorough" };
        foreach (var sp in speeds) speedCombo.Items.Add(sp);
        var savedSpeed = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("ProcessingSpeed", speeds[0]);
        speedCombo.SelectedItem = speeds.Contains(savedSpeed) ? savedSpeed : speeds[0];
        speedCombo.SelectionChanged += (s, e) =>
        {
            if (speedCombo.SelectedItem is string val)
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("ProcessingSpeed", val);
        };
        stack.Children.Add(CreateLabeledControl("Processing speed", speedCombo));

        // Use local Whisper for voice
        var whisperToggle = new ToggleSwitch
        {
            Header = "Use local Whisper for voice",
            IsOn = ((Application.Current as App)?.GetService<SettingsManager>()!).GetBool("LocalWhisper", false)
        };
        whisperToggle.Toggled += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("LocalWhisper", whisperToggle.IsOn.ToString());
        stack.Children.Add(whisperToggle);

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private static StackPanel CreateLabeledControl(string label, UIElement control)
    {
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                control
            }
        };
    }
}

public sealed partial class PermissionsSettingsPage : Page
{
    private readonly AppState _state;

    public PermissionsSettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 16 };

        var listenToggle = new ToggleSwitch
        {
            Header = "Listen automatically on launch",
            IsOn = ((Application.Current as App)?.GetService<SettingsManager>()!).GetBool("ListenOnLaunch", false)
        };
        listenToggle.Toggled += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("ListenOnLaunch", listenToggle.IsOn.ToString());
        stack.Children.Add(listenToggle);

        var shareControlsToggle = new ToggleSwitch
        {
            Header = "Share control names with the model",
            IsOn = ((Application.Current as App)?.GetService<SettingsManager>()!).GetBool("ShareControls", true)
        };
        shareControlsToggle.Toggled += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("ShareControls", shareControlsToggle.IsOn.ToString());
        stack.Children.Add(shareControlsToggle);

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }
}

public sealed partial class PreferencesSettingsPage : Page
{
    private readonly AppState _state;

    public PreferencesSettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 16 };

        var startAtLoginToggle = new ToggleSwitch
        {
            Header = "Start VoxClick at login",
            IsOn = ((Application.Current as App)?.GetService<SettingsManager>()!).GetBool("AutoStartBrain", false)
        };
        startAtLoginToggle.Toggled += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("AutoStartBrain", startAtLoginToggle.IsOn.ToString());
        stack.Children.Add(startAtLoginToggle);

        var preferencesState = App.Current.GetService<AppState>();
        var settings = App.Current.GetService<SettingsManager>()!;
        var updateToggle = new ToggleSwitch
        {
            Header = "Check GitHub daily for updates",
            IsOn = preferencesState?.UpdateDaily ?? settings.GetBool("updateDaily", true)
        };
        updateToggle.Toggled += (s, e) =>
        {
            if (preferencesState != null)
            {
                preferencesState.UpdateDaily = updateToggle.IsOn;
            }
            else
            {
                settings.Set("updateDaily", updateToggle.IsOn);
            }
        };
        stack.Children.Add(updateToggle);

        var updateStatus = new TextBlock { Text = "", FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        var downloadUpdateBtn = new Button
        {
            Content = "Download and install update",
            Visibility = Visibility.Collapsed
        };
        var checkUpdateBtn = new Button { Content = "Check for updates now" };
        checkUpdateBtn.Click += async (_, _) =>
        {
            checkUpdateBtn.IsEnabled = false;
            downloadUpdateBtn.Visibility = Visibility.Collapsed;
            updateStatus.Text = "Checking GitHub releases...";
            try
            {
                var check = await UpdateService.CheckAsync();
                switch (check.Status)
                {
                    case "available":
                        updateStatus.Text = $"VoxClick {check.Version} is available (you have {check.Current}).";
                        downloadUpdateBtn.Visibility = Visibility.Visible;
                        downloadUpdateBtn.IsEnabled = true;
                        break;
                    case "up_to_date":
                        updateStatus.Text = "VoxClick is up to date.";
                        break;
                    default:
                        updateStatus.Text = check.Message ?? "Could not check for updates.";
                        break;
                }
            }
            catch (Exception ex)
            {
                updateStatus.Text = $"Could not check for updates: {ex.Message}";
            }
            checkUpdateBtn.IsEnabled = true;
        };
        downloadUpdateBtn.Click += async (_, _) =>
        {
            downloadUpdateBtn.IsEnabled = false;
            updateStatus.Text = "Downloading and verifying the signed update...";
            try
            {
                var download = await UpdateService.DownloadAsync();
                updateStatus.Text = download.Message;
                if (download.Ok && !string.IsNullOrEmpty(download.Path))
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = download.Path,
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        updateStatus.Text = $"{download.Message} Open it yourself: {download.Path} ({ex.Message})";
                    }
                }
                else
                {
                    downloadUpdateBtn.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                updateStatus.Text = $"Could not download the update: {ex.Message}";
                downloadUpdateBtn.IsEnabled = true;
            }
        };
        stack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { checkUpdateBtn, downloadUpdateBtn, updateStatus }
        });

        // Reply and command language (session language).
        if (preferencesState != null)
        {
            var replyCombo = new ComboBox
            {
                Width = 220,
                ItemsSource = BrainLaunch.SpeechLanguages.Keys.ToArray()
            };
            replyCombo.SelectedItem = BrainLaunch.SpeechLanguageLabel(preferencesState.ReplyLanguage);
            replyCombo.SelectionChanged += (_, _) =>
            {
                if (replyCombo.SelectedItem is string label &&
                    BrainLaunch.SpeechLanguages.TryGetValue(label, out var code))
                {
                    preferencesState.ReplyLanguage = code;
                }
            };
            stack.Children.Add(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "Reply language", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    replyCombo,
                    new TextBlock
                    {
                        Text = "The language VoxClick replies and plans instant commands in. Auto follows your speech language.",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            });
        }

        var slowMouseToggle = new ToggleSwitch
        {
            Header = "Slower mouse movement",
            IsOn = ((Application.Current as App)?.GetService<SettingsManager>()!).GetBool("SlowerMouse", false)
        };
        slowMouseToggle.Toggled += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("SlowerMouse", slowMouseToggle.IsOn.ToString());
        stack.Children.Add(slowMouseToggle);

        // Pointer mode
        var pointerCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var pointerModes = new[] { "Direct", "Smooth", "Instant" };
        foreach (var pm in pointerModes) pointerCombo.Items.Add(pm);
        var savedPointer = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("PointerMode", pointerModes[0]);
        pointerCombo.SelectedItem = pointerModes.Contains(savedPointer) ? savedPointer : pointerModes[0];
        pointerCombo.SelectionChanged += (s, e) =>
        {
            if (pointerCombo.SelectedItem is string val)
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("PointerMode", val);
        };
        stack.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Pointer mode", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                pointerCombo
            }
        });

        // Review mode
        var reviewCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var reviewModes = new[] { "Ask before acting", "Auto-approve safe actions", "Always ask" };
        foreach (var rm in reviewModes) reviewCombo.Items.Add(rm);
        var savedReview = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("ReviewMode", reviewModes[0]);
        reviewCombo.SelectedItem = reviewModes.Contains(savedReview) ? savedReview : reviewModes[0];
        reviewCombo.SelectionChanged += (s, e) =>
        {
            if (reviewCombo.SelectedItem is string val)
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("ReviewMode", val);
        };
        stack.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Review mode", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                reviewCombo
            }
        });

        // Custom instructions
        var instructionsBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 90,
            PlaceholderText = "Add custom instructions for the assistant...",
            Text = ((Application.Current as App)?.GetService<SettingsManager>()!).Get("CustomInstructions", "")
        };
        instructionsBox.TextChanged += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("CustomInstructions", instructionsBox.Text);
        stack.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Custom instructions", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                instructionsBox
            }
        });

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }
}

public sealed partial class PracticeSettingsPage : Page
{
    private readonly AppState _state;

    public PracticeSettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(new TextBlock
        {
            Text = "Interactive Practice Sandbox",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Test voice or typed commands safely here (try: \"click Test Button\", \"show numbers\", or \"click here\").",
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        });

        var status = new TextBlock { Text = "Waiting for action...", FontSize = 13 };
        var testBtn = new Button { Content = "Test Button" };
        testBtn.Click += (_, _) => status.Text = "Test Button clicked!";

        var toggle = new ToggleSwitch { Header = "Sample Switch" };
        toggle.Toggled += (_, _) => status.Text = $"Sample Switch: {(toggle.IsOn ? "ON" : "OFF")}";

        var sampleBox = new TextBox { PlaceholderText = "Sample input box..." };
        var runDemoBtn = new Button
        {
            Content = "Run \"click Test Button\"",
            Style = Application.Current.Resources["AccentButtonStyle"] as Style
        };
        runDemoBtn.Click += (_, _) => _state.Ask("click Test Button");

        stack.Children.Add(testBtn);
        stack.Children.Add(toggle);
        stack.Children.Add(sampleBox);
        stack.Children.Add(runDemoBtn);
        stack.Children.Add(status);

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }
}

public sealed partial class HistorySettingsPage : Page
{
    private readonly AppState _state;

    public HistorySettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24)
        };

        var stack = new StackPanel { Spacing = 12 };
        var searchBox = new TextBox { PlaceholderText = "Search command history..." };
        var list = new StackPanel { Spacing = 6 };

        void Render(string filter)
        {
            list.Children.Clear();
            var items = _state.Tasks.Where(t =>
                string.IsNullOrWhiteSpace(filter) ||
                t.Title.Contains(filter, StringComparison.OrdinalIgnoreCase));
            foreach (var t in items)
            {
                list.Children.Add(new TextBlock
                {
                    Text = $"{t.Title}  ({t.State} · {t.Mode} · {t.Duration:F0}s)",
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            if (list.Children.Count == 0)
            {
                list.Children.Add(new TextBlock { Text = "No matching history.", Opacity = 0.6 });
            }
        }

        searchBox.TextChanged += (_, _) => Render(searchBox.Text);
        Render("");

        stack.Children.Add(searchBox);
        stack.Children.Add(list);
        scrollViewer.Content = stack;
        Content = scrollViewer;
    }
}

public sealed partial class AppNotesSettingsPage : Page
{
    private static string NotesPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Freefall", "app_notes.txt");

    public AppNotesSettingsPage()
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

        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(new TextBlock
        {
            Text = "Per-App Notes & Context",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var notesBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 240,
            PlaceholderText = "Add notes for apps (e.g. Brave: always open YouTube in new tab)...",
            Text = System.IO.File.Exists(NotesPath) ? System.IO.File.ReadAllText(NotesPath) : ""
        };
        notesBox.TextChanged += (_, _) =>
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(NotesPath);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(NotesPath, notesBox.Text);
            }
            catch { }
        };
        stack.Children.Add(notesBox);
        scrollViewer.Content = stack;
        Content = scrollViewer;
    }
}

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
    private TextBlock _providerKeyLabel = null!;
    private PasswordBox _providerKeyBox = null!;
    private TextBlock _providerKeySaved = null!;
    private PasswordBox _openAiKeyBox = null!;
    private TextBlock _openAiKeyStatus = null!;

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
            _keyStatusText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap }
        }));

        // API keys, stored in Windows Credential Manager
        _providerKeyLabel = new TextBlock { Text = "OPENROUTER_API_KEY", Width = 180, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas"), FontSize = 12 };
        _providerKeyBox = new PasswordBox { Width = 280, PlaceholderText = "Paste your API key", PasswordChar = "•" };
        _providerKeySaved = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap };
        _openAiKeyBox = new PasswordBox { Width = 280, PlaceholderText = "Paste your OpenAI key", PasswordChar = "•" };
        _openAiKeyStatus = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap };

        var providerKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        providerKeyRow.Children.Add(_providerKeyLabel);
        providerKeyRow.Children.Add(_providerKeyBox);
        providerKeyRow.Children.Add(SaveKeyButton("Save", () => SaveKey(_providerKeyLabel.Text, _providerKeyBox, _providerKeySaved)));

        var openAiKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        openAiKeyRow.Children.Add(new TextBlock { Text = "OPENAI_API_KEY", Width = 180, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas"), FontSize = 12 });
        openAiKeyRow.Children.Add(_openAiKeyBox);
        openAiKeyRow.Children.Add(SaveKeyButton("Save", () => SaveKey("OPENAI_API_KEY", _openAiKeyBox, _openAiKeyStatus)));

        stack.Children.Add(CreateSection("API Keys", new UIElement[]
        {
            new TextBlock { Text = "Keys are stored in Windows Credential Manager and passed only to the brain process. Speech to text and the safety check use OPENAI_API_KEY, unless you pick another speech engine in Settings > Voice.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
            providerKeyRow,
            _providerKeySaved,
            openAiKeyRow,
            _openAiKeyStatus,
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

        Loaded += (_, _) => UpdateKeyStatus();

        scrollViewer.Content = stack;
        Content = scrollViewer;
    }

    private UIElement CreateProviderCombo()
    {
        _providerCombo = new ComboBox
        {
            Width = 280,
            ItemsSource = new[] { "OpenRouter", "OpenAI", "Anthropic", "Gemini", "DeepSeek", "Vercel", "Ollama", "LM Studio", "vLLM", "ChatGPT", "Demo", "Local only (no key, no network)" },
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
            "Local only (no key, no network)" => new[] { "local" },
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
            _providerKeyLabel.Text = providerInfo.KeyAccount;
            _keyStatusText.Text = hasKey 
                ? $"✓ Key for {providerInfo.Name} is saved in Windows Credential Manager"
                : $"✗ No {providerInfo.KeyAccount} saved. Paste your {providerInfo.Name} key below and click Save.";
            _keyStatusText.Foreground = new SolidColorBrush(hasKey ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.Red);
        }
        else
        {
            _providerKeyLabel.Text = "No key needed";
            _keyStatusText.Text = $"{providerInfo?.Name ?? "This provider"} needs no API key (local or built-in).";
            _keyStatusText.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Green);
        }

        if (_openAiKeyStatus != null)
        {
            var hasOpenAi = state.HasOpenAIKey();
            _openAiKeyStatus.Text = hasOpenAi
                ? "✓ OPENAI_API_KEY is saved."
                : "✗ No OPENAI_API_KEY saved. Voice and the safety check need it, or pick another speech engine in Settings > Voice.";
            _openAiKeyStatus.Foreground = new SolidColorBrush(hasOpenAi ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.Red);
        }
    }

    private static Button SaveKeyButton(string label, Action onClick)
    {
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(14, 6, 14, 6),
            Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderThickness = new Thickness(0)
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void SaveKey(string envVar, PasswordBox box, TextBlock status)
    {
        var key = box.Password.Trim();
        if (key.Length == 0)
        {
            status.Text = "Paste a key first.";
            status.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Red);
            return;
        }

        if (!CredentialManager.Write(envVar, key))
        {
            status.Text = $"Windows did not save {envVar}.";
            status.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Red);
            return;
        }

        box.Password = "";
        status.Text = $"✓ {envVar} saved. Restarting the brain to use it...";
        status.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Green);
        App.Current.GetService<AppState>()?.ApplyKeyChange();
        UpdateKeyStatus();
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

        var voiceState = App.Current.GetService<AppState>();

        var engineCombo = new ComboBox
        {
            Width = 300,
            ItemsSource = BrainLaunch.SpeechEngines.Keys.ToArray()
        };
        engineCombo.SelectedItem = BrainLaunch.SpeechEngineLabel(voiceState?.VoiceEngine);
        engineCombo.SelectionChanged += (_, _) =>
        {
            if (engineCombo.SelectedItem is string label && BrainLaunch.SpeechEngines.TryGetValue(label, out var spec))
            {
                if (App.Current.GetService<AppState>() is { } state) state.VoiceEngine = spec;
            }
        };

        var languageCombo = new ComboBox
        {
            Width = 200,
            ItemsSource = BrainLaunch.SpeechLanguages.Keys.ToArray()
        };
        languageCombo.SelectedItem = BrainLaunch.SpeechLanguageLabel(voiceState?.VoiceLanguage);
        languageCombo.SelectionChanged += (_, _) =>
        {
            if (languageCombo.SelectedItem is string label && BrainLaunch.SpeechLanguages.TryGetValue(label, out var code))
            {
                if (App.Current.GetService<AppState>() is { } state) state.VoiceLanguage = code;
            }
        };

        var engineRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        engineRow.Children.Add(new TextBlock { Text = "STT Engine", VerticalAlignment = VerticalAlignment.Center, Width = 180 });
        engineRow.Children.Add(engineCombo);

        var languageRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        languageRow.Children.Add(new TextBlock { Text = "Language", VerticalAlignment = VerticalAlignment.Center, Width = 180 });
        languageRow.Children.Add(languageCombo);

        stack.Children.Add(CreateSection("Speech to Text", new UIElement[]
        {
            CreateToggleSetting("Voice stays on this PC (local Whisper)", "VoiceLocal"),
            languageRow,
            engineRow,
            new TextBlock { Text = "Cloud engines need their key in Settings > Models (OpenAI, DeepSeek or Gemini). The local Whisper server needs a Whisper server on 127.0.0.1:8178. On-device models (Parakeet, Canary, Whisper) need no key and no server. When 'Voice stays on this PC' is on, the local Whisper server is always used.", FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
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

        var modelsPanel = new StackPanel { Spacing = 8 };
        var modelsStatus = new TextBlock
        {
            Text = "Checking installed models...",
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            TextWrapping = TextWrapping.Wrap
        };
        stack.Children.Add(CreateSection("Speech Models (Local)", new UIElement[]
        {
            new TextBlock { Text = "Download models for offline speech-to-text. Models stay on this PC and need no API key.", FontSize = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray), TextWrapping = TextWrapping.Wrap },
            modelsPanel,
            modelsStatus
        }));

        scrollViewer.Content = stack;
        Content = scrollViewer;

        Loaded += async (_, _) => await RefreshModelsAsync(modelsPanel, modelsStatus);
    }

    private static async Task RefreshModelsAsync(StackPanel panel, TextBlock status)
    {
        var result = await SpeechModels.StatusAsync();
        panel.Children.Clear();
        if (result == null)
        {
            status.Text = "The brain's Python was not found; local models cannot be managed.";
            return;
        }

        status.Text = result.Runtime
            ? "Models download from Hugging Face and stay on this PC."
            : result.Error ?? "The local speech runtime is not installed with this brain.";

        foreach (var (spec, label, detail) in SpeechModels.Catalog)
        {
            var state = result.Models.TryGetValue(spec, out var value) ? value : "missing";
            var ready = state == "ready";

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = detail, Width = 190, FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });

            var stateText = new TextBlock
            {
                Text = ready ? "Ready" : "Not downloaded",
                Width = 110,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(ready ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.Gray)
            };
            row.Children.Add(stateText);

            var actionButton = new Button
            {
                Content = ready ? "Remove" : "Download",
                Padding = new Thickness(12, 6, 12, 6),
                IsEnabled = result.Runtime
            };
            actionButton.Click += async (_, _) =>
            {
                actionButton.IsEnabled = false;
                stateText.Text = ready ? "Removing..." : "Downloading...";
                var (ok, message) = ready
                    ? await SpeechModels.RemoveAsync(spec)
                    : await SpeechModels.InstallAsync(spec);
                if (ok && !ready && App.Current.GetService<AppState>() is { } voiceState)
                {
                    voiceState.VoiceEngine = spec;
                    status.Text = $"{label} ready. Selected as STT engine.";
                }
                else
                {
                    status.Text = ok ? $"{label} removed." : message;
                }

                await RefreshModelsAsync(panel, status);
            };
            row.Children.Add(actionButton);

            if (ready)
            {
                var useButton = new Button { Content = "Use", Padding = new Thickness(12, 6, 12, 6) };
                useButton.Click += (_, _) =>
                {
                    if (App.Current.GetService<AppState>() is { } voiceState)
                    {
                        voiceState.VoiceEngine = spec;
                        status.Text = $"{label} selected as STT engine.";
                    }
                };
                row.Children.Add(useButton);
            }

            panel.Children.Add(row);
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

        // Approval presets (brain-side safety gate): smart | every | never.
        var safetyState = App.Current.GetService<AppState>();
        if (safetyState != null)
        {
            var approvalLabels = new Dictionary<string, string>
            {
                ["Smart — confirm risky actions only"] = "smart",
                ["Every command — confirm before each action"] = "every",
                ["Never — no confirmations (deny rules still apply)"] = "never"
            };
            var approvalCombo = new ComboBox
            {
                Width = 420,
                ItemsSource = approvalLabels.Keys.ToArray()
            };
            var currentLabel = approvalLabels.Keys.First();
            foreach (var pair in approvalLabels)
            {
                if (pair.Value == safetyState.ApprovalMode)
                {
                    currentLabel = pair.Key;
                    break;
                }
            }
            approvalCombo.SelectedItem = currentLabel;
            approvalCombo.SelectionChanged += (_, _) =>
            {
                if (approvalCombo.SelectedItem is string label &&
                    approvalLabels.TryGetValue(label, out var mode))
                {
                    safetyState.ApprovalMode = mode;
                }
            };
            stack.Children.Add(CreateSection("Approval Mode", new UIElement[]
            {
                approvalCombo,
                new TextBlock
                {
                    Text = "Smart asks before risky actions (send, delete, pay, credentials). Every asks before any action. Never turns confirmations off; blocked actions and quit/close shortcuts still ask.",
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                    TextWrapping = TextWrapping.Wrap
                }
            }));
        }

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
        // Discover running apps from the OS at runtime; nothing is hardcoded.
        try
        {
            return System.Diagnostics.Process.GetProcesses()
                .Where(p => p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.ProcessName))
                .Select(p => p.ProcessName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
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