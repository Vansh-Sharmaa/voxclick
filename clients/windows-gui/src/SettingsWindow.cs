using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VoxClick.Windows.UI;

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
        Title = Loc.Get("settings.title");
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
        var sectionName = UiKit.Text(Loc.Get("settings.section"), UiTextStyle.Secondary);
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
        var cancelButton = UiKit.SecondaryButton(Loc.Get("settings.cancel"), () => Close());
        var saveButton = UiKit.PrimaryButton(Loc.Get("settings.save"), () => Close());
        var footerButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerButtons.Children.Add(cancelButton);
        footerButtons.Children.Add(saveButton);

        var note = UiKit.Text(Loc.Get("settings.autoSave"), UiTextStyle.Caption);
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

        AddGroup(stack, Loc.Get("settings.groupSetup"), new (string Label, string Tag, AppIconKind Icon)[]
        {
            (Loc.Get("settings.navConnection"), "ConnectionSettings", AppIconKind.Globe),
            (Loc.Get("settings.navModels"), "ModelsSettings", AppIconKind.Sliders),
            (Loc.Get("settings.navVoice"), "VoiceSettings", AppIconKind.Mic),
            (Loc.Get("settings.navPreferences"), "PreferencesSettings", AppIconKind.Settings),
            (Loc.Get("settings.navGeneral"), "GeneralSettings", AppIconKind.Command),
        });
        AddGroup(stack, Loc.Get("settings.groupControl"), new (string Label, string Tag, AppIconKind Icon)[]
        {
            (Loc.Get("settings.navPermissions"), "PermissionsSettings", AppIconKind.Shield),
            (Loc.Get("settings.navShortcuts"), "ShortcutsSettings", AppIconKind.Keyboard),
            (Loc.Get("settings.navCommands"), "PersonalCommandsSettings", AppIconKind.Pointer),
            (Loc.Get("settings.navPhone"), "PhoneSettings", AppIconKind.Globe),
            (Loc.Get("settings.navPractice"), "PracticeSettings", AppIconKind.Play),
        });
        AddGroup(stack, Loc.Get("settings.groupTrust"), new (string Label, string Tag, AppIconKind Icon)[]
        {
            (Loc.Get("settings.navSafety"), "SafetySettings", AppIconKind.Lock),
            (Loc.Get("settings.navPrivacy"), "PrivacySettings", AppIconKind.Eye),
            (Loc.Get("settings.navAppNotes"), "AppNotesSettings", AppIconKind.Folder),
            (Loc.Get("settings.navReminders"), "RemindersSettings", AppIconKind.History),
            (Loc.Get("settings.navMemory"), "MemorySettings", AppIconKind.Search),
            (Loc.Get("settings.navHistory"), "HistorySettings", AppIconKind.History),
            (Loc.Get("settings.navQuality"), "QualitySettings", AppIconKind.Check),
        });
        AddGroup(stack, Loc.Get("settings.groupSystem"), new (string Label, string Tag, AppIconKind Icon)[]
        {
            (Loc.Get("settings.navAdvanced"), "AdvancedSettings", AppIconKind.Monitor),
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
            Loc.Get("settings.title"),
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
            "QualitySettings" => new QualitySettingsPage(_state),
            "AppNotesSettings" => new AppNotesSettingsPage(),
            "PhoneSettings" => new PhoneSettingsPage(_state),
            "RemindersSettings" => new RemindersSettingsPage(),
            "MemorySettings" => new MemorySettingsPage(),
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
        // URL…) works without a code change. The list comes from the shared
        // providers.json so it cannot drift from the brain.
        var providers = BrainLaunch.PlannerProviderNames.ToArray();
        if (providers.Length == 0) providers = new[] { "OpenRouter" };
        string[] ModelsFor(string provider) => BrainLaunch.ModelSuggestionsForProvider(provider).ToArray();
        string? KeyAccountFor(string provider) => BrainLaunch.ProviderForName(provider)?.KeyAccount;
        string KeyFor(string provider)
        {
            var account = KeyAccountFor(provider);
            if (string.IsNullOrWhiteSpace(account)) return "";
            var saved = CredentialManager.Read(account);
            if (!string.IsNullOrWhiteSpace(saved)) return saved;
            if (account == "GEMINI_API_KEY") return settings.Get("ApiKey", "");
            return "";
        }
        string Setting(string lowerKey, string legacyKey)
        {
            var value = settings.Get(lowerKey, "");
            return !string.IsNullOrWhiteSpace(value) ? value : settings.Get(legacyKey, "");
        }

        var savedProvider = Setting("provider", "Provider");
        if (string.IsNullOrWhiteSpace(savedProvider)) savedProvider = "OpenRouter";
        savedProvider = BrainLaunch.CanonicalProviderName(savedProvider);
        if (!providers.Contains(savedProvider))
        {
            savedProvider = providers.Contains("OpenRouter") ? "OpenRouter" : providers[0];
        }
        var providerCombo = SettingsUi.Combo(providers);
        providerCombo.SelectedItem = savedProvider;

        // API key: stored per provider account in Credential Manager (the
        // old page always wrote the Gemini account, whatever was picked).
        var keyBox = UiKit.PasswordInput("Saved in your key store", KeyFor(savedProvider));

        // Model: editable, so a router/local model id (oc-gpt, a combo, …)
        // can be typed or filled by discovery instead of fixed choices.
        var savedModel = Setting("model", "Model");
        if (savedProvider == "OpenCode Zen" &&
            savedModel is "big-pickle" or "gpt-5-nano" or "minimax-m2.5-free" or "kimi-k2.5-free")
        {
            savedModel = BrainLaunch.DefaultModelForProvider(savedProvider);
        }
        if (string.IsNullOrWhiteSpace(savedModel)) savedModel = BrainLaunch.DefaultModelForProvider(savedProvider);
        var modelCombo = SettingsUi.Combo(ModelsFor(savedProvider));
        modelCombo.IsEditable = true;
        void FillModels(string provider, string? preferred)
        {
            var models = ModelsFor(provider);
            var info = BrainLaunch.ProviderForName(provider);
            var target = !string.IsNullOrWhiteSpace(preferred)
                ? preferred!.Trim()
                : !string.IsNullOrWhiteSpace(info?.DefaultModel) ? info!.DefaultModel : "";
            modelCombo.Items.Clear();
            foreach (var m in models) modelCombo.Items.Add(m);
            if (target.Length > 0 && models.Contains(target))
            {
                modelCombo.SelectedItem = target;
            }
            else if (target.Length > 0)
            {
                modelCombo.Text = target;
            }
            else if (models.Length > 0)
            {
                modelCombo.SelectedItem = models[0];
            }
            else
            {
                modelCombo.Text = "";
            }
        }
        FillModels(savedProvider, savedModel);

        var baseUrlBox = UiKit.TextInput(
            "e.g. http://localhost:20128/v1 (9Router) — empty = provider default",
            Setting("baseUrl", "BaseUrl"));

        var presetBaseUrls = providers
            .Select(p => ModelEndpoints.NormalizeBaseUrl(BrainLaunch.ProviderForName(p)?.DefaultBaseUrl ?? ""))
            .Where(u => u.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsPresetOrEmptyBaseUrl(string? url)
        {
            var normalized = ModelEndpoints.NormalizeBaseUrl(url ?? "");
            return normalized.Length == 0 || presetBaseUrls.Contains(normalized);
        }
        var syncing = false;
        string CurrentModelText() =>
            (modelCombo.SelectedItem as string) ?? modelCombo.Text ?? "";

        providerCombo.SelectionChanged += (s, e) =>
        {
            if (syncing || providerCombo.SelectedItem is not string val) return;
            syncing = true;
            try
            {
                var info = BrainLaunch.ProviderForName(val);
                keyBox.Password = KeyFor(val);
                if (IsPresetOrEmptyBaseUrl(baseUrlBox.Text))
                {
                    baseUrlBox.Text = info?.DefaultBaseUrl ?? "";
                }
                FillModels(val, info?.DefaultModel);
            }
            finally
            {
                syncing = false;
            }
        };

        // Dynamic discovery: ask the configured endpoint for its models and
        // offer the vision-capable ones (the screen planner needs vision).
        var discoverStatus = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        async Task DiscoverAsync()
        {
            try
            {
                SetConnectionStatus(discoverStatus, "Discovering models…", pending: true);
                var provider = providerCombo.SelectedItem as string ?? savedProvider;
                var ep = ResolveFormEndpoint(keyBox.Password, provider, CurrentModelText(), baseUrlBox.Text);
                if (ep.Protocol != ModelProtocol.OpenAICompatible)
                {
                    SetConnectionStatus(discoverStatus,
                        "Discovery needs an OpenAI-compatible endpoint — pick 9Router, OpenAI-compatible (custom), Ollama, LM Studio, or OpenCode Zen.",
                        error: true);
                    return;
                }
                var models = await ModelClient.DiscoverModelsAsync(ep.BaseUrl, ep.ApiKey, CancellationToken.None);
                var vision = models.Where(m => m.Vision).Select(m => m.Id).ToList();
                var offered = vision.Count > 0 ? vision : models.Select(m => m.Id).ToList();
                if (offered.Count == 0)
                {
                    SetConnectionStatus(discoverStatus, $"No models advertised by {ep.BaseUrl}. Type a model id instead.", error: true);
                    return;
                }
                modelCombo.Items.Clear();
                foreach (var m in offered) modelCombo.Items.Add(m);
                modelCombo.SelectedItem = offered.Contains(ep.Model) ? ep.Model : offered[0];
                SetConnectionStatus(discoverStatus, vision.Count > 0
                    ? $"Found {vision.Count} vision model(s) at {ep.BaseUrl}. Click Test API to verify chat."
                    : $"Found {offered.Count} model(s) at {ep.BaseUrl} (none advertised as vision-capable — check the model can see images).");
            }
            catch (Exception ex)
            {
                SetConnectionStatus(discoverStatus,
                    $"Could not discover models: {ex.Message} Check that the server is running and the Base URL is correct.",
                    error: true);
            }
        }
        var discoverButton = UiKit.SecondaryButton("Discover models", () => { _ = DiscoverAsync(); });

        void SelectOpenCode()
        {
            var info = BrainLaunch.ProviderForName("OpenCode Zen") ?? BrainLaunch.ProviderForName("opencode");
            var name = info?.Name ?? "OpenCode Zen";
            var model = info?.DefaultModel ?? "mimo-v2.6-flash-free";
            var baseUrl = info?.DefaultBaseUrl ?? "https://opencode.ai/inference/openai/v1";
            syncing = true;
            try
            {
                if (providers.Contains(name)) providerCombo.SelectedItem = name;
                keyBox.Password = KeyFor(name);
                baseUrlBox.Text = baseUrl;
                FillModels(name, model);
            }
            finally
            {
                syncing = false;
            }
            SetConnectionStatus(discoverStatus,
                "OpenCode Zen selected. Free models only work inside the OpenCode app; paste an OpenCode Go/paid API key, then click Test API or Save.");
        }
        var selectOpenCodeButton = UiKit.SecondaryButton("Select OpenCode Zen (key required)", () => SelectOpenCode(), AppIconKind.Check);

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
            "Choose your AI provider, model and credentials. Test API sends one tiny real chat request so you can see whether the model actually answers.",
            UiKit.Field("Provider", providerCombo),
            UiKit.Field("API key", keyBox, "Saved per provider in Windows Credential Manager. OpenCode Zen free models only work inside the OpenCode app; external clients need an OpenCode Go/paid key. Local servers (9Router, Ollama…) may not need one."),
            UiKit.Field("Model", modelCombo, "Type any model id, or discover vision models from your endpoint."),
            SettingsUi.SmallButton("Test API", async () => await TestApiKeyAsync(keyBox.Password, providerCombo.SelectedItem as string ?? savedProvider, CurrentModelText(), baseUrlBox.Text, this.XamlRoot, discoverStatus), AppIconKind.Refresh, primary: true),
            SettingsUi.SmallButton(Loc.Get("common.save"), async () => await SaveApiKeyAsync(keyBox, providerCombo.SelectedItem as string ?? savedProvider, CurrentModelText(), baseUrlBox.Text, settings, this.XamlRoot, discoverStatus), AppIconKind.Check),
            discoverButton,
            selectOpenCodeButton,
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
            Loc.Get("settings.pageConnection"),
            Loc.Get("settings.pageConnectionSubtitle"),
            providerSection,
            endpointSection,
            speechSection);

        Loaded += async (_, _) =>
        {
            if (_autoTested || XamlRoot == null) return;
            _autoTested = true;
            await TestApiKeyAsync(
                keyBox.Password,
                providerCombo.SelectedItem as string ?? savedProvider,
                CurrentModelText(),
                baseUrlBox.Text,
                XamlRoot,
                discoverStatus,
                showToast: false);
        };
    }

    private bool _autoTested;

    private static void SetConnectionStatus(TextBlock status, string message, bool error = false, bool pending = false)
    {
        status.Text = message;
        status.Foreground = UiKit.Brush(error ? "AppTextPrimaryBrush" : pending ? "AppTextSecondaryBrush" : "AppTextSecondaryBrush");
        status.FontWeight = error
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    private static bool SupportsHttpApiTest(ModelEndpoint endpoint) =>
        endpoint.Protocol != ModelProtocol.Gemini ||
        endpoint.Vendor.Equals("gemini", StringComparison.OrdinalIgnoreCase);

    private static ModelEndpoint ResolveFormEndpoint(string? apiKey, string provider, string model, string? baseUrl)
    {
        var effectiveModel = string.IsNullOrWhiteSpace(model)
            ? BrainLaunch.DefaultModelForProvider(provider)
            : model.Trim();
        return ModelEndpoints.Resolve(
            provider,
            effectiveModel,
            baseUrl ?? "",
            "",
            account => !string.IsNullOrWhiteSpace(apiKey) ? apiKey!.Trim() : CredentialManager.Read(account),
            name => Environment.GetEnvironmentVariable(name));
    }

    private async Task TestApiKeyAsync(string apiKey, string provider, string model, string baseUrl, Microsoft.UI.Xaml.XamlRoot xamlRoot, TextBlock? status = null, bool showToast = true)
    {
        try
        {
            var ep = ResolveFormEndpoint(apiKey, provider, model, baseUrl);
            if (!SupportsHttpApiTest(ep))
            {
                var skip = $"{ep.Label} does not use an HTTP chat API test (it runs locally or through its own app).";
                if (status != null) SetConnectionStatus(status, skip);
                if (showToast) UiKit.ShowSuccess(skip, xamlRoot);
                return;
            }
            var info = BrainLaunch.ProviderForName(provider);
            var missingKey = ep.RequiresApiKey && string.IsNullOrWhiteSpace(ep.ApiKey) &&
                info?.KeyAccount != null &&
                !ep.Vendor.Equals("opencode", StringComparison.OrdinalIgnoreCase);
            if (missingKey)
            {
                var hint = ep.Protocol == ModelProtocol.Gemini
                    ? $"Paste a {ep.Label} API key first."
                    : $"No API key saved for {ep.Label}. Paste your key above first.";
                if (status != null) SetConnectionStatus(status, hint, error: true);
                if (showToast) UiKit.ShowError(hint, xamlRoot);
                return;
            }
            if (string.IsNullOrWhiteSpace(ep.Model))
            {
                const string noModel = "No model selected. Type or discover a model id first.";
                if (status != null) SetConnectionStatus(status, noModel, error: true);
                if (showToast) UiKit.ShowError(noModel, xamlRoot);
                return;
            }

            if (status != null)
            {
                SetConnectionStatus(status, $"Testing a real API request with {ep.Label} ({ep.Model})…", pending: true);
            }
            var result = await ModelClient.TestConnectionAsync(ep, CancellationToken.None);
            if (status != null)
            {
                SetConnectionStatus(status, result.Ok ? $"API OK: {result.Message}" : $"API test failed: {result.Message}", error: !result.Ok);
            }
            if (showToast)
            {
                if (result.Ok) UiKit.ShowSuccess(result.Message, xamlRoot);
                else UiKit.ShowError(result.Message, xamlRoot);
            }
        }
        catch (Exception ex)
        {
            var message = $"Could not test API: {ex.Message}";
            if (status != null) SetConnectionStatus(status, message, error: true);
            if (showToast) UiKit.ShowError(message, xamlRoot);
        }
    }

    private async Task SaveApiKeyAsync(PasswordBox keyBox, string provider, string model, string baseUrl, SettingsManager settings, Microsoft.UI.Xaml.XamlRoot xamlRoot, TextBlock? status = null)
    {
        try
        {
            var enteredKey = (keyBox.Password ?? "").Trim();
            var info = BrainLaunch.ProviderForName(provider);
            var canonical = BrainLaunch.CanonicalProviderName(provider);
            var account = info?.KeyAccount;
            var nextModel = string.IsNullOrWhiteSpace(model)
                ? info?.DefaultModel ?? BrainLaunch.DefaultModelForProvider(canonical)
                : model.Trim();

            var effectiveKey = enteredKey;
            if (effectiveKey.Length == 0 && !string.IsNullOrWhiteSpace(account))
            {
                effectiveKey = (CredentialManager.Read(account) ?? "").Trim();
                if (effectiveKey.Length == 0 && account == "GEMINI_API_KEY")
                {
                    effectiveKey = settings.Get("ApiKey", "").Trim();
                }
            }

            var ep = ResolveFormEndpoint(effectiveKey, canonical, nextModel, baseUrl);
            var keyRequired = account != null && ep.RequiresApiKey;
            if (keyRequired && string.IsNullOrWhiteSpace(ep.ApiKey))
            {
                var message = ep.Vendor.Equals("opencode", StringComparison.OrdinalIgnoreCase)
                    ? "Enter an OpenCode API key first. OpenCode Zen free models only work inside the OpenCode app; external clients need an OpenCode Go/paid key (opencode.ai)."
                    : $"Paste a {ep.Label} API key first.";
                if (status != null) SetConnectionStatus(status, message, error: true);
                UiKit.ShowError(message, xamlRoot);
                return;
            }

            var testable = SupportsHttpApiTest(ep);
            ModelClient.ConnectionTestResult? test = null;
            if (testable)
            {
                if (status != null)
                {
                    SetConnectionStatus(status, $"Testing API with {ep.Label} ({ep.Model}) before saving…", pending: true);
                }
                test = await ModelClient.TestConnectionAsync(ep, CancellationToken.None);
                if (test.AuthRejected)
                {
                    var message = $"Not saved: {test.Message}";
                    if (status != null) SetConnectionStatus(status, message, error: true);
                    UiKit.ShowError(message, xamlRoot);
                    return;
                }
            }

            if (!string.IsNullOrWhiteSpace(account) && !string.IsNullOrWhiteSpace(effectiveKey))
            {
                var existingKey = CredentialManager.Read(account);
                if (!string.Equals(existingKey, effectiveKey, StringComparison.Ordinal) &&
                    !CredentialManager.Write(account, effectiveKey))
                {
                    var message = $"Windows did not save {account}.";
                    if (status != null) SetConnectionStatus(status, message, error: true);
                    UiKit.ShowError(message, xamlRoot);
                    return;
                }
            }

            var trimmedBaseUrl = (baseUrl ?? "").Trim();
            if (account == "GEMINI_API_KEY") settings.Set("ApiKey", "");

            // Live apply: hand the key and provider to the running brain over
            // its local control channel, so the next task uses them with no
            // restart. Only reconnect when the live handoff did not succeed.
            var applied = false;
            if (_state != null)
            {
                var keyOk = true;
                if (!string.IsNullOrWhiteSpace(account) && !string.IsNullOrWhiteSpace(effectiveKey))
                {
                    var keyReply = await BrainControl.CallAsync(_state.BrainUrl, "set_key", new { env = account, value = effectiveKey });
                    keyOk = keyReply.Ok;
                }
                var spec = BrainLaunch.ProviderSpec(canonical, nextModel);
                var providerReply = await BrainControl.CallAsync(_state.BrainUrl, "set_provider", new { provider = spec, base_url = trimmedBaseUrl });
                applied = keyOk && providerReply.Ok;
                _state.ApplyConnectionSettings(canonical, nextModel, reconnect: !applied, baseUrl: trimmedBaseUrl);
            }
            else
            {
                settings.Set("provider", canonical);
                settings.Set("model", nextModel);
                settings.Set("baseUrl", trimmedBaseUrl);
            }
            if (applied && enteredKey.Length > 0) keyBox.Password = "";

            var brainNote = applied
                ? "The brain is using it now."
                : "VoxClick is reconnecting with the saved settings.";
            string finalMessage;
            bool finalOk;
            if (!testable)
            {
                finalMessage = $"{ep.Label} saved. No HTTP chat API to test for this provider. {brainNote}";
                finalOk = true;
            }
            else if (test != null && test.Ok)
            {
                finalMessage = $"{test.Message} Saved. {brainNote}";
                finalOk = true;
            }
            else
            {
                finalMessage = $"Saved, but the real API test failed: {test?.Message ?? "unknown error"} {brainNote}";
                finalOk = false;
            }
            if (status != null) SetConnectionStatus(status, finalMessage, error: !finalOk);
            if (finalOk) UiKit.ShowSuccess(finalMessage, xamlRoot);
            else UiKit.ShowError(finalMessage, xamlRoot);
        }
        catch (Exception ex)
        {
            var message = $"Could not save key: {ex.Message}";
            if (status != null) SetConnectionStatus(status, message, error: true);
            UiKit.ShowError(message, xamlRoot);
        }
    }
}

public sealed partial class PhoneSettingsPage : Page
{
    private readonly AppState _state;

    public PhoneSettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        // The phone hub address comes from the brain; keep it in sync
        // with Settings > Phone but normally it just follows the brain URL.
        var hubUrl = UiKit.TextInput(
            $"e.g. {BrainLaunch.DefaultBrainUrl}",
            _state?.BrainUrl ?? "");

        // The phone pair URL was generated at pairing time; just show it.
        var pairUrl = UiKit.TextInput(
            "Displays the URL the Android app should open; read-only",
            "");

        var sensitiveSwitch = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = _state?.PhoneSensitiveConfirmations ?? true,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sensitiveSwitch.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        sensitiveSwitch.Toggled += (_, _) =>
        {
            if (_state != null)
            {
                _state.PhoneSensitiveConfirmations = sensitiveSwitch.IsOn;
            }
        };

        var phoneSection = SettingsUi.Page(
            Loc.Get("settings.pagePhone"),
            Loc.Get("settings.pagePhoneSubtitle"),
            SettingsUi.Row("Brain WebSocket URL", "", hubUrl, AppIconKind.Globe),
            SettingsUi.Row("Pair URL", "", pairUrl, AppIconKind.Globe),
            SettingsUi.Row("Confirm sensitive actions", null, sensitiveSwitch, AppIconKind.Check),
            SettingsUi.Divider(),
            SettingsUi.Card(
                "Pair",
                "Open the VoxClick Android app, choose Pair, and scan the QR code or"
                + " type the pair URL above. The QR code is in the menu (Settings > Phone)"
                + " or printed by the CLI: `voxclick phone pair --json`.",
                SettingsUi.SmallButton("Pair another phone", null, AppIconKind.Plus, primary: false),
                SettingsUi.SmallButton("Rotate token", null, AppIconKind.ArrowRight, primary: false)));

        Content = SettingsUi.Page(
            Loc.Get("settings.pagePhone"),
            Loc.Get("settings.pagePhoneCompanionSubtitle"),
            phoneSection);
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
            Loc.Get("settings.pagePermissions"),
            Loc.Get("settings.pagePermissionsSubtitle"),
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
        // The registry entry is the truth: read it, and write it when toggled.
        var startAtLoginToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = preferencesState?.StartAtLogin ?? StartupRegistration.IsEnabled(),
        };
        startAtLoginToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        startAtLoginToggle.Toggled += (s, e) =>
        {
            if (preferencesState != null)
            {
                preferencesState.StartAtLogin = startAtLoginToggle.IsOn;
                if (startAtLoginToggle.IsOn != preferencesState.StartAtLogin)
                {
                    startAtLoginToggle.IsOn = preferencesState.StartAtLogin;  // Windows refused
                }
            }
        };

        // Updates
        var updateToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = preferencesState?.UpdateDaily ?? settings.GetBool("updateDaily", false),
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

        var wakeBox = UiKit.TextInput(
            "One wake phrase per line, e.g. hey vox",
            preferencesState?.WakePhrasesText
                ?? string.Join(Environment.NewLine, WakeWordListener.DefaultPhrases),
            multiline: true,
            minHeight: 92);
        wakeBox.AcceptsReturn = true;
        wakeBox.TextWrapping = TextWrapping.Wrap;
        var wakeStatus = UiKit.Text(
            "The desktop listener owns wake detection; the brain wake gate stays off so a phrase never starts a turn twice.",
            UiTextStyle.Caption,
            wrap: true);
        var saveWakeButton = SettingsUi.SmallButton("Save wake phrases", null, AppIconKind.Check);
        saveWakeButton.HorizontalAlignment = HorizontalAlignment.Left;
        saveWakeButton.Click += (_, _) =>
        {
            if (preferencesState != null)
            {
                preferencesState.WakePhrasesText = wakeBox.Text;
            }
            else
            {
                settings.Set("wakePhrases", string.Join(Environment.NewLine, WakeWordListener.ParsePhrases(wakeBox.Text)));
            }
            wakeStatus.Text = "Saved wake phrases. The listener restarts if hands-free is on.";
        };

        var voiceSection = SettingsUi.Card(
            "Voice",
            "Microphone behaviour between voice turns.",
            SettingsUi.Row("Hands-free wake word", null, handsFreeToggle, AppIconKind.Waveform),
            SettingsUi.Divider(),
            SettingsUi.Row(
                "Keep microphone warm between voice turns",
                "Pre-opens the microphone so push-to-talk starts instantly. Turn off if another app needs exclusive microphone access.",
                hotMicToggle,
                AppIconKind.Mic),
            UiKit.Field("Wake phrases (one per line)", wakeBox),
            saveWakeButton,
            wakeStatus);

        var plansToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = preferencesState?.Plans ?? settings.GetBool("plans", true),
        };
        plansToggle.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        plansToggle.Toggled += (_, _) =>
        {
            if (preferencesState != null) preferencesState.Plans = plansToggle.IsOn;
            else settings.Set("plans", plansToggle.IsOn);
        };

        var plansSection = SettingsUi.Card(
            "Planning",
            "Multi-step plans let the model break compound requests into ordered steps with worker roles.",
            SettingsUi.Row(
                "Typed multi-step plans",
                "On by default. Turn off only if you want simple single-line planning.",
                plansToggle,
                AppIconKind.Command));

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
            Loc.Get("settings.pagePreferences"),
            Loc.Get("settings.pagePreferencesSubtitle"),
            startupSection,
            voiceSection,
            plansSection,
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
            Loc.Get("settings.pagePractice"),
            Loc.Get("settings.pagePracticeSubtitle"),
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
            Loc.Get("settings.pageHistory"),
            Loc.Get("settings.pageHistorySubtitle"),
            historyCard);
    }
}

public sealed partial class AppNotesSettingsPage : Page
{
    private static string NotesPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoxClick", "app_notes.txt");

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
            Loc.Get("settings.pageAppNotes"),
            Loc.Get("settings.pageAppNotesSubtitle"),
            card);
    }
}

public sealed partial class RemindersSettingsPage : Page
{
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly StackPanel _addTaskOptions = new() { Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly TextBox _textBox = UiKit.TextInput("What should it say or do?");
    private readonly TextBox _whenBox = UiKit.TextInput("When, e.g. every morning at 8 / at 18:00");
    private readonly TextBox _instructionBox = UiKit.TextInput("Task instruction sent to the brain (optional)");
    private readonly CheckBox _taskCheck = new() { Content = "Run as a task when due (approvals still apply)" };

    private sealed record ScheduleItem(
        int Id, string Text, double DueAt, string Repeat, string Kind,
        string Instruction, string LastResult, bool Done);

    public RemindersSettingsPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void InitializeComponent()
    {
        _taskCheck.Checked += (_, _) => _addTaskOptions.Visibility = Visibility.Visible;
        _taskCheck.Unchecked += (_, _) => _addTaskOptions.Visibility = Visibility.Collapsed;
        _addTaskOptions.Children.Add(_instructionBox);

        var addButton = SettingsUi.SmallButton(Loc.Get("common.add"), null, AppIconKind.Plus, primary: true);
        addButton.Click += async (_, _) =>
        {
            var text = _textBox.Text?.Trim() ?? "";
            var when = _whenBox.Text?.Trim() ?? "";
            if (text.Length == 0 || when.Length == 0) return;
            addButton.IsEnabled = false;
            var args = new List<string> { "remind", "add", text, when };
            if (_taskCheck.IsChecked == true)
            {
                args.Add("--task");
                var instruction = _instructionBox.Text?.Trim() ?? "";
                if (instruction.Length > 0)
                {
                    args.Add("--instruction");
                    args.Add(instruction);
                }
            }
            await BrainCli.RunAsync(args.ToArray());
            _textBox.Text = "";
            _whenBox.Text = "";
            _instructionBox.Text = "";
            _taskCheck.IsChecked = false;
            await RefreshAsync();
            addButton.IsEnabled = true;
        };

        var addRow = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            RowSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        Grid.SetColumn(_textBox, 0);
        Grid.SetRow(_textBox, 0);
        Grid.SetColumn(_whenBox, 1);
        Grid.SetRow(_whenBox, 1);
        Grid.SetColumn(addButton, 2);
        Grid.SetRow(addButton, 1);
        addButton.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumnSpan(_taskCheck, 3);
        Grid.SetRow(_taskCheck, 2);
        addRow.Children.Add(_textBox);
        addRow.Children.Add(_whenBox);
        addRow.Children.Add(addButton);
        addRow.Children.Add(_taskCheck);

        Content = SettingsUi.Page(
            Loc.Get("settings.pageReminders"),
            Loc.Get("settings.pageRemindersSubtitle"),
            SettingsUi.Card("Add", "Try \"every morning at 8\" or \"every weekday at 9\".", addRow, _addTaskOptions),
            SettingsUi.Card("Upcoming", "Edit text, time or task instruction, or delete an item.", _list));
    }

    private async Task RefreshAsync()
    {
        _list.Children.Clear();
        var result = await BrainCli.RunAsync("remind", "list", "--json");
        if (result == null)
        {
            _list.Children.Add(SettingsUi.Caption("The brain's Python was not found; reminders cannot be loaded."));
            return;
        }
        if (result.ExitCode != 0)
        {
            _list.Children.Add(SettingsUi.Caption(string.IsNullOrWhiteSpace(result.Stderr)
                ? "Could not load reminders."
                : result.Stderr.Trim()));
            return;
        }
        List<ScheduleItem> items;
        try
        {
            items = ParseItems(result.Stdout);
        }
        catch (Exception ex)
        {
            _list.Children.Add(SettingsUi.Caption("Could not read reminders: " + ex.Message));
            return;
        }
        if (items.Count == 0)
        {
            _list.Children.Add(SettingsUi.Caption("No reminders or scheduled tasks yet."));
            return;
        }
        foreach (var item in items)
        {
            _list.Children.Add(BuildRow(item));
        }
    }

    private UIElement BuildRow(ScheduleItem item)
    {
        var title = UiKit.Text(item.Text, UiTextStyle.BodyStrong, wrap: true);
        var when = item.DueAt > 0
            ? DateTimeOffset.FromUnixTimeSeconds((long)item.DueAt).ToLocalTime().ToString("MMM d, HH:mm")
            : "";
        var meta = (item.Kind == "task" ? "task · " : "reminder · ") + when;
        if (!string.IsNullOrWhiteSpace(item.Repeat)) meta += " · repeats " + item.Repeat;
        if (!string.IsNullOrWhiteSpace(item.LastResult)) meta += " · last: " + item.LastResult;
        var details = new StackPanel { Spacing = 3 };
        details.Children.Add(title);
        details.Children.Add(UiKit.Text(meta, UiTextStyle.Caption, wrap: true));

        var editText = UiKit.TextInput("Text", item.Text);
        var editWhen = UiKit.TextInput("New time (leave empty to keep)", "");
        var editInstruction = UiKit.TextInput("Task instruction", item.Instruction);
        var editKind = new CheckBox { Content = "Run as task", IsChecked = item.Kind == "task" };
        var editPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        var save = SettingsUi.SmallButton(Loc.Get("common.save"), null, AppIconKind.Check, primary: true);
        var cancel = SettingsUi.SmallButton(Loc.Get("common.cancel"));
        var editButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        editButtons.Children.Add(save);
        editButtons.Children.Add(cancel);
        editPanel.Children.Add(editText);
        editPanel.Children.Add(editWhen);
        editPanel.Children.Add(editKind);
        editPanel.Children.Add(editInstruction);
        editPanel.Children.Add(editButtons);

        save.Click += async (_, _) =>
        {
            var text = editText.Text?.Trim() ?? "";
            if (text.Length == 0) return;
            save.IsEnabled = false;
            var args = new List<string> { "remind", "edit", item.Id.ToString(), "--text", text };
            var whenText = editWhen.Text?.Trim() ?? "";
            if (whenText.Length > 0)
            {
                args.Add("--when");
                args.Add(whenText);
            }
            if (editKind.IsChecked == true)
            {
                args.Add("--kind");
                args.Add("task");
                var instruction = editInstruction.Text?.Trim() ?? "";
                args.Add("--instruction");
                args.Add(instruction.Length > 0 ? instruction : text);
            }
            else
            {
                args.Add("--kind");
                args.Add("reminder");
            }
            await BrainCli.RunAsync(args.ToArray());
            await RefreshAsync();
        };
        cancel.Click += (_, _) =>
        {
            editPanel.Visibility = Visibility.Collapsed;
            details.Visibility = Visibility.Visible;
        };

        var edit = SettingsUi.SmallButton(Loc.Get("common.edit"), null, AppIconKind.Sliders);
        edit.VerticalAlignment = VerticalAlignment.Top;
        edit.Click += (_, _) =>
        {
            editPanel.Visibility = Visibility.Visible;
            details.Visibility = Visibility.Collapsed;
            editText.Text = item.Text;
            editWhen.Text = "";
            editInstruction.Text = item.Instruction;
            editKind.IsChecked = item.Kind == "task";
        };
        var delete = SettingsUi.SmallButton(Loc.Get("common.delete"), null, AppIconKind.Trash);
        delete.VerticalAlignment = VerticalAlignment.Top;
        delete.Click += async (_, _) =>
        {
            delete.IsEnabled = false;
            await BrainCli.RunAsync("remind", "remove", item.Id.ToString());
            await RefreshAsync();
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        actions.Children.Add(edit);
        actions.Children.Add(delete);

        var grid = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(details);
        stack.Children.Add(editPanel);
        Grid.SetColumn(stack, 0);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(stack);
        grid.Children.Add(actions);
        return new Border
        {
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(12, 10, 12, 10),
            Child = grid,
        };
    }

    private static List<ScheduleItem> ParseItems(string json)
    {
        var items = new List<ScheduleItem>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("reminders", out var array)
            || array.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return items;
        }
        foreach (var el in array.EnumerateArray())
        {
            if (el.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            var id = el.TryGetProperty("id", out var idEl) && idEl.ValueKind == System.Text.Json.JsonValueKind.Number
                && idEl.TryGetInt32(out var parsedId) ? parsedId : 0;
            var text = ScheduleString(el, "text");
            if (id <= 0 || text.Length == 0) continue;
            var due = el.TryGetProperty("due_at", out var dueEl) && dueEl.ValueKind == System.Text.Json.JsonValueKind.Number
                && dueEl.TryGetDouble(out var dueSeconds) ? dueSeconds : 0;
            var done = el.TryGetProperty("done", out var doneEl) && doneEl.ValueKind == System.Text.Json.JsonValueKind.True;
            items.Add(new ScheduleItem(
                id, text, due, ScheduleString(el, "repeat"), ScheduleString(el, "kind"),
                ScheduleString(el, "instruction"), ScheduleString(el, "last_result"), done));
        }
        return items;
    }

    private static string ScheduleString(System.Text.Json.JsonElement el, string name) =>
        el.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}

public sealed partial class MemorySettingsPage : Page
{
    private readonly StackPanel _factsList = new() { Spacing = 8 };
    private readonly StackPanel _proposalsList = new() { Spacing = 8 };
    private readonly StackPanel _quarantineList = new() { Spacing = 8 };
    private readonly TextBlock _status = new();
    private readonly TextBox _addBox;

    private sealed record MemoryFact(string Id, string Content, string Source, string FactKey, double CreatedAt);

    public MemorySettingsPage()
    {
        _addBox = UiKit.TextInput("Add a fact, e.g. my dentist is Dr Rao");
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void InitializeComponent()
    {
        var addButton = SettingsUi.SmallButton("Remember", null, AppIconKind.Plus, primary: true);
        addButton.Click += async (_, _) =>
        {
            var text = _addBox.Text?.Trim() ?? "";
            if (text.Length == 0) return;
            addButton.IsEnabled = false;
            await BrainCli.RunAsync("memory", "add", text);
            _addBox.Text = "";
            await RefreshAsync();
            addButton.IsEnabled = true;
        };
        var addRow = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(_addBox, 0);
        Grid.SetColumn(addButton, 1);
        addButton.VerticalAlignment = VerticalAlignment.Center;
        addRow.Children.Add(_addBox);
        addRow.Children.Add(addButton);

        _status.Text = "Loading memory...";
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Opacity = 0.75;

        Content = SettingsUi.Page(
            Loc.Get("settings.pageMemory"),
            Loc.Get("settings.pageMemorySubtitle"),
            SettingsUi.Card("Add a fact", "Stored locally in memory.db in the brain's data folder.", addRow, _status),
            SettingsUi.Card("Facts", "Active facts. Edit to replace a value (the old version stays in history).", _factsList),
            SettingsUi.Card("Proposals", "Facts suggested by tasks and sessions. They only answer after you accept them.", _proposalsList),
            SettingsUi.Card("Quarantine", "Untrusted text held back from answers because it looked like an injection.", _quarantineList));
    }

    private async Task RefreshAsync()
    {
        _status.Text = "";
        await RefreshSectionAsync(_factsList, "list", withActions: true);
        await RefreshSectionAsync(_proposalsList, "proposals", withActions: false);
        await RefreshSectionAsync(_quarantineList, "quarantine", withActions: false);
        if (_factsList.Children.Count == 0 && _proposalsList.Children.Count == 0 && _quarantineList.Children.Count == 0)
        {
            _status.Text = "No facts in memory yet. Say \"remember that ...\" or add one above.";
        }
    }

    private async Task RefreshSectionAsync(StackPanel target, string action, bool withActions)
    {
        target.Children.Clear();
        var result = await BrainCli.RunAsync("memory", action, "--json");
        if (result == null)
        {
            target.Children.Add(SettingsUi.Caption("The brain's Python was not found; memory cannot be loaded."));
            return;
        }
        if (result.ExitCode != 0)
        {
            target.Children.Add(SettingsUi.Caption(string.IsNullOrWhiteSpace(result.Stderr)
                ? "Could not load memory."
                : result.Stderr.Trim()));
            return;
        }
        List<MemoryFact> facts;
        try
        {
            facts = ParseFacts(result.Stdout);
        }
        catch (Exception ex)
        {
            target.Children.Add(SettingsUi.Caption("Could not read memory: " + ex.Message));
            return;
        }
        if (facts.Count == 0)
        {
            target.Children.Add(SettingsUi.Caption(action == "list" ? "No active facts." : "Nothing here."));
            return;
        }
        foreach (var fact in facts)
        {
            target.Children.Add(withActions ? BuildFactRow(fact) : BuildProposalRow(fact, action == "quarantine"));
        }
    }

    private UIElement BuildFactRow(MemoryFact fact)
    {
        var header = new StackPanel { Spacing = 3 };
        var content = UiKit.Text(fact.Content, UiTextStyle.BodyStrong, wrap: true);
        header.Children.Add(content);
        var meta = $"source: {fact.Source}";
        if (!string.IsNullOrWhiteSpace(fact.FactKey)) meta += $" · {fact.FactKey}";
        if (fact.CreatedAt > 0)
        {
            meta += " · " + DateTimeOffset.FromUnixTimeSeconds((long)fact.CreatedAt).ToLocalTime().ToString("yyyy-MM-dd");
        }
        header.Children.Add(UiKit.Text(meta, UiTextStyle.Caption, wrap: true));

        var editBox = UiKit.TextInput("Corrected fact", fact.Content);
        var editPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        var save = SettingsUi.SmallButton(Loc.Get("common.save"), null, AppIconKind.Check, primary: true);
        var cancel = SettingsUi.SmallButton(Loc.Get("common.cancel"));
        var editButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        editButtons.Children.Add(save);
        editButtons.Children.Add(cancel);
        editPanel.Children.Add(editBox);
        editPanel.Children.Add(editButtons);

        save.Click += async (_, _) =>
        {
            var text = editBox.Text?.Trim() ?? "";
            if (text.Length == 0) return;
            save.IsEnabled = false;
            await BrainCli.RunAsync("memory", "edit", fact.Id, text);
            await RefreshAsync();
        };
        cancel.Click += (_, _) =>
        {
            editPanel.Visibility = Visibility.Collapsed;
            content.Visibility = Visibility.Visible;
        };

        var edit = SettingsUi.SmallButton(Loc.Get("common.edit"), null, AppIconKind.Sliders);
        edit.VerticalAlignment = VerticalAlignment.Center;
        edit.Click += (_, _) =>
        {
            editPanel.Visibility = Visibility.Visible;
            content.Visibility = Visibility.Collapsed;
            editBox.Text = fact.Content;
            editBox.Focus(FocusState.Programmatic);
        };
        var delete = SettingsUi.SmallButton(Loc.Get("common.delete"), null, AppIconKind.Trash);
        delete.VerticalAlignment = VerticalAlignment.Center;
        delete.Click += async (_, _) =>
        {
            delete.IsEnabled = false;
            await BrainCli.RunAsync("memory", "delete", fact.Id);
            await RefreshAsync();
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        actions.Children.Add(edit);
        actions.Children.Add(delete);

        var grid = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(header);
        stack.Children.Add(editPanel);
        Grid.SetColumn(stack, 0);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(stack);
        grid.Children.Add(actions);
        return new Border
        {
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(12, 10, 12, 10),
            Child = grid,
        };
    }

    private UIElement BuildProposalRow(MemoryFact fact, bool readOnly)
    {
        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(UiKit.Text(fact.Content, UiTextStyle.BodyStrong, wrap: true));
        info.Children.Add(UiKit.Text($"source: {fact.Source}" + (string.IsNullOrWhiteSpace(fact.FactKey) ? "" : $" · {fact.FactKey}"), UiTextStyle.Caption, wrap: true));

        if (readOnly)
        {
            return new Border
            {
                Background = UiKit.Brush("AppSurfaceSunkenBrush"),
                BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
                Padding = new Thickness(12, 10, 12, 10),
                Child = info,
            };
        }

        var accept = SettingsUi.SmallButton("Accept", null, AppIconKind.Check, primary: true);
        accept.VerticalAlignment = VerticalAlignment.Center;
        accept.Click += async (_, _) =>
        {
            accept.IsEnabled = false;
            await BrainCli.RunAsync("memory", "accept", fact.Id);
            await RefreshAsync();
        };
        var reject = SettingsUi.SmallButton("Reject", null, AppIconKind.Close);
        reject.VerticalAlignment = VerticalAlignment.Center;
        reject.Click += async (_, _) =>
        {
            reject.IsEnabled = false;
            await BrainCli.RunAsync("memory", "reject", fact.Id);
            await RefreshAsync();
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        actions.Children.Add(accept);
        actions.Children.Add(reject);

        var grid = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(info, 0);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(info);
        grid.Children.Add(actions);
        return new Border
        {
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(12, 10, 12, 10),
            Child = grid,
        };
    }

    private static List<MemoryFact> ParseFacts(string json)
    {
        var facts = new List<MemoryFact>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("facts", out var array)
            || array.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return facts;
        }
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            var id = ReadString(item, "id");
            var text = ReadString(item, "content");
            if (id.Length == 0 || text.Length == 0) continue;
            var createdAt = item.TryGetProperty("created_at", out var ca)
                && ca.ValueKind == System.Text.Json.JsonValueKind.Number
                && ca.TryGetDouble(out var seconds)
                    ? seconds
                    : 0;
            facts.Add(new MemoryFact(id, text, ReadString(item, "source"), ReadString(item, "fact_key"), createdAt));
        }
        return facts;
    }

    private static string ReadString(System.Text.Json.JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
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
            CreateToggleSetting("Start VoxClick at login", "StartAtLogin", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Check for updates daily", "UpdateDaily", null));

        var behaviorSection = SettingsUi.Card(
            "Behavior",
            null,
            CreateToggleSetting("Show buddy (on-screen companion)", "ShowBuddy", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Buddy follows cursor", "FollowCursor", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Let model see VoxClick's own windows", "LetModelSeeVoxClick", null),
            SettingsUi.Divider(),
            CreateNumberSetting("Buddy speed", "Speed", 0.1, 2.0, 0.1));

        var drawingsSection = SettingsUi.Card(
            "Drawings (Guide Mode)",
            null,
            CreateToggleSetting("Enable drawings", "DrawingOn", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Model sees drawings", "DrawingsVisible", null));

        Content = SettingsUi.Page(
            Loc.Get("settings.pageGeneral"),
            Loc.Get("settings.pageGeneralSubtitle"),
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
    private TextBlock _apiStatusText = null!;
    private bool _autoTested;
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
        _apiStatusText = UiKit.Text("Click Test API to send a real chat request with the selected provider and model.", UiTextStyle.Caption, wrap: true);

        var testApiButton = SettingsUi.SmallButton("Test API", () => { _ = TestCurrentApiAsync(); }, AppIconKind.Refresh, primary: true);
        var providerSection = SettingsUi.Card(
            "Model Provider",
            "Choose the provider, model and optional custom model id.",
            UiKit.Field("Provider", CreateProviderCombo()),
            UiKit.Field("Model", CreateModelCombo()),
            UiKit.Field("Custom", CreateCustomModelBox()),
            testApiButton,
            _apiStatusText,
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
        providerKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.test"), () => TestKey(_providerKeyLabel.Text, _providerKeyBox, _providerKeySaved)));
        providerKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.save"), () => SaveKey(_providerKeyLabel.Text, _providerKeyBox, _providerKeySaved), primary: true));

        var openAiKeyLabel = UiKit.Text("OPENAI_API_KEY", UiTextStyle.MonoSmall);
        openAiKeyLabel.Width = 180;
        openAiKeyLabel.VerticalAlignment = VerticalAlignment.Center;
        var openAiKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        openAiKeyRow.Children.Add(openAiKeyLabel);
        openAiKeyRow.Children.Add(_openAiKeyBox);
        openAiKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.test"), () => TestKey("OPENAI_API_KEY", _openAiKeyBox, _openAiKeyStatus)));
        openAiKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.save"), () => SaveKey("OPENAI_API_KEY", _openAiKeyBox, _openAiKeyStatus), primary: true));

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
        links.Children.Add(CreateLinkButton("OpenCode Zen keys & docs", "https://opencode.ai/docs/zen/"));
        var infoSection = SettingsUi.Card(
            "Model Information",
            "VoxClick works with any model. One OpenRouter key gives you most models. OpenAI, Anthropic, and Gemini keys work directly.",
            links);

        Loaded += async (_, _) =>
        {
            UpdateKeyStatus();
            if (_autoTested || XamlRoot == null) return;
            _autoTested = true;
            await TestCurrentApiAsync(showToast: false);
        };

        Content = SettingsUi.Page(
            Loc.Get("settings.pageModels"),
            Loc.Get("settings.pageModelsSubtitle"),
            providerSection,
            keysSection,
            chatGptSection,
            infoSection);
    }

    private UIElement CreateProviderCombo()
    {
        var names = BrainLaunch.PlannerProviderNames.ToArray();
        if (names.Length == 0) names = new[] { "OpenRouter" };
        _providerCombo = SettingsUi.Combo(names);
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
                if (_apiStatusText != null)
                {
                    SetModelStatus(_apiStatusText, "Provider changed. Click Test API to verify the selected model answers.");
                }
            }
        }
    }

    private string[] GetModelsForProvider(string provider)
    {
        var models = BrainLaunch.ModelSuggestionsForProvider(provider).ToArray();
        if (models.Length > 0) return models;
        return provider switch
        {
            "Demo" => new[] { "demo" },
            "Local only" or "Local only (no key, no network)" => new[] { "local" },
            _ => Array.Empty<string>(),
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
                if (hasKey)
                {
                    _keyStatusText.Text = $"Key for {providerInfo.Name} is saved in Windows Credential Manager. Click Test API to confirm the selected model answers.";
                    _keyStatusText.Foreground = UiKit.Brush("AppTextSecondaryBrush");
                    _keyStatusText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                }
                else if (providerInfo.Name == "OpenCode Zen")
                {
                    _keyStatusText.Text = "No OPENCODE_API_KEY saved. OpenCode Zen free models only work inside the OpenCode app; external clients need an OpenCode Go/paid key (opencode.ai). Paste it below and click Save.";
                    _keyStatusText.Foreground = UiKit.Brush("AppTextPrimaryBrush");
                    _keyStatusText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                }
                else
                {
                    _keyStatusText.Text = $"No {providerInfo.KeyAccount} saved. Paste your {providerInfo.Name} key below and click Save.";
                    _keyStatusText.Foreground = UiKit.Brush("AppTextPrimaryBrush");
                    _keyStatusText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                }
            }
        }
        else
        {
            if (_providerKeyLabel != null) _providerKeyLabel.Text = "No key needed";
            if (_keyStatusText != null)
            {
                _keyStatusText.Text = $"{providerInfo?.Name ?? "This provider"} needs no API key (local or built-in). Click Test API to check whether it is reachable.";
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

    private static bool SupportsHttpApiTest(ModelEndpoint endpoint) =>
        endpoint.Protocol != ModelProtocol.Gemini ||
        endpoint.Vendor.Equals("gemini", StringComparison.OrdinalIgnoreCase);

    private static void SetModelStatus(TextBlock status, string message, bool error = false, bool pending = false)
    {
        status.Text = message;
        status.Foreground = UiKit.Brush(error ? "AppTextPrimaryBrush" : "AppTextSecondaryBrush");
        status.FontWeight = error
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    private static ModelEndpoint EndpointForKey(string envVar, string enteredKey)
    {
        var state = App.Current.GetService<AppState>();
        var settings = App.Current.GetService<SettingsManager>();
        var currentProvider = BrainLaunch.CanonicalProviderName(state?.Provider ?? "");
        string provider;
        string model;
        string baseUrl;
        if (envVar == "OPENAI_API_KEY" && !currentProvider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            provider = "OpenAI";
            model = BrainLaunch.DefaultModelForProvider(provider);
            baseUrl = "";
        }
        else
        {
            provider = string.IsNullOrWhiteSpace(currentProvider) ? "OpenRouter" : currentProvider;
            model = state?.Model ?? "";
            baseUrl = settings?.Get("baseUrl", settings?.Get("BaseUrl", "") ?? "") ?? "";
        }
        return ModelEndpoints.Resolve(
            provider,
            model,
            baseUrl,
            "",
            account => !string.IsNullOrWhiteSpace(enteredKey) ? enteredKey.Trim() : CredentialManager.Read(account),
            name => Environment.GetEnvironmentVariable(name));
    }

    private async Task TestCurrentApiAsync(bool showToast = true)
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;
        try
        {
            var ep = state.CurrentModelEndpoint();
            if (!SupportsHttpApiTest(ep))
            {
                var skip = $"{ep.Label} does not use an HTTP chat API test (it runs locally or through its own app).";
                SetModelStatus(_apiStatusText, skip);
                if (showToast) UiKit.ShowSuccess(skip, XamlRoot);
                return;
            }
            if (ep.RequiresApiKey && string.IsNullOrWhiteSpace(ep.ApiKey))
            {
                var message = ep.Vendor.Equals("opencode", StringComparison.OrdinalIgnoreCase)
                    ? "No OPENCODE_API_KEY saved. OpenCode Zen free models only work inside the OpenCode app; external clients need an OpenCode Go/paid key (opencode.ai). Paste it below and Save, then Test API."
                    : $"No API key saved for {ep.Label}. Paste the key below and Save first.";
                SetModelStatus(_apiStatusText, message, error: true);
                if (showToast) UiKit.ShowError(message, XamlRoot);
                return;
            }
            if (string.IsNullOrWhiteSpace(ep.Model))
            {
                const string noModel = "No model selected. Type or pick a model first.";
                SetModelStatus(_apiStatusText, noModel, error: true);
                if (showToast) UiKit.ShowError(noModel, XamlRoot);
                return;
            }

            SetModelStatus(_apiStatusText, $"Testing a real API request with {ep.Label} ({ep.Model})…", pending: true);
            var result = await ModelClient.TestConnectionAsync(ep, CancellationToken.None);
            SetModelStatus(_apiStatusText, result.Ok ? $"API OK: {result.Message}" : $"API test failed: {result.Message}", error: !result.Ok);
            if (showToast)
            {
                if (result.Ok) UiKit.ShowSuccess(result.Message, XamlRoot);
                else UiKit.ShowError(result.Message, XamlRoot);
            }
        }
        catch (Exception ex)
        {
            var message = $"Could not test API: {ex.Message}";
            SetModelStatus(_apiStatusText, message, error: true);
            if (showToast) UiKit.ShowError(message, XamlRoot);
        }
    }

    private async void TestKey(string envVar, PasswordBox box, TextBlock status)
    {
        if (string.IsNullOrWhiteSpace(envVar) || envVar == "No key needed")
        {
            SetModelStatus(status, "This provider needs no API key; use Test API above.");
            return;
        }
        var key = box.Password.Trim();
        if (key.Length == 0)
        {
            SetModelStatus(status, "Paste a key first.", error: true);
            return;
        }

        var ep = EndpointForKey(envVar, key);
        if (!SupportsHttpApiTest(ep))
        {
            SetModelStatus(status, $"{ep.Label} does not use an HTTP chat API test.");
            return;
        }
        SetModelStatus(status, $"Testing real API with {ep.Label} ({ep.Model})…", pending: true);
        ModelClient.ConnectionTestResult result;
        try
        {
            result = await ModelClient.TestConnectionAsync(ep, CancellationToken.None);
        }
        catch (Exception ex)
        {
            SetModelStatus(status, $"Could not test API: {ex.Message}", error: true);
            return;
        }
        SetModelStatus(status, result.Ok ? $"OK: {result.Message}" : $"API test failed: {result.Message}", error: !result.Ok);
    }

    private async void SaveKey(string envVar, PasswordBox box, TextBlock status)
    {
        if (string.IsNullOrWhiteSpace(envVar) || envVar == "No key needed")
        {
            SetModelStatus(status, "This provider needs no API key; use Save in Settings > Connection to apply the provider.");
            return;
        }
        var key = box.Password.Trim();
        if (key.Length == 0)
        {
            SetModelStatus(status, "Paste a key first.", error: true);
            return;
        }

        var ep = EndpointForKey(envVar, key);
        ModelClient.ConnectionTestResult? test = null;
        if (SupportsHttpApiTest(ep))
        {
            SetModelStatus(status, $"Testing real API with {ep.Label} ({ep.Model}) before saving…", pending: true);
            test = await ModelClient.TestConnectionAsync(ep, CancellationToken.None);
            if (test.AuthRejected)
            {
                SetModelStatus(status, $"Not saved: {test.Message}", error: true);
                return;
            }
        }

        if (!CredentialManager.Write(envVar, key))
        {
            SetModelStatus(status, $"Windows did not save {envVar}.", error: true);
            return;
        }

        box.Password = "";
        SetModelStatus(status, $"{envVar} saved. Applying it to the brain…", pending: true);

        // Live apply: hand the key to the running brain over its local
        // control channel. If it is not running (or is an older build without
        // the op), reconnect as before so the brain starts with the key.
        var state = App.Current.GetService<AppState>();
        var applied = false;
        if (state != null)
        {
            var reply = await BrainControl.CallAsync(state.BrainUrl, "set_key", new { env = envVar, value = key });
            applied = reply.Ok;
        }

        var testOk = test?.Ok ?? true;
        var testNote = test == null ? "" : test.Ok ? $" {test.Message}" : $" Real API test failed: {test.Message}";
        if (applied)
        {
            SetModelStatus(status, $"{envVar} saved.{testNote} The brain is using it now.", error: !testOk);
        }
        else
        {
            SetModelStatus(status, $"{envVar} saved.{testNote} Restarting the brain to use it…", error: !testOk);
            state?.ApplyKeyChange();
        }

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
            ["Azure — script-matched neural (cloud)"] = "azure",
            ["Windows — system voice"] = "windows",
        };
        var currentTts = (voiceState?.TtsEngine ?? "kokoro").ToLowerInvariant();
        var currentTtsLabel = ttsEngineLabels.FirstOrDefault(pair => pair.Value == currentTts).Key
            ?? "Kokoro — natural, on-device";
        var ttsEngineCombo = SettingsUi.Combo(ttsEngineLabels.Keys.ToArray());
        ttsEngineCombo.SelectedItem = currentTtsLabel;
        ttsEngineCombo.SelectionChanged += (_, _) =>
        {
            if (ttsEngineCombo.SelectedItem is string label && ttsEngineLabels.TryGetValue(label, out var spec))
            {
                if (App.Current.GetService<AppState>() is { } state) state.TtsEngine = spec;
            }
        };

        var azureKeyBox = new PasswordBox
        {
            PlaceholderText = "Azure Speech key (kept in Windows Credential Manager)",
            MinHeight = 38,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var azureRegionBox = UiKit.TextInput("e.g. centralindia", voiceState?.AzureRegion ?? "");
        var azureStatus = UiKit.Text(
            voiceState?.AzureConfigured == true
                ? "Azure Speech is configured. Hindi, Telugu, Bengali and other replies use a matching neural voice."
                : "Save an Azure Speech key and region to enable script-matched cloud replies.",
            UiTextStyle.Caption,
            wrap: true);
        var saveAzureButton = SettingsUi.SmallButton("Save Azure Speech settings", null, AppIconKind.Check);
        saveAzureButton.HorizontalAlignment = HorizontalAlignment.Left;
        saveAzureButton.Click += (_, _) =>
        {
            if (App.Current.GetService<AppState>() is not { } state) return;
            state.AzureRegion = azureRegionBox.Text;
            state.SaveAzureSpeechKey(azureKeyBox.Password);
            azureKeyBox.Password = "";
            azureStatus.Text = state.AzureConfigured
                ? "Azure Speech saved. Spoken replies now pick a voice by reply script."
                : "Enter both a key and a region to enable Azure Speech.";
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
            "Spoken replies, the test button and Live all use the same voice. Kokoro runs on this PC and needs no API key. Azure uses a local key and picks a neural voice from the reply's script so a Telugu reply is never read with a Hindi voice.",
            CreateToggleSetting("Speak replies aloud", "VoiceOn"),
            CreateToggleSetting("Conversation voice (short, plain spoken replies)", "VoiceProfile"),
            UiKit.Field("Speech engine", ttsEngineCombo),
            UiKit.Field("Voice", voiceCombo),
            CreateNumberSetting("Speech Rate", "VoiceRate", 0.25, 2.0, 0.05),
            UiKit.Field("Azure Speech key", azureKeyBox),
            UiKit.Field("Azure region", azureRegionBox),
            saveAzureButton,
            azureStatus,
            playTestButton);

        var modelsPanel = new StackPanel { Spacing = 8 };
        var modelsStatus = UiKit.Text("Checking installed models...", UiTextStyle.Caption, wrap: true);
        var modelsSection = SettingsUi.Card(
            "Speech Models (Local)",
            "Download models for offline speech-to-text. Models stay on this PC and need no API key.",
            modelsPanel,
            modelsStatus);

        Content = SettingsUi.Page(
            Loc.Get("settings.pageVoice"),
            Loc.Get("settings.pageVoiceSubtitle"),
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
            Loc.Get("settings.pageSafety"),
            Loc.Get("settings.pageSafetySubtitle"),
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
                "What VoxClick captures",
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
            Loc.Get("settings.pagePrivacy"),
            Loc.Get("settings.pagePrivacySubtitle"),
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

        var learnedList = new StackPanel { Spacing = 8 };
        var learnedStatus = UiKit.Text("Loading learned shortcuts...", UiTextStyle.Caption, wrap: true);
        sections.Add(SettingsUi.Card(
            "Learned Shortcuts",
            "Whole sentences VoxClick has run before. Matching sentences run instantly without asking the model.",
            learnedList,
            learnedStatus));

        Content = SettingsUi.Page(
            Loc.Get("settings.pageShortcuts"),
            Loc.Get("settings.pageShortcutsSubtitle"),
            sections.ToArray());

        Loaded += async (_, _) => await RefreshLearnedAsync(learnedList, learnedStatus);
    }

    private static async Task RefreshLearnedAsync(StackPanel list, TextBlock status)
    {
        list.Children.Clear();
        var result = await BrainCli.RunAsync("shortcuts", "list", "--json");
        if (result == null)
        {
            status.Text = "The brain's Python was not found; learned shortcuts cannot be loaded.";
            return;
        }
        if (result.ExitCode != 0)
        {
            status.Text = string.IsNullOrWhiteSpace(result.Stderr)
                ? "Could not load learned shortcuts."
                : result.Stderr.Trim();
            return;
        }

        var items = new List<(string Template, string Lines, int Uses)>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(result.Stdout);
            if (doc.RootElement.TryGetProperty("shortcuts", out var array)
                && array.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in array.EnumerateArray())
                {
                    if (item.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                    var template = item.TryGetProperty("template", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String
                        ? t.GetString() ?? ""
                        : "";
                    if (template.Length == 0) continue;
                    var uses = item.TryGetProperty("uses", out var u)
                        && u.ValueKind == System.Text.Json.JsonValueKind.Number
                        ? u.GetInt32()
                        : 0;
                    var lines = new List<string>();
                    if (item.TryGetProperty("lines", out var ls) && ls.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var line in ls.EnumerateArray())
                        {
                            if (line.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                lines.Add(line.GetString() ?? "");
                            }
                        }
                    }
                    items.Add((template, string.Join(" | ", lines), uses));
                }
            }
        }
        catch (Exception ex)
        {
            status.Text = "Could not read learned shortcuts: " + ex.Message;
            return;
        }

        if (items.Count == 0)
        {
            status.Text = "No shortcuts learned yet. Run a repeatable task like 'play arijit singh on youtube' and it will appear here.";
            return;
        }

        status.Text = "Delete a shortcut to make VoxClick ask the model for that sentence again.";
        foreach (var item in items)
        {
            var card = new Grid
            {
                ColumnSpacing = UiTokens.Space3,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            var info = new StackPanel { Spacing = 3 };
            info.Children.Add(UiKit.Text(item.Template, UiTextStyle.BodyStrong, wrap: true));
            if (!string.IsNullOrWhiteSpace(item.Lines))
            {
                info.Children.Add(UiKit.Text(item.Lines, UiTextStyle.Caption, wrap: true));
            }
            info.Children.Add(UiKit.Text($"{item.Uses} use{(item.Uses == 1 ? "" : "s")}", UiTextStyle.Caption));
            Grid.SetColumn(info, 0);

            var delete = SettingsUi.SmallButton(Loc.Get("common.delete"), null, AppIconKind.Trash);
            delete.VerticalAlignment = VerticalAlignment.Center;
            var template = item.Template;
            delete.Click += async (_, _) =>
            {
                delete.IsEnabled = false;
                await BrainCli.RunAsync("shortcuts", "delete", template);
                await RefreshLearnedAsync(list, status);
            };
            Grid.SetColumn(delete, 1);
            card.Children.Add(info);
            card.Children.Add(delete);
            list.Children.Add(new Border
            {
                Background = UiKit.Brush("AppSurfaceSunkenBrush"),
                BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
                Padding = new Thickness(12, 10, 12, 10),
                Child = card,
            });
        }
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

        var btn = SettingsUi.SmallButton(Loc.Get("common.change"));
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
        var brainBox = UiKit.TextInput(BrainLaunch.DefaultBrainUrl);
        brainBox.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.BrainUrl)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });

        var connectionSection = SettingsUi.Card(
            "Brain Connection",
            "WebSocket URL for the VoxClick brain server.",
            UiKit.Field("Brain URL", brainBox));

        var envText = UiKit.Text(
            "Set VOXCLICK_POINTER=dexter and VOXCLICK_DEXTER_URL=ws://host:port/ws",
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
            Loc.Get("settings.pageAdvanced"),
            Loc.Get("settings.pageAdvancedSubtitle"),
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
