using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Freefall.Windows.UI;

public sealed partial class SettingsWindow : Window
{
    private const int WindowWidthDip = 860;
    private const int WindowHeightDip = 620;

    private readonly AppState _state;
    private readonly Dictionary<string, NavEntry> _navEntries = new();
    private Grid? _dragRegion;
    private ContentControl _contentHost = null!;
    private string _selectedTag = "ConnectionSettings";
    private EventHandler<AppTheme>? _themeHandler;

    private sealed record NavEntry(Button Button, TextBlock Label, Border Indicator, AppIconKind Icon);

    public SettingsWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        SetupWindow();
        HookThemeChanges();
        CaptureExclusion.Apply(this);
    }

    private void InitializeComponent()
    {
        Title = "VoxClick Settings";
        _navEntries.Clear();

        var root = new Grid
        {
            Background = UiKit.Brush("AppCanvasBrush"),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };

        // Custom title bar: brand on the left, space for the system caption buttons on the right.
        var header = new Grid
        {
            Height = 46,
            Background = UiKit.Brush("AppCanvasBrush"),
        };
        _dragRegion = new Grid { Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0)) };
        header.Children.Add(_dragRegion);

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(18, 0, 140, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var badge = UiKit.IconBadge(AppIconKind.Mark, 24, accent: true, radius: 7);
        var brandName = UiKit.Text("VoxClick", UiTextStyle.BodyStrong);
        brandName.VerticalAlignment = VerticalAlignment.Center;
        var divider = new Border
        {
            Width = 1,
            Height = 14,
            Background = UiKit.Brush("AppBorderSubtleBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var sectionName = UiKit.Text("Settings", UiTextStyle.Secondary);
        sectionName.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(badge);
        brand.Children.Add(brandName);
        brand.Children.Add(divider);
        brand.Children.Add(sectionName);
        header.Children.Add(brand);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // Body: sidebar + page host.
        var body = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(210) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };

        var sidebarScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10, 10, 10, 14),
            Content = BuildSidebar(),
        };
        var sidebar = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 1, 1, 1),
            Child = sidebarScroll,
        };
        Grid.SetColumn(sidebar, 0);
        body.Children.Add(sidebar);

        _contentHost = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetColumn(_contentHost, 1);
        body.Children.Add(_contentHost);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // Footer: note on the left, Cancel / Save changes on the right.
        var cancelButton = UiKit.SecondaryButton("Cancel", () => Close());
        var saveButton = UiKit.PrimaryButton("Save changes", () => Close());
        var footerButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerButtons.Children.Add(cancelButton);
        footerButtons.Children.Add(saveButton);

        var note = UiKit.Text("Changes save automatically.", UiTextStyle.Caption);
        note.VerticalAlignment = VerticalAlignment.Center;

        var footerGrid = new Grid
        {
            Padding = new Thickness(18, 10, 18, 12),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(note, 0);
        Grid.SetColumn(footerButtons, 1);
        footerGrid.Children.Add(note);
        footerGrid.Children.Add(footerButtons);

        var footer = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footerGrid,
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        UiKit.ApplyControlResources(root);
        Content = root;

        // Select current tag after _contentHost exists.
        SelectTag(_selectedTag);
    }

    private UIElement BuildSidebar()
    {
        var stack = new StackPanel { Spacing = 2 };

        AddGroup(stack, "Setup", new (string Label, string Tag, AppIconKind Icon)[]
        {
            ("Connection", "ConnectionSettings", AppIconKind.Globe),
            ("Models", "ModelsSettings", AppIconKind.Sliders),
            ("Voice", "VoiceSettings", AppIconKind.Mic),
            ("Preferences", "PreferencesSettings", AppIconKind.Settings),
            ("General", "GeneralSettings", AppIconKind.Command),
        });
        AddGroup(stack, "Control", new (string Label, string Tag, AppIconKind Icon)[]
        {
            ("Permissions", "PermissionsSettings", AppIconKind.Shield),
            ("Shortcuts", "ShortcutsSettings", AppIconKind.Keyboard),
            ("Commands", "PersonalCommandsSettings", AppIconKind.Pointer),
            ("Practice", "PracticeSettings", AppIconKind.Play),
        });
        AddGroup(stack, "Trust", new (string Label, string Tag, AppIconKind Icon)[]
        {
            ("Safety", "SafetySettings", AppIconKind.Lock),
            ("Privacy", "PrivacySettings", AppIconKind.Eye),
            ("App Notes", "AppNotesSettings", AppIconKind.Folder),
            ("History", "HistorySettings", AppIconKind.History),
        });
        AddGroup(stack, "System", new (string Label, string Tag, AppIconKind Icon)[]
        {
            ("Advanced", "AdvancedSettings", AppIconKind.Monitor),
        });

        return stack;
    }

    private void AddGroup(StackPanel parent, string title, (string Label, string Tag, AppIconKind Icon)[] items)
    {
        var caption = UiKit.Text(title, UiTextStyle.Caption);
        caption.Margin = new Thickness(10, parent.Children.Count == 0 ? 2 : 12, 6, 4);
        parent.Children.Add(caption);

        foreach (var (label, tag, icon) in items)
        {
            parent.Children.Add(CreateNavItem(label, tag, icon));
        }
    }

    private Button CreateNavItem(string label, string tag, AppIconKind icon)
    {
        var indicator = new Border
        {
            Width = 2,
            Height = 16,
            CornerRadius = new CornerRadius(1),
            Background = UiKit.Brush("AppAccentBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var glyph = AppIcons.Create(icon, 16, UiKit.Brush("AppTextSecondaryBrush"));
        glyph.VerticalAlignment = VerticalAlignment.Center;
        glyph.Margin = new Thickness(0, 0, 10, 0);
        var labelBlock = UiKit.Text(label, UiTextStyle.Body);
        labelBlock.VerticalAlignment = VerticalAlignment.Center;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 0,
            Children = { indicator, glyph, labelBlock },
        };

        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 7, 8, 7),
            MinHeight = 34,
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
            BorderThickness = new Thickness(0),
            Content = row,
        };
        UiKit.ApplyButtonVisuals(button, UiButtonKind.Ghost, compact: false);
        button.Click += (_, _) => SelectTag(tag);

        _navEntries[tag] = new NavEntry(button, labelBlock, indicator, icon);
        return button;
    }

    private void UpdateNavStyles()
    {
        foreach (var (tag, entry) in _navEntries)
        {
            var selected = tag == _selectedTag;
            var resources = entry.Button.Resources;
            resources["ButtonBackground"] = ResolveBrush(selected ? "AppSurfaceRaisedBrush" : "Transparent");
            resources["ButtonBackgroundPointerOver"] = ResolveBrush("AppSurfaceHoverBrush");
            resources["ButtonBackgroundPressed"] = ResolveBrush("AppSurfaceSunkenBrush");
            resources["ButtonForeground"] = ResolveBrush(selected ? "AppTextPrimaryBrush" : "AppTextSecondaryBrush");
            resources["ButtonForegroundPointerOver"] = ResolveBrush("AppTextPrimaryBrush");
            resources["ButtonForegroundPressed"] = ResolveBrush("AppTextPrimaryBrush");
            entry.Button.Background = ResolveBrush(selected ? "AppSurfaceRaisedBrush" : "Transparent");
            entry.Button.Foreground = ResolveBrush(selected ? "AppTextPrimaryBrush" : "AppTextSecondaryBrush");
            entry.Label.Foreground = UiKit.Brush(selected ? "AppTextPrimaryBrush" : "AppTextSecondaryBrush");
            entry.Label.FontWeight = selected
                ? Microsoft.UI.Text.FontWeights.SemiBold
                : Microsoft.UI.Text.FontWeights.Normal;
            entry.Indicator.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static SolidColorBrush ResolveBrush(string key) =>
        string.Equals(key, "Transparent", StringComparison.Ordinal)
            ? new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0))
            : UiKit.Brush(key);

    private void SetupWindow()
    {
        UiKit.ConfigureWindow(
            this,
            "VoxClick Settings",
            WindowWidthDip,
            WindowHeightDip,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: true);
        SystemBackdrop = null;
        ApplyTitleBar();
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
            if (_themeHandler != null)
            {
                ThemeManager.ThemeChanged -= _themeHandler;
                _themeHandler = null;
            }
        };
    }

    private void RebuildForTheme()
    {
        InitializeComponent();
        ApplyTitleBar();
        ThemeManager.ApplyToWindow(this);
    }

    private void SelectTag(string tag)
    {
        if (!_navEntries.ContainsKey(tag))
        {
            tag = _navEntries.Keys.First();
        }

        _selectedTag = tag;
        UpdateNavStyles();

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
            "PersonalCommandsSettings" => new PersonalCommandsSettingsPage(_state.PersonalCommands),
            "AdvancedSettings" => new AdvancedSettingsPage(),
            _ => null
        };
        if (page != null)
        {
            _contentHost.Content = page;
        }
    }
}

/// <summary>Shared layout pieces for settings pages and onboarding cards.</summary>
internal static class SettingsUi
{
    public static ScrollViewer Page(string title, string? subtitle, params UIElement[] children)
    {
        var stack = new StackPanel
        {
            Spacing = 20,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = 600,
        };

        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(UiKit.Text(title, UiTextStyle.Title));
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            header.Children.Add(UiKit.Text(subtitle!, UiTextStyle.Secondary, wrap: true));
        }
        stack.Children.Add(header);

        foreach (var child in children)
        {
            if (child != null) stack.Children.Add(child);
        }

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(28, 22, 28, 28),
            Background = UiKit.Brush("AppCanvasBrush"),
            Content = stack,
        };
        UiKit.ApplyControlResources(scroll);
        return scroll;
    }

    public static Border Card(string title, string? description, params UIElement[] children)
    {
        var stack = new StackPanel { Spacing = 14 };
        if (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(description))
        {
            var header = new StackPanel { Spacing = 3 };
            if (!string.IsNullOrWhiteSpace(title))
            {
                header.Children.Add(UiKit.Text(title, UiTextStyle.Section));
            }
            if (!string.IsNullOrWhiteSpace(description))
            {
                header.Children.Add(UiKit.Text(description!, UiTextStyle.Meta, wrap: true));
            }
            stack.Children.Add(header);
        }
        foreach (var child in children)
        {
            if (child != null) stack.Children.Add(child);
        }

        return UiKit.Card(stack, padding: 18, radius: UiTokens.RadiusLarge, raised: false, bordered: true);
    }

    public static Border Row(string title, string? description, FrameworkElement control, AppIconKind? icon = null)
    {
        var row = UiKit.SettingRow(title, description, control, icon);
        row.Padding = new Thickness(0, 2, 0, 2);
        return row;
    }

    public static Border Divider() => UiKit.Divider();

    public static Button SmallButton(string text, Action? onClick = null, AppIconKind? icon = null, bool primary = false)
    {
        var button = primary ? UiKit.PrimaryButton(text, onClick, icon) : UiKit.SecondaryButton(text, onClick, icon);
        button.MinHeight = 32;
        button.Padding = new Thickness(12, 5, 12, 5);
        return button;
    }

    public static ComboBox Combo(params string[] items)
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var item in items) combo.Items.Add(item);
        UiKit.StyleSelect(combo);
        return combo;
    }

    public static TextBlock Caption(string text) => UiKit.Text(text, UiTextStyle.Caption, wrap: true);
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
        var settings = (Application.Current as App)?.GetService<SettingsManager>()!;

        // Provider — presets are only defaults. The endpoint actually used
        // is resolved dynamically (see ModelEndpoints.Resolve) from the
        // provider + Base URL + model + per-provider key below, so any
        // OpenAI-compatible server (9Router, Ollama, LM Studio, a custom
        // URL…) works without a code change.
        var providers = new[]
        {
            "Google Gemini",
            "Gemini Live · Google AI Studio",
            "OpenAI",
            "Anthropic",
            "OpenRouter",
            "DeepSeek",
            "Ollama (Local)",
            "9Router (OpenAI-compatible)",
            "OpenAI-compatible (custom)",
            "LM Studio (local)",
            "vLLM (local)"
        };
        string[] ModelsFor(string provider) => provider switch
        {
            "Google Gemini" => new[] { "gemini-3.1-flash-lite", "gemini-2.5-flash", "gemini-2.5-pro" },
            "Gemini Live · Google AI Studio" => new[] { "gemini-4-live · Voice", "gemini-3.8-live · Voice" },
            "OpenAI" => new[] { "gpt-4o", "gpt-4o-realtime", "gpt-6-luna" },
            "Anthropic" => new[] { "claude-3-7-sonnet", "claude-haiku-5-5" },
            "OpenRouter" => new[] { "anthropic/claude-haiku-5.5" },
            _ => Array.Empty<string>(), // discovered from the endpoint, or typed
        };
        string KeyAccountFor(string provider) =>
            BrainLaunch.ProviderForName(provider)?.KeyAccount ?? "GEMINI_API_KEY";
        string KeyFor(string provider)
        {
            var account = KeyAccountFor(provider);
            return CredentialManager.Read(account)
                ?? (account == "GEMINI_API_KEY" ? settings.Get("ApiKey", "") : "")
                ?? "";
        }

        var savedProvider = settings.Get("Provider", providers[0]);
        if (!providers.Contains(savedProvider)) savedProvider = providers[0];
        var providerCombo = SettingsUi.Combo(providers);
        providerCombo.SelectedItem = savedProvider;

        // API key: stored per provider account in Credential Manager (the
        // old page always wrote the Gemini account, whatever was picked).
        var keyBox = UiKit.PasswordInput("Saved in your key store", KeyFor(savedProvider));

        // Model: editable, so a router/local model id (oc-gpt, a combo, …)
        // can be typed or filled by discovery instead of fixed choices.
        var savedModel = settings.Get("Model", "");
        var modelCombo = SettingsUi.Combo(ModelsFor(savedProvider));
        modelCombo.IsEditable = true;
        if (ModelsFor(savedProvider).Contains(savedModel))
        {
            modelCombo.SelectedItem = savedModel;
        }
        else if (!string.IsNullOrWhiteSpace(savedModel))
        {
            modelCombo.Text = savedModel;
        }
        else if (ModelsFor(savedProvider).Length > 0)
        {
            modelCombo.SelectedItem = ModelsFor(savedProvider)[0];
        }

        var baseUrlBox = UiKit.TextInput(
            "e.g. http://localhost:20128/v1 (9Router) — empty = provider default",
            settings.Get("BaseUrl", ""));

        var presetBaseUrls = providers
            .Select(p => BrainLaunch.ProviderForName(p)?.DefaultBaseUrl ?? "")
            .Where(u => u.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var syncing = false;
        string CurrentModelText() =>
            (modelCombo.SelectedItem as string) ?? modelCombo.Text ?? "";

        providerCombo.SelectionChanged += (s, e) =>
        {
            if (providerCombo.SelectedItem is not string val) return;
            var mgr = (Application.Current as App)?.GetService<SettingsManager>()!;
            mgr.Set("Provider", val);
            if (_state != null) _state.Provider = val;

            syncing = true;
            try
            {
                var info = BrainLaunch.ProviderForName(val);
                keyBox.Password = KeyFor(val);
                if (string.IsNullOrWhiteSpace(baseUrlBox.Text) || presetBaseUrls.Contains(baseUrlBox.Text.Trim()))
                {
                    baseUrlBox.Text = info?.DefaultBaseUrl ?? "";
                }
                var known = ModelsFor(savedProvider);
                var current = CurrentModelText();
                var presetDefault = BrainLaunch.ProviderForName(savedProvider)?.DefaultModel ?? "";
                if (current.Length == 0 || known.Contains(current) || current == presetDefault)
                {
                    modelCombo.Items.Clear();
                    foreach (var m in ModelsFor(val)) modelCombo.Items.Add(m);
                    if (!string.IsNullOrWhiteSpace(info?.DefaultModel) && ModelsFor(val).Contains(info.DefaultModel))
                    {
                        modelCombo.SelectedItem = info.DefaultModel;
                    }
                    else if (!string.IsNullOrWhiteSpace(info?.DefaultModel))
                    {
                        modelCombo.Text = info.DefaultModel;
                    }
                    else if (ModelsFor(val).Length > 0)
                    {
                        modelCombo.SelectedItem = ModelsFor(val)[0];
                    }
                    else
                    {
                        modelCombo.Text = "";
                    }
                }
            }
            finally
            {
                syncing = false;
            }
            savedProvider = val;
        };

        keyBox.PasswordChanged += (s, e) =>
        {
            if (syncing) return;
            var mgr = (Application.Current as App)?.GetService<SettingsManager>()!;
            mgr.Set("ApiKey", keyBox.Password);
            var account = KeyAccountFor(providerCombo.SelectedItem as string ?? savedProvider);
            if (!string.IsNullOrWhiteSpace(keyBox.Password))
                CredentialManager.Write(account, keyBox.Password);
        };

        void SaveModel(string val)
        {
            ((Application.Current as App)?.GetService<SettingsManager>()!).Set("Model", val);
            if (_state != null) _state.Model = val;
        }
        modelCombo.SelectionChanged += (s, e) =>
        {
            if (!syncing && modelCombo.SelectedItem is string val) SaveModel(val);
        };
        modelCombo.LostFocus += (s, e) =>
        {
            if (!syncing && !string.IsNullOrWhiteSpace(modelCombo.Text)) SaveModel(modelCombo.Text.Trim());
        };

        baseUrlBox.TextChanged += (s, e) =>
        {
            ((Application.Current as App)?.GetService<SettingsManager>()!).Set("BaseUrl", baseUrlBox.Text);
        };

        // Dynamic discovery: ask the configured endpoint for its models and
        // offer the vision-capable ones (the screen planner needs vision).
        var discoverStatus = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        async Task DiscoverAsync()
        {
            try
            {
                discoverStatus.Text = "Discovering models…";
                var provider = providerCombo.SelectedItem as string ?? savedProvider;
                var ep = ModelEndpoints.Resolve(provider, CurrentModelText(), baseUrlBox.Text,
                    keyBox.Password, a => CredentialManager.Read(a),
                    n => Environment.GetEnvironmentVariable(n));
                if (ep.Protocol != ModelProtocol.OpenAICompatible)
                {
                    discoverStatus.Text = "Discovery needs an OpenAI-compatible endpoint — pick 9Router, OpenAI-compatible (custom), Ollama or LM Studio.";
                    return;
                }
                var models = await ModelClient.DiscoverModelsAsync(ep.BaseUrl, ep.ApiKey, CancellationToken.None);
                var vision = models.Where(m => m.Vision).Select(m => m.Id).ToList();
                var offered = vision.Count > 0 ? vision : models.Select(m => m.Id).ToList();
                if (offered.Count == 0)
                {
                    discoverStatus.Text = $"No models advertised by {ep.BaseUrl}. Type a model id instead.";
                    return;
                }
                modelCombo.Items.Clear();
                foreach (var m in offered) modelCombo.Items.Add(m);
                modelCombo.SelectedItem = offered.Contains(ep.Model) ? ep.Model : offered[0];
                discoverStatus.Text = vision.Count > 0
                    ? $"Found {vision.Count} vision model(s) at {ep.BaseUrl}."
                    : $"Found {offered.Count} model(s) at {ep.BaseUrl} (none advertised as vision-capable — check the model can see images).";
            }
            catch (Exception ex)
            {
                discoverStatus.Text = $"Could not reach the endpoint: {ex.Message} Is 9Router (or your server) running?";
            }
        }
        var discoverButton = UiKit.SecondaryButton("Discover models", () => { _ = DiscoverAsync(); });

        // Language
        var languageOptions = new[] { "Auto-detect", "English", "Hinglish", "Hindi", "Spanish", "French", "German", "Japanese", "Chinese" };
        var langCombo = SettingsUi.Combo(languageOptions);
        var savedLang = settings.Get("Language", languageOptions[0]);
        langCombo.SelectedItem = languageOptions.Contains(savedLang) ? savedLang : languageOptions[0];
        langCombo.SelectionChanged += (s, e) =>
        {
            if (langCombo.SelectedItem is string val)
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("Language", val);
        };

        // Processing speed
        var speedOptions = new[] { "Balanced", "Fast", "Thorough" };
        var speedCombo = SettingsUi.Combo(speedOptions);
        var savedSpeed = settings.Get("ProcessingSpeed", speedOptions[0]);
        speedCombo.SelectedItem = speedOptions.Contains(savedSpeed) ? savedSpeed : speedOptions[0];
        speedCombo.SelectionChanged += (s, e) =>
        {
            if (speedCombo.SelectedItem is string val)
                ((Application.Current as App)?.GetService<SettingsManager>()!).Set("ProcessingSpeed", val);
        };

        // Use local Whisper for voice
        var whisperToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = settings.GetBool("LocalWhisper", false),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        whisperToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        whisperToggle.Toggled += (s, e) => ((Application.Current as App)?.GetService<SettingsManager>()!).Set("LocalWhisper", whisperToggle.IsOn.ToString());

        var providerSection = SettingsUi.Card(
            "Provider & model",
            "Choose your AI provider, model and credentials. 9Router/custom endpoints use the Base URL below.",
            UiKit.Field("Provider", providerCombo),
            UiKit.Field("API key", keyBox, "Saved per provider in Windows Credential Manager. Local servers (9Router, Ollama…) may not need one."),
            UiKit.Field("Model", modelCombo, "Type any model id, or discover vision models from your endpoint."),
            discoverButton,
            discoverStatus);

        var endpointSection = SettingsUi.Card(
            "Endpoint & language",
            "Optional self-hosted or proxy endpoint, plus the language and speed used by the brain.",
            UiKit.Field("Base URL", baseUrlBox, "OpenAI-compatible API root, e.g. http://localhost:20128/v1 for 9Router. Empty = provider default."),
            UiKit.Field("Language", langCombo),
            UiKit.Field("Processing speed", speedCombo));

        var speechSection = SettingsUi.Card(
            "On-device speech",
            null,
            SettingsUi.Row("Use local Whisper for voice", "Keeps speech-to-text on this PC.", whisperToggle, AppIconKind.Mic));

        Content = SettingsUi.Page(
            "Connection",
            "Connect VoxClick to a model provider and tune how the session runs.",
            providerSection,
            endpointSection,
            speechSection);
    }
}

public sealed partial class PermissionsSettingsPage : Page
{
    private readonly AppState _state;
    private readonly List<MicDeviceInfo> _devices = new();
    private ComboBox _deviceCombo = null!;
    private ToggleSwitch _autoMicToggle = null!;
    private TextBlock _micStatus = null!;
    private ProgressBar _micLevel = null!;
    private bool _updatingMicControls;

    public PermissionsSettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var settings = (Application.Current as App)?.GetService<SettingsManager>()!;

        var listenToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = settings.GetBool("ListenOnLaunch", false),
        };
        listenToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        listenToggle.Toggled += (s, e) => settings.Set("ListenOnLaunch", listenToggle.IsOn.ToString());

        var shareControlsToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = settings.GetBool("ShareControls", true),
        };
        shareControlsToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        shareControlsToggle.Toggled += (s, e) => settings.Set("ShareControls", shareControlsToggle.IsOn.ToString());

        var accessSection = SettingsUi.Card(
            "Access",
            "Control how VoxClick listens when it starts and what it shares with the model.",
            SettingsUi.Row("Listen automatically on launch", null, listenToggle, AppIconKind.Mic),
            SettingsUi.Divider(),
            SettingsUi.Row("Share control names with the model", null, shareControlsToggle, AppIconKind.Screen));

        Content = SettingsUi.Page(
            "Permissions",
            "Audio input, microphone access and what VoxClick may inspect.",
            accessSection,
            BuildAudioInputSection());

        _ = RefreshDevicesAsync();
    }

    private UIElement BuildAudioInputSection()
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(UiKit.Text(
            "Automatic mode follows the Windows default input device, so headsets are picked up when you plug them in. You can also pin a specific microphone below.",
            UiTextStyle.Meta,
            wrap: true));

        _autoMicToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = string.IsNullOrWhiteSpace(StreamingMicCapture.ReadPreference()),
        };
        _autoMicToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        _autoMicToggle.Toggled += (_, _) =>
        {
            if (_updatingMicControls) return;
            if (_autoMicToggle.IsOn)
            {
                StreamingMicCapture.WritePreference("");
                _updatingMicControls = true;
                _deviceCombo.SelectedIndex = 0;
                _updatingMicControls = false;
            }
            else if (_deviceCombo.SelectedIndex <= 0 && _deviceCombo.Items.Count > 1)
            {
                _deviceCombo.SelectedIndex = 1;
            }
        };
        panel.Children.Add(SettingsUi.Row("Automatically use the active microphone / headset", null, _autoMicToggle, AppIconKind.Waveform));

        _deviceCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !_autoMicToggle.IsOn,
        };
        UiKit.StyleSelect(_deviceCombo);
        _deviceCombo.Items.Add("Automatic (Windows default)");
        _deviceCombo.SelectedIndex = 0;
        _deviceCombo.SelectionChanged += (_, _) =>
        {
            if (_updatingMicControls || _deviceCombo.SelectedIndex < 0) return;
            if (_deviceCombo.SelectedIndex == 0)
            {
                _updatingMicControls = true;
                _autoMicToggle.IsOn = true;
                _updatingMicControls = false;
                StreamingMicCapture.WritePreference("");
                return;
            }
            var index = _deviceCombo.SelectedIndex - 1;
            if (index < 0 || index >= _devices.Count) return;
            var device = _devices[index];
            _updatingMicControls = true;
            _autoMicToggle.IsOn = false;
            _updatingMicControls = false;
            _deviceCombo.IsEnabled = true;
            StreamingMicCapture.WritePreference(device.Id);
            _micStatus.Text = $"Pinned to {device.Name}. It will be used on the next voice session.";
        };
        panel.Children.Add(UiKit.Field("Microphone", _deviceCombo));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        var refreshBtn = SettingsUi.SmallButton("Refresh devices");
        refreshBtn.Click += async (_, _) => await RefreshDevicesAsync();
        buttons.Children.Add(refreshBtn);

        var testBtn = SettingsUi.SmallButton("Test microphone (speak for 3 seconds)");
        testBtn.Click += async (_, _) => await TestMicAsync(testBtn);
        buttons.Children.Add(testBtn);
        panel.Children.Add(buttons);

        _micLevel = new ProgressBar { Maximum = 100, Value = 0, HorizontalAlignment = HorizontalAlignment.Stretch, Height = 4 };
        panel.Children.Add(_micLevel);
        _micStatus = UiKit.Text(
            "Tip: if nothing is heard, check Windows Settings → Privacy → Microphone for desktop apps.",
            UiTextStyle.Caption,
            wrap: true);
        panel.Children.Add(_micStatus);

        return SettingsUi.Card("Audio Input", null, panel);
    }

    private async Task RefreshDevicesAsync()
    {
        try
        {
            _devices.Clear();
            _deviceCombo.Items.Clear();
            _deviceCombo.Items.Add("Automatic (Windows default)");
            var loaded = await StreamingMicCapture.ListDevicesAsync();
            var pref = StreamingMicCapture.ReadPreference();
            var selected = 0;
            foreach (var device in loaded)
            {
                _devices.Add(device);
                var label = device.IsDefault ? device.Name + " (Windows default)" : device.Name;
                _deviceCombo.Items.Add(label);
                if (!string.IsNullOrWhiteSpace(pref) &&
                    (string.Equals(pref, device.Id, StringComparison.OrdinalIgnoreCase) ||
                     device.Name.IndexOf(pref, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    selected = _devices.Count;
                }
            }
            _updatingMicControls = true;
            _deviceCombo.SelectedIndex = selected;
            _autoMicToggle.IsOn = selected == 0;
            _deviceCombo.IsEnabled = selected != 0;
            _updatingMicControls = false;
            _micStatus.Text = $"Found {_devices.Count} input device(s).";
        }
        catch (Exception ex)
        {
            _micStatus.Text = "Could not list microphones: " + ex.Message;
        }
    }

    private async Task TestMicAsync(Button button)
    {
        button.IsEnabled = false;
        _micLevel.Value = 0;
        _micStatus.Text = "Listening for 3 seconds — speak now...";
        try
        {
            using var mic = new StreamingMicCapture();
            if (!await mic.StartAsync())
            {
                _micStatus.Text = "Could not open any microphone. Check Windows privacy settings.";
                return;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000)
            {
                await Task.Delay(50);
                _micLevel.Value = Math.Min(100, mic.Level * 250);
                if (mic.HeardSignal)
                {
                    _micStatus.Text = $"Input detected on {mic.DeviceName} (peak {mic.PeakLevel:F2})...";
                }
            }
            mic.Stop();
            _micLevel.Value = 0;
            _micStatus.Text = mic.HeardSignal
                ? $"OK — {mic.DeviceName} heard you. Voice commands should work."
                : $"No sound from {mic.DeviceName}. Select another microphone above or check Windows privacy settings.";
        }
        catch (Exception ex)
        {
            _micStatus.Text = "Microphone test failed: " + ex.Message;
        }
        finally
        {
            button.IsEnabled = true;
        }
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
        var settings = (Application.Current as App)?.GetService<SettingsManager>()!;
        var preferencesState = App.Current.GetService<AppState>();

        // Startup
        var startAtLoginToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = settings.GetBool("AutoStartBrain", false),
        };
        startAtLoginToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        startAtLoginToggle.Toggled += (s, e) => settings.Set("AutoStartBrain", startAtLoginToggle.IsOn.ToString());

        // Updates
        var updateToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = preferencesState?.UpdateDaily ?? settings.GetBool("updateDaily", true),
        };
        updateToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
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

        var updateStatus = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        var downloadUpdateBtn = SettingsUi.SmallButton("Download and install update", null, AppIconKind.ArrowDown, primary: true);
        downloadUpdateBtn.Visibility = Visibility.Collapsed;
        var checkUpdateBtn = SettingsUi.SmallButton("Check for updates now", null, AppIconKind.Refresh);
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

        var updateButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            Children = { checkUpdateBtn, downloadUpdateBtn },
        };

        // Hot mic & hands-free
        var hotMicToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = preferencesState?.HotMic ?? settings.GetBool("hotMic", true),
            IsEnabled = !(preferencesState?.HandsFree ?? settings.GetBool("handsfree", false)),
        };
        hotMicToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        hotMicToggle.Toggled += (_, _) =>
        {
            if (preferencesState != null) preferencesState.HotMic = hotMicToggle.IsOn;
            else settings.Set("hotMic", hotMicToggle.IsOn);
        };

        var handsFreeToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = preferencesState?.HandsFree ?? settings.GetBool("handsfree", false),
        };
        handsFreeToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        handsFreeToggle.Toggled += (_, _) =>
        {
            if (preferencesState != null) preferencesState.HandsFree = handsFreeToggle.IsOn;
            else settings.Set("handsfree", handsFreeToggle.IsOn);
            hotMicToggle.IsEnabled = !handsFreeToggle.IsOn;
        };

        var startupSection = SettingsUi.Card(
            "Startup & updates",
            null,
            SettingsUi.Row("Start VoxClick at login", null, startAtLoginToggle, AppIconKind.Power),
            SettingsUi.Divider(),
            SettingsUi.Row("Check GitHub daily for updates", null, updateToggle, AppIconKind.Refresh),
            updateButtons,
            updateStatus);

        var voiceSection = SettingsUi.Card(
            "Voice",
            "Microphone behaviour between voice turns.",
            SettingsUi.Row("Hands-free wake word (\"hey Vox\")", null, handsFreeToggle, AppIconKind.Waveform),
            SettingsUi.Divider(),
            SettingsUi.Row(
                "Keep microphone warm between voice turns",
                "Pre-opens the microphone so push-to-talk starts instantly. Turn off if another app needs exclusive microphone access.",
                hotMicToggle,
                AppIconKind.Mic));

        // Reply language
        var languageField = new StackPanel { Spacing = 0 };
        if (preferencesState != null)
        {
            var replyCombo = SettingsUi.Combo(BrainLaunch.SpeechLanguages.Keys.ToArray());
            replyCombo.SelectedItem = BrainLaunch.SpeechLanguageLabel(preferencesState.ReplyLanguage);
            replyCombo.SelectionChanged += (_, _) =>
            {
                if (replyCombo.SelectedItem is string label &&
                    BrainLaunch.SpeechLanguages.TryGetValue(label, out var code))
                {
                    preferencesState.ReplyLanguage = code;
                }
            };
            languageField.Children.Add(UiKit.Field(
                "Reply language",
                replyCombo,
                "The language VoxClick replies and plans instant commands in. Auto follows your speech language."));
        }

        var slowMouseToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = settings.GetBool("SlowerMouse", false),
        };
        slowMouseToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        slowMouseToggle.Toggled += (s, e) => settings.Set("SlowerMouse", slowMouseToggle.IsOn.ToString());

        var pointerOptions = new[] { "Direct", "Smooth", "Instant" };
        var pointerCombo = SettingsUi.Combo(pointerOptions);
        var savedPointer = settings.Get("PointerMode", pointerOptions[0]);
        pointerCombo.SelectedItem = pointerOptions.Contains(savedPointer) ? savedPointer : pointerOptions[0];
        pointerCombo.SelectionChanged += (s, e) =>
        {
            if (pointerCombo.SelectedItem is string val)
                settings.Set("PointerMode", val);
        };

        var reviewOptions = new[] { "Ask before acting", "Auto-approve safe actions", "Always ask" };
        var reviewCombo = SettingsUi.Combo(reviewOptions);
        var savedReview = settings.Get("ReviewMode", reviewOptions[0]);
        reviewCombo.SelectedItem = reviewOptions.Contains(savedReview) ? savedReview : reviewOptions[0];
        reviewCombo.SelectionChanged += (s, e) =>
        {
            if (reviewCombo.SelectedItem is string val)
                settings.Set("ReviewMode", val);
        };

        var instructionsBox = UiKit.TextInput(
            "Add custom instructions for the assistant...",
            settings.Get("CustomInstructions", ""),
            multiline: true,
            minHeight: 96);
        instructionsBox.Height = 108;
        instructionsBox.AcceptsReturn = true;
        instructionsBox.TextWrapping = TextWrapping.Wrap;
        instructionsBox.TextChanged += (s, e) => settings.Set("CustomInstructions", instructionsBox.Text);

        var interactionSection = SettingsUi.Card(
            "Interaction",
            "How VoxClick moves the pointer and asks for approval.",
            SettingsUi.Row("Slower mouse movement", null, slowMouseToggle, AppIconKind.Pointer),
            UiKit.Field("Pointer mode", pointerCombo),
            UiKit.Field("Review mode", reviewCombo));

        var assistantSection = SettingsUi.Card(
            "Assistant",
            null,
            languageField,
            UiKit.Field("Custom instructions", instructionsBox));

        Content = SettingsUi.Page(
            "Preferences",
            "Startup, updates, voice behaviour and how VoxClick interacts with your desktop.",
            startupSection,
            voiceSection,
            interactionSection,
            assistantSection);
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
        var status = UiKit.Text("Waiting for action...", UiTextStyle.Meta);

        var testBtn = SettingsUi.SmallButton("Test Button");
        testBtn.HorizontalAlignment = HorizontalAlignment.Left;
        testBtn.Click += (_, _) => status.Text = "Test Button clicked!";

        var toggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
        };
        toggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        toggle.Toggled += (_, _) => status.Text = $"Sample Switch: {(toggle.IsOn ? "ON" : "OFF")}";

        var sampleBox = UiKit.TextInput("Sample input box...");
        var runDemoBtn = UiKit.PrimaryButton("Run \"click Test Button\"", () => _state.Ask("click Test Button"));
        runDemoBtn.HorizontalAlignment = HorizontalAlignment.Left;

        var card = SettingsUi.Card(
            "Sandbox",
            "Test voice or typed commands safely here (try: \"click Test Button\", \"show numbers\", or \"click here\").",
            SettingsUi.Row("Test Button", null, testBtn),
            SettingsUi.Divider(),
            SettingsUi.Row("Sample Switch", null, toggle),
            UiKit.Field("Sample input", sampleBox),
            runDemoBtn,
            status);

        Content = SettingsUi.Page(
            "Practice",
            "A safe sandbox for trying commands without touching other apps.",
            card);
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
        var searchBox = UiKit.TextInput("Search command history...");
        var list = new StackPanel { Spacing = 8 };

        void Render(string filter)
        {
            list.Children.Clear();
            var items = _state.Tasks.Where(t =>
                string.IsNullOrWhiteSpace(filter) ||
                t.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var t in items)
            {
                var row = new StackPanel { Spacing = 2 };
                row.Children.Add(UiKit.Text(t.Title, UiTextStyle.Body, wrap: true));
                row.Children.Add(UiKit.Text($"{t.State} · {t.Mode} · {t.Duration:F0}s", UiTextStyle.Caption, wrap: true));
                list.Children.Add(UiKit.Card(row, padding: 12, radius: UiTokens.RadiusMedium, raised: false, bordered: true));
            }
            if (list.Children.Count == 0)
            {
                list.Children.Add(UiKit.Text("No matching history.", UiTextStyle.Secondary));
            }
        }

        searchBox.TextChanged += (_, _) => Render(searchBox.Text);
        Render("");

        var historyCard = SettingsUi.Card("", null, searchBox, list);
        Content = SettingsUi.Page(
            "History",
            "Recent commands and how they finished.",
            historyCard);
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
        var notesBox = UiKit.TextInput(
            "Add notes for apps (e.g. Brave: always open YouTube in new tab)...",
            System.IO.File.Exists(NotesPath) ? System.IO.File.ReadAllText(NotesPath) : "",
            multiline: true,
            minHeight: 260);
        notesBox.Height = 260;
        notesBox.AcceptsReturn = true;
        notesBox.TextWrapping = TextWrapping.Wrap;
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

        var card = SettingsUi.Card(
            "App notes",
            "Context kept per app. Notes are sent only while that app is in front when data sharing is on.",
            notesBox);

        Content = SettingsUi.Page(
            "App Notes",
            "Per-app notes and context.",
            card);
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
        var startupSection = SettingsUi.Card(
            "Startup",
            null,
            CreateToggleSetting("Launch at login", "AutoStartBrain", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Check for updates daily", "UpdateDaily", null));

        var behaviorSection = SettingsUi.Card(
            "Behavior",
            null,
            CreateToggleSetting("Show buddy (on-screen companion)", "ShowBuddy", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Buddy follows cursor", "FollowCursor", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Let model see Freefall's own windows", "LetModelSeeFreefall", null),
            SettingsUi.Divider(),
            CreateNumberSetting("Buddy speed", "Speed", 0.1, 2.0, 0.1));

        var drawingsSection = SettingsUi.Card(
            "Drawings (Guide Mode)",
            null,
            CreateToggleSetting("Enable drawings", "DrawingOn", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Model sees drawings", "DrawingsVisible", null));

        Content = SettingsUi.Page(
            "General",
            "Startup, companion and guide-mode behaviour.",
            startupSection,
            behaviorSection,
            drawingsSection);
    }

    private UIElement CreateToggleSetting(string label, string propertyName, string? description)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
        };
        toggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return SettingsUi.Row(label, description, toggle);
    }

    private UIElement CreateNumberSetting(string label, string propertyName, double min, double max, double step)
    {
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

        var valueText = UiKit.Text("", UiTextStyle.Meta);
        valueText.VerticalAlignment = VerticalAlignment.Center;
        valueText.MinWidth = 32;
        valueText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Converter = new DoubleToStringConverter()
        });

        var control = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { slider, valueText },
        };
        return SettingsUi.Row(label, null, control);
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
        _keyStatusText = UiKit.Text("", UiTextStyle.Caption, wrap: true);

        var providerSection = SettingsUi.Card(
            "Model Provider",
            "Choose the provider, model and optional custom model id.",
            UiKit.Field("Provider", CreateProviderCombo()),
            UiKit.Field("Model", CreateModelCombo()),
            UiKit.Field("Custom", CreateCustomModelBox()),
            _keyStatusText);

        // API keys, stored in Windows Credential Manager
        _providerKeyLabel = UiKit.Text("OPENROUTER_API_KEY", UiTextStyle.MonoSmall);
        _providerKeyLabel.Width = 180;
        _providerKeyLabel.VerticalAlignment = VerticalAlignment.Center;
        _providerKeyBox = UiKit.PasswordInput("Paste your API key");
        _providerKeyBox.Width = 280;
        _providerKeyBox.PasswordChar = "•";
        _providerKeySaved = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        _openAiKeyBox = UiKit.PasswordInput("Paste your OpenAI key");
        _openAiKeyBox.Width = 280;
        _openAiKeyBox.PasswordChar = "•";
        _openAiKeyStatus = UiKit.Text("", UiTextStyle.Caption, wrap: true);

        var providerKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        providerKeyRow.Children.Add(_providerKeyLabel);
        providerKeyRow.Children.Add(_providerKeyBox);
        providerKeyRow.Children.Add(SettingsUi.SmallButton("Save", () => SaveKey(_providerKeyLabel.Text, _providerKeyBox, _providerKeySaved), primary: true));

        var openAiKeyLabel = UiKit.Text("OPENAI_API_KEY", UiTextStyle.MonoSmall);
        openAiKeyLabel.Width = 180;
        openAiKeyLabel.VerticalAlignment = VerticalAlignment.Center;
        var openAiKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        openAiKeyRow.Children.Add(openAiKeyLabel);
        openAiKeyRow.Children.Add(_openAiKeyBox);
        openAiKeyRow.Children.Add(SettingsUi.SmallButton("Save", () => SaveKey("OPENAI_API_KEY", _openAiKeyBox, _openAiKeyStatus), primary: true));

        var keysSection = SettingsUi.Card(
            "API Keys",
            "Keys are stored in Windows Credential Manager and passed only to the brain process. Speech to text and the safety check use OPENAI_API_KEY, unless you pick another speech engine in Settings > Voice.",
            providerKeyRow,
            _providerKeySaved,
            openAiKeyRow,
            _openAiKeyStatus);

        _chatGptButton = UiKit.PrimaryButton("Connect ChatGPT Plan");
        _chatGptButton.HorizontalAlignment = HorizontalAlignment.Left;
        var chatGptSection = SettingsUi.Card(
            "ChatGPT Plan",
            "Use your ChatGPT Plus/Pro/Team plan with no API key.",
            _chatGptButton);

        var links = new StackPanel { Spacing = 4 };
        links.Children.Add(CreateLinkButton("Get OpenRouter Key", "https://openrouter.ai/keys"));
        links.Children.Add(CreateLinkButton("Get OpenAI Key", "https://platform.openai.com/api-keys"));
        links.Children.Add(CreateLinkButton("Get Anthropic Key", "https://console.anthropic.com/"));
        links.Children.Add(CreateLinkButton("Get Gemini Key", "https://aistudio.google.com/apikey"));
        var infoSection = SettingsUi.Card(
            "Model Information",
            "VoxClick works with any model. One OpenRouter key gives you most models. OpenAI, Anthropic, and Gemini keys work directly.",
            links);

        Loaded += (_, _) => UpdateKeyStatus();

        Content = SettingsUi.Page(
            "Models",
            "Pick a model provider and manage API keys stored on this PC.",
            providerSection,
            keysSection,
            chatGptSection,
            infoSection);
    }

    private UIElement CreateProviderCombo()
    {
        _providerCombo = SettingsUi.Combo(
            "OpenRouter", "OpenAI", "Anthropic", "Gemini", "DeepSeek", "Vercel",
            "Ollama", "LM Studio", "vLLM", "ChatGPT", "Demo", "Local only (no key, no network)");
        _providerCombo.SelectedItem = "OpenRouter";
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
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEditable = true,
        };
        UiKit.StyleSelect(_modelCombo);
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
        _customModelBox = UiKit.TextInput("Enter custom model ID (e.g., anthropic/claude-opus-5.5)");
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
            if (_providerKeyLabel != null) _providerKeyLabel.Text = providerInfo.KeyAccount;
            if (_keyStatusText != null)
            {
                _keyStatusText.Text = hasKey
                    ? $"Key for {providerInfo.Name} is saved in Windows Credential Manager."
                    : $"No {providerInfo.KeyAccount} saved. Paste your {providerInfo.Name} key below and click Save.";
                _keyStatusText.Foreground = UiKit.Brush(hasKey ? "AppTextSecondaryBrush" : "AppTextPrimaryBrush");
                _keyStatusText.FontWeight = hasKey
                    ? Microsoft.UI.Text.FontWeights.Normal
                    : Microsoft.UI.Text.FontWeights.SemiBold;
            }
        }
        else
        {
            if (_providerKeyLabel != null) _providerKeyLabel.Text = "No key needed";
            if (_keyStatusText != null)
            {
                _keyStatusText.Text = $"{providerInfo?.Name ?? "This provider"} needs no API key (local or built-in).";
                _keyStatusText.Foreground = UiKit.Brush("AppTextSecondaryBrush");
                _keyStatusText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            }
        }

        if (_openAiKeyStatus != null)
        {
            var hasOpenAi = state.HasOpenAIKey();
            _openAiKeyStatus.Text = hasOpenAi
                ? "OPENAI_API_KEY is saved."
                : "No OPENAI_API_KEY saved. Voice and the safety check need it, or pick another speech engine in Settings > Voice.";
            _openAiKeyStatus.Foreground = UiKit.Brush(hasOpenAi ? "AppTextSecondaryBrush" : "AppTextPrimaryBrush");
            _openAiKeyStatus.FontWeight = hasOpenAi
                ? Microsoft.UI.Text.FontWeights.Normal
                : Microsoft.UI.Text.FontWeights.SemiBold;
        }
    }

    private void SaveKey(string envVar, PasswordBox box, TextBlock status)
    {
        var key = box.Password.Trim();
        if (key.Length == 0)
        {
            status.Text = "Paste a key first.";
            status.Foreground = UiKit.Brush("AppTextPrimaryBrush");
            status.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            return;
        }

        if (!CredentialManager.Write(envVar, key))
        {
            status.Text = $"Windows did not save {envVar}.";
            status.Foreground = UiKit.Brush("AppTextPrimaryBrush");
            status.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            return;
        }

        box.Password = "";
        status.Text = $"{envVar} saved. Restarting the brain to use it...";
        status.Foreground = UiKit.Brush("AppTextSecondaryBrush");
        status.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        App.Current.GetService<AppState>()?.ApplyKeyChange();
        UpdateKeyStatus();
    }

    private UIElement CreateLinkButton(string text, string url)
    {
        var btn = UiKit.GhostButton(text, () =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }),
            AppIconKind.External);
        btn.HorizontalAlignment = HorizontalAlignment.Left;
        btn.Padding = new Thickness(0, 4, 8, 4);
        btn.MinHeight = 28;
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
        var voiceState = App.Current.GetService<AppState>();

        var engineCombo = SettingsUi.Combo(BrainLaunch.SpeechEngines.Keys.ToArray());
        engineCombo.SelectedItem = BrainLaunch.SpeechEngineLabel(voiceState?.VoiceEngine);
        engineCombo.SelectionChanged += (_, _) =>
        {
            if (engineCombo.SelectedItem is string label && BrainLaunch.SpeechEngines.TryGetValue(label, out var spec))
            {
                if (App.Current.GetService<AppState>() is { } state) state.VoiceEngine = spec;
            }
        };

        var languageCombo = SettingsUi.Combo(BrainLaunch.SpeechLanguages.Keys.ToArray());
        languageCombo.SelectedItem = BrainLaunch.SpeechLanguageLabel(voiceState?.VoiceLanguage);
        languageCombo.SelectionChanged += (_, _) =>
        {
            if (languageCombo.SelectedItem is string label && BrainLaunch.SpeechLanguages.TryGetValue(label, out var code))
            {
                if (App.Current.GetService<AppState>() is { } state) state.VoiceLanguage = code;
            }
        };

        var sttSection = SettingsUi.Card(
            "Speech to Text",
            "Cloud engines need their key in Settings > Models (OpenAI, DeepSeek or Gemini). The local Whisper server needs a Whisper server on 127.0.0.1:8178. On-device models (Parakeet, Canary, Whisper) need no key and no server. When 'Voice stays on this PC' is on, the local Whisper server is always used.",
            CreateToggleSetting("Voice stays on this PC (local Whisper)", "VoiceLocal"),
            UiKit.Field("Language", languageCombo),
            UiKit.Field("STT Engine", engineCombo));

        var ttsEngineLabels = new Dictionary<string, string>
        {
            ["Kokoro — natural, on-device"] = "kokoro",
            ["Windows — system voice"] = "windows",
        };
        var ttsEngineCombo = SettingsUi.Combo(ttsEngineLabels.Keys.ToArray());
        ttsEngineCombo.SelectedItem = voiceState?.UseKokoroVoice == false
            ? "Windows — system voice"
            : "Kokoro — natural, on-device";
        ttsEngineCombo.SelectionChanged += (_, _) =>
        {
            if (ttsEngineCombo.SelectedItem is string label && ttsEngineLabels.TryGetValue(label, out var spec))
            {
                if (App.Current.GetService<AppState>() is { } state) state.TtsEngine = spec;
            }
        };

        var voiceLabels = new Dictionary<string, string>();
        foreach (var (id, label) in KokoroSpeech.Voices)
        {
            voiceLabels[label] = id;
        }

        var currentVoice = KokoroSpeech.NormalizeVoice(voiceState?.VoiceName);
        var voiceCombo = SettingsUi.Combo(voiceLabels.Keys.ToArray());
        voiceCombo.SelectedItem = KokoroSpeech.Voices.First(v => v.Id == currentVoice).Label;
        voiceCombo.SelectionChanged += (_, _) =>
        {
            if (voiceCombo.SelectedItem is string label && voiceLabels.TryGetValue(label, out var id))
            {
                if (App.Current.GetService<AppState>() is { } state) state.VoiceName = id;
            }
        };

        var playTestButton = UiKit.PrimaryButton("Play Test Reply", () => App.Current.GetService<AppState>()?.PlayTestReply());
        playTestButton.HorizontalAlignment = HorizontalAlignment.Left;
        var spokenSection = SettingsUi.Card(
            "Spoken Replies",
            "Spoken replies, the test button and Live all use the same voice. Kokoro runs on this PC and needs no API key. The first use downloads the model (about 325 MB).",
            CreateToggleSetting("Speak replies aloud", "VoiceOn"),
            CreateToggleSetting("Conversation voice (short, plain spoken replies)", "VoiceProfile"),
            UiKit.Field("Speech engine", ttsEngineCombo),
            UiKit.Field("Voice", voiceCombo),
            CreateNumberSetting("Speech Rate", "VoiceRate", 0.25, 2.0, 0.05),
            playTestButton);

        var modelsPanel = new StackPanel { Spacing = 8 };
        var modelsStatus = UiKit.Text("Checking installed models...", UiTextStyle.Caption, wrap: true);
        var modelsSection = SettingsUi.Card(
            "Speech Models (Local)",
            "Download models for offline speech-to-text. Models stay on this PC and need no API key.",
            modelsPanel,
            modelsStatus);

        Content = SettingsUi.Page(
            "Voice",
            "Choose how VoxClick hears you and speaks back.",
            sttSection,
            spokenSection,
            modelsSection);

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

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(UiKit.Text(label, UiTextStyle.BodyStrong));
            info.Children.Add(UiKit.Text(detail, UiTextStyle.Caption, wrap: true));

            var stateText = UiKit.Text(
                ready ? "Ready" : "Not downloaded",
                UiTextStyle.Caption);
            stateText.VerticalAlignment = VerticalAlignment.Center;
            stateText.Foreground = UiKit.Brush(ready ? "AppTextSecondaryBrush" : "AppTextMutedBrush");

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var actionButton = SettingsUi.SmallButton(ready ? "Remove" : "Download", null, ready ? AppIconKind.Trash : AppIconKind.ArrowDown, primary: !ready);
            actionButton.IsEnabled = result.Runtime;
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
            actions.Children.Add(actionButton);

            if (ready)
            {
                var useButton = SettingsUi.SmallButton("Use", null);
                useButton.Click += (_, _) =>
                {
                    if (App.Current.GetService<AppState>() is { } voiceState)
                    {
                        voiceState.VoiceEngine = spec;
                        status.Text = $"{label} selected as STT engine.";
                    }
                };
                actions.Children.Add(useButton);
            }

            var row = new Grid { ColumnSpacing = UiTokens.Space3 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(info, 0);
            Grid.SetColumn(stateText, 1);
            Grid.SetColumn(actions, 2);
            row.Children.Add(info);
            row.Children.Add(stateText);
            row.Children.Add(actions);
            panel.Children.Add(row);
        }
    }

    private UIElement CreateToggleSetting(string label, string propertyName)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
        };
        toggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return SettingsUi.Row(label, null, toggle);
    }

    private UIElement CreateComboSetting(string label, string propertyName, string[] items)
    {
        var combo = SettingsUi.Combo(items);
        combo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return UiKit.Field(label, combo);
    }

    private UIElement CreateNumberSetting(string label, string propertyName, double min, double max, double step)
    {
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            StepFrequency = step,
            Width = 220,
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.SetBinding(Slider.ValueProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });

        var valueText = UiKit.Text("", UiTextStyle.Meta);
        valueText.VerticalAlignment = VerticalAlignment.Center;
        valueText.MinWidth = 36;
        valueText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Converter = new DoubleToStringConverter()
        });

        var control = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { slider, valueText },
        };
        return SettingsUi.Row(label, null, control);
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
        var sections = new List<UIElement>();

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
            var approvalCombo = SettingsUi.Combo(approvalLabels.Keys.ToArray());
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
            sections.Add(SettingsUi.Card(
                "Approval Mode",
                "Smart asks before risky actions (send, delete, pay, credentials). Every asks before any action. Never turns confirmations off; blocked actions and quit/close shortcuts still ask.",
                UiKit.Field("When should VoxClick ask?", approvalCombo)));
        }

        sections.Add(SettingsUi.Card(
            "Confirmations",
            null,
            CreateToggleSetting("Ask before sending, deleting, paying, or entering credentials", "ConfirmRisky"),
            SettingsUi.Divider(),
            CreateNumberSetting("Confirmation countdown (seconds)", "Countdown", 1, 10, 1)));

        sections.Add(SettingsUi.Card(
            "Drive Mode",
            null,
            CreateToggleSetting("Allow Drive mode (real mouse/keyboard control)", "DriveConsent"),
            SettingsUi.Caption("Drive mode moves your real mouse and types on your keyboard. You can take over anytime by moving the mouse or pressing a key.")));

        var stopNote = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stopNote.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        stopNote.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var alert = AppIcons.Create(AppIconKind.Alert, 16, UiKit.Brush("AppTextPrimaryBrush"));
        alert.VerticalAlignment = VerticalAlignment.Top;
        alert.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetColumn(alert, 0);
        var stopText = UiKit.Text("Esc twice within 1 second stops everything immediately. This cannot be disabled.", UiTextStyle.Body, wrap: true);
        Grid.SetColumn(stopText, 1);
        stopNote.Children.Add(alert);
        stopNote.Children.Add(stopText);

        sections.Add(SettingsUi.Card(
            "Stop Keys",
            null,
            stopNote,
            CreateComboSetting("Pointer tolerance", "PointerTolerance", new[] { "Standard", "Assistive (gamepad/head pointer)" })));

        Content = SettingsUi.Page(
            "Safety",
            "Approval rules, countdowns and limits that stay active in every mode.",
            sections.ToArray());
    }

    private UIElement CreateToggleSetting(string label, string propertyName)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
        };
        toggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return SettingsUi.Row(label, null, toggle);
    }

    private UIElement CreateComboSetting(string label, string propertyName, string[] items)
    {
        var combo = SettingsUi.Combo(items);
        combo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return UiKit.Field(label, combo);
    }

    private UIElement CreateNumberSetting(string label, string propertyName, double min, double max, double step)
    {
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
        return SettingsUi.Row(label, null, numberBox);
    }
}

public sealed partial class PrivacySettingsPage : Page
{
    private readonly AppState? _state;
    private TextBlock _memorySummary = null!;

    public PrivacySettingsPage()
    {
        _state = App.Current.GetService<AppState>();
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var captureSection = SettingsUi.Card(
            "Capture Mode",
            "Decide whether VoxClick can see the whole desktop or only one app in Private mode.",
            UiKit.Field(
                "What Freefall captures",
                new RadioButtons
                {
                    ItemsSource = new[] { "Full screen (all displays)", "Single app (Private mode)" },
                    SelectedIndex = 0
                }.Also(rb =>
                {
                    rb.Foreground = UiKit.Brush("AppTextPrimaryBrush");
                    rb.SetBinding(RadioButtons.SelectedIndexProperty, new Microsoft.UI.Xaml.Data.Binding
                    {
                        Source = App.Current.GetService<AppState>(),
                        Path = new PropertyPath(nameof(AppState.CaptureMode)),
                        Converter = new CaptureModeToIndexConverter(),
                        Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
                    });
                })),
            CreatePrivateAppCombo());

        var sharingSection = SettingsUi.Card(
            "Data Sharing",
            null,
            CreateToggleSetting("Send per-app notes to model", "Companion.MemoryEnabled"),
            SettingsUi.Caption("Notes you add for specific apps are sent only while that app is in front."));

        var reviewButton = UiKit.SecondaryButton("Review Disclosure");
        reviewButton.HorizontalAlignment = HorizontalAlignment.Left;
        var disclosureSection = SettingsUi.Card(
            "Disclosure",
            "You can review and re-accept the data sharing disclosure.",
            reviewButton);

        Content = SettingsUi.Page(
            "Privacy",
            "Control what VoxClick captures and shares.",
            captureSection,
            sharingSection,
            BuildMemorySection(),
            disclosureSection);
    }

    private UIElement BuildMemorySection()
    {
        _memorySummary = UiKit.Text(
            _state?.SavedMemorySummary ?? "Memory is not available.",
            UiTextStyle.Caption,
            wrap: true);
        var path = UiKit.Text(
            "Saved on this PC: " + (_state?.SavedMemoryPath ?? ""),
            UiTextStyle.Caption,
            wrap: true);

        var toggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = _state?.StoryMemoryEnabled ?? false,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        toggle.Toggled += (_, _) =>
        {
            if (_state == null) return;
            _state.StoryMemoryEnabled = toggle.IsOn;
            _memorySummary.Text = _state.SavedMemorySummary;
        };

        var clear = SettingsUi.SmallButton("Clear saved memory", null, AppIconKind.Trash);
        clear.Click += (_, _) =>
        {
            if (_state == null) return;
            _state.ClearSavedMemory();
            _memorySummary.Text = _state.SavedMemorySummary;
        };

        return SettingsUi.Card(
            "Memory",
            "VoxClick keeps a short local story of recent commands, the current task and preferences you state (\"remember that...\"). It stays on this PC and is never sent to the brain while memory is off. Passwords, keys and card numbers are removed before saving.",
            SettingsUi.Row(
                "Keep conversation memory",
                "Recent turns, current task and preferences, so follow-ups like \"from there\" work after a restart.",
                toggle,
                AppIconKind.History),
            SettingsUi.Divider(),
            _memorySummary,
            path,
            clear);
    }

    private UIElement CreatePrivateAppCombo()
    {
        var combo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Select running app...",
            ItemsSource = GetRunningApps(),
        };
        UiKit.StyleSelect(combo);
        combo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.PrivateApp)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return UiKit.Field("App for Private mode", combo);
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

    private UIElement CreateToggleSetting(string label, string propertyName)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
        };
        toggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        toggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(propertyName),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        return SettingsUi.Row(label, null, toggle);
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
        var sections = new List<UIElement>();

        sections.Add(SettingsUi.Card(
            "Global Shortcuts",
            "Hold to talk, tap to open, optional extra stop key.",
            CreateShortcutSetting("Talk (hold)", "Talk"),
            SettingsUi.Divider(),
            CreateShortcutSetting("Open command box", "Open"),
            SettingsUi.Divider(),
            CreateShortcutSetting("Extra stop key", "Stop")));

        var state = App.Current.GetService<AppState>();
        if (state?.ShortcutNote != null)
        {
            sections.Add(SettingsUi.Card("Shortcut Conflicts", null, MessageRow(state.ShortcutNote!)));
        }

        if (state?.OpenShortcutNote != null)
        {
            sections.Add(SettingsUi.Card("Open Shortcut Issue", null, MessageRow(state.OpenShortcutNote!)));
        }

        if (state?.TalkMovedNote != null)
        {
            sections.Add(SettingsUi.Card("Note", null, MessageRow(state.TalkMovedNote!)));
        }

        Content = SettingsUi.Page(
            "Shortcuts",
            "Global keys that work from any app.",
            sections.ToArray());
    }

    private static UIElement MessageRow(string message)
    {
        var row = new Grid { ColumnSpacing = UiTokens.Space3 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var alert = AppIcons.Create(AppIconKind.Alert, 16, UiKit.Brush("AppTextSecondaryBrush"));
        alert.VerticalAlignment = VerticalAlignment.Top;
        alert.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetColumn(alert, 0);
        var text = UiKit.Text(message, UiTextStyle.Secondary, wrap: true);
        Grid.SetColumn(text, 1);
        row.Children.Add(alert);
        row.Children.Add(text);
        return row;
    }

    private UIElement CreateShortcutSetting(string label, string propertyName)
    {
        var grid = new Grid { ColumnSpacing = UiTokens.Space3, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelText = UiKit.Text(label, UiTextStyle.Body, wrap: true);
        labelText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(labelText, 0);
        grid.Children.Add(labelText);

        var valueText = UiKit.Text(CurrentDisplay(propertyName), UiTextStyle.Mono);
        valueText.FontSize = UiTokens.FontMeta;
        valueText.VerticalAlignment = VerticalAlignment.Center;
        valueText.HorizontalAlignment = HorizontalAlignment.Center;
        valueText.TextAlignment = TextAlignment.Center;
        _valueTexts[propertyName] = valueText;

        var valueBox = new Border
        {
            Width = 180,
            Height = 34,
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            Child = valueText,
        };
        Grid.SetColumn(valueBox, 1);
        grid.Children.Add(valueBox);

        var btn = SettingsUi.SmallButton("Change");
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
        var brainBox = UiKit.TextInput("ws://127.0.0.1:8765/v1/session");
        brainBox.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.BrainUrl)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });

        var connectionSection = SettingsUi.Card(
            "Brain Connection",
            "WebSocket URL for the Freefall brain server.",
            UiKit.Field("Brain URL", brainBox));

        var envText = UiKit.Text(
            "Set FREEFALL_POINTER=dexter and FREEFALL_DEXTER_URL=ws://host:port/ws",
            UiTextStyle.MonoSmall,
            wrap: true);
        var pointerSection = SettingsUi.Card(
            "Pointer Lane (Optional)",
            "Connect to Dexter-1 server for visual grounding.",
            envText);

        var liveCombo = SettingsUi.Combo(
            "gemini-live:gemini-2.5-flash-live",
            "openai-realtime:gpt-4o-realtime-preview",
            "qwen-omni:qwen-omni");
        liveCombo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.LiveProvider)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        var liveSection = SettingsUi.Card(
            "Live Model",
            "Provider for Live mode (always-on voice + screen).",
            UiKit.Field("Live Provider", liveCombo));

        var resetButton = UiKit.SecondaryButton("Clear All Settings", null, AppIconKind.Alert);
        resetButton.HorizontalAlignment = HorizontalAlignment.Left;
        var resetSection = SettingsUi.Card(
            "Reset",
            "Clear stored settings on this PC.",
            resetButton);

        Content = SettingsUi.Page(
            "Advanced",
            "Network endpoints and reset controls for troubleshooting.",
            connectionSection,
            pointerSection,
            liveSection,
            resetSection);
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
