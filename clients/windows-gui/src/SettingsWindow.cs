using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VoxClick.Windows.UI;

public interface ISettingsPageWithSave
{
    Task<bool> SavePendingAsync();
}

public sealed partial class SettingsWindow : Window
{
    private const int WindowWidthDip = 860;
    private const int WindowHeightDip = 620;

    private readonly AppState _state;
    private readonly Dictionary<string, NavEntry> _navEntries = new();
    private Grid? _dragRegion;
    private ContentControl _contentHost = null!;
    private Border _saveFooterBanner = null!;
    private TextBlock _saveFooterText = null!;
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
        // Save changes persists the current page's pending fields and keeps
        // this window open so the app never looks like it quit after saving.
        var cancelButton = UiKit.SecondaryButton(Loc.Get("settings.cancel"), () => Close());
        var saveButton = UiKit.PrimaryButton(Loc.Get("settings.save"), null);
        _saveFooterBanner = UiKit.StatusBanner(out _saveFooterText, Loc.Get("settings.autoSave"));
        _saveFooterBanner.Padding = new Thickness(8, 4, 8, 4);
        saveButton.Click += async (_, _) =>
        {
            if (_contentHost.Content is not ISettingsPageWithSave page)
            {
                UiKit.SetStatusBanner(_saveFooterBanner, _saveFooterText,
                    "Everything on this page is saved automatically.", UiStatusTone.Neutral);
                return;
            }
            saveButton.IsEnabled = false;
            try
            {
                UiKit.SetStatusBanner(_saveFooterBanner, _saveFooterText, "Saving…", UiStatusTone.Pending);
                var saved = await page.SavePendingAsync();
                UiKit.SetStatusBanner(_saveFooterBanner, _saveFooterText, saved
                    ? "Saved. VoxClick keeps running in the tray; close this window when you are done."
                    : "Not saved — check the message on the page.", saved ? UiStatusTone.Success : UiStatusTone.Error);
            }
            finally
            {
                saveButton.IsEnabled = true;
            }
        };
        var footerButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerButtons.Children.Add(cancelButton);
        footerButtons.Children.Add(saveButton);

        var note = _saveFooterBanner;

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
        UiKit.AddEscapeAccelerator(root, Close);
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
            ("Routines", "RoutinesSettings", AppIconKind.Play),
            ("Skills", "SkillsSettings", AppIconKind.Pointer),
            ("Connections", "ConnectionsSettings", AppIconKind.Globe),
            (Loc.Get("settings.navMemory"), "MemorySettings", AppIconKind.Search),
            (Loc.Get("settings.navHistory"), "HistorySettings", AppIconKind.History),
            (Loc.Get("settings.navActivity"), "ActivitySettings", AppIconKind.History),
            (Loc.Get("settings.navMemoryPrivacy"), "MemoryPrivacySettings", AppIconKind.Eye),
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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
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

    /// <summary>Switches the visible page (used by voice commands like "open privacy settings").</summary>
    public void NavigateTo(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || !_navEntries.ContainsKey(tag)) return;
        SelectTag(tag);
    }

    private void SelectTag(string tag)
    {
        if (!_navEntries.ContainsKey(tag))
        {
            tag = _navEntries.Keys.First();
        }

        _selectedTag = tag;
        UpdateNavStyles();
        if (_saveFooterBanner != null)
        {
            UiKit.SetStatusBanner(_saveFooterBanner, _saveFooterText,
                Loc.Get("settings.autoSave"), UiStatusTone.Neutral);
        }

        Page? page = tag switch
        {
            "ConnectionSettings" => new ConnectionSettingsPage(_state),
            "PermissionsSettings" => new PermissionsSettingsPage(_state),
            "PreferencesSettings" => new PreferencesSettingsPage(_state),
            "HistorySettings" => new HistorySettingsPage(_state),
            "ActivitySettings" => new ActivitySettingsPage(),
            "MemoryPrivacySettings" => new MemoryPrivacySettingsPage(_state),
            "QualitySettings" => new QualitySettingsPage(_state),
            "AppNotesSettings" => new AppNotesSettingsPage(),
            "PhoneSettings" => new PhoneSettingsPage(_state),
            "RemindersSettings" => new RemindersSettingsPage(),
            "RoutinesSettings" => new RoutinesSettingsPage(),
            "SkillsSettings" => new SkillsSettingsPage(),
            "ConnectionsSettings" => new ConnectionsSettingsPage(),
            "MemorySettings" => new MemorySettingsPage(),
            "PracticeSettings" => new PracticeSettingsPage(_state),
            "GeneralSettings" => new GeneralSettingsPage(_state),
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

    /// <summary>
    /// Collapsible "Advanced / Developer" card. Everyday controls stay visible at
    /// the top of each page; low-level engineering knobs live inside this panel
    /// and are revealed with a single click.
    /// </summary>
    public static Border ExpanderCard(string title, string? description, params UIElement[] children)
    {
        var content = new StackPanel { Spacing = 14 };
        foreach (var child in children)
        {
            if (child != null) content.Children.Add(child);
        }
        content.Visibility = Visibility.Collapsed;

        var chevron = AppIcons.Create(AppIconKind.ChevronDown, 14, UiKit.Brush("AppTextSecondaryBrush"));
        chevron.VerticalAlignment = VerticalAlignment.Center;

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(UiKit.Text(title, UiTextStyle.BodyStrong));
        if (!string.IsNullOrWhiteSpace(description))
        {
            header.Children.Add(UiKit.Text(description!, UiTextStyle.Caption, wrap: true));
        }

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(header, 0);
        Grid.SetColumn(chevron, 1);
        headerGrid.Children.Add(header);
        headerGrid.Children.Add(chevron);

        var toggle = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = headerGrid,
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderThickness = new Thickness(0),
            IsChecked = false,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, title);
        toggle.Checked += (_, _) => content.Visibility = Visibility.Visible;
        toggle.Unchecked += (_, _) => content.Visibility = Visibility.Collapsed;

        var stack = new StackPanel { Spacing = 14 };
        stack.Children.Add(toggle);
        stack.Children.Add(content);

        return UiKit.Card(stack, padding: 14, radius: UiTokens.RadiusLarge, raised: false, bordered: true);
    }

    internal static void AttachEscRevert(TextBox box, string initialValue)
    {
        var baseline = initialValue ?? string.Empty;
        box.GotFocus += (_, _) => baseline = box.Text ?? string.Empty;
        box.KeyDown += (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.Escape) return;
            box.Text = baseline;
            box.SelectionStart = baseline.Length;
            e.Handled = true;
        };
    }
}

// Settings Pages
public sealed partial class ConnectionSettingsPage : Page, ISettingsPageWithSave
{
    private readonly AppState _state;
    private Border _resultBanner = null!;
    private TextBlock _resultText = null!;
    private Func<Task<bool>>? _savePending;

    public ConnectionSettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
    }

    public Task<bool> SavePendingAsync() => _savePending != null ? _savePending() : Task.FromResult(true);

    private void SetConnectionResult(string message, UiStatusTone tone) =>
        UiKit.SetStatusBanner(_resultBanner, _resultText, message, tone);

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

        var savedBaseUrl = Setting("baseUrl", "BaseUrl");
        if (string.IsNullOrWhiteSpace(savedBaseUrl)) savedBaseUrl = BrainLaunch.BaseUrlForProvider(savedProvider);
        var baseUrlBox = UiKit.TextInput(
            "e.g. http://localhost:20128/v1 (9Router) — empty = provider default",
            savedBaseUrl);
        SettingsUi.AttachEscRevert(baseUrlBox, baseUrlBox.Text);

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

        _resultBanner = UiKit.StatusBanner(out _resultText,
            "Click Test API to send a real chat request with the selected provider and model.");
        _resultBanner.MaxWidth = 400;
        var testButton = SettingsUi.SmallButton("Test API",
            async () =>
            {
                await TestApiKeyAsync(keyBox.Password,
                    providerCombo.SelectedItem as string ?? savedProvider, CurrentModelText(), baseUrlBox.Text);
            },
            AppIconKind.Refresh, primary: true);
        var saveKeyButton = SettingsUi.SmallButton(Loc.Get("common.save"),
            async () =>
            {
                await SaveApiKeyAsync(keyBox, providerCombo.SelectedItem as string ?? savedProvider,
                    CurrentModelText(), baseUrlBox.Text, settings);
            },
            AppIconKind.Check);
        _savePending = () => SaveApiKeyAsync(keyBox, providerCombo.SelectedItem as string ?? savedProvider,
            CurrentModelText(), baseUrlBox.Text, settings);
        var testRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        testRow.Children.Add(testButton);
        testRow.Children.Add(_resultBanner);

        var providerSection = SettingsUi.Card(
            "Provider & model",
            "Choose your AI provider, model and credentials. Test API sends one tiny real chat request so you can see whether the model actually answers.",
            UiKit.Field("Provider", providerCombo),
            UiKit.Field("API key", keyBox, "Saved per provider in Windows Credential Manager. OpenCode Zen free models only work inside the OpenCode app; external clients need an OpenCode Go/paid key. Local servers (9Router, Ollama…) may not need one."),
            UiKit.Field("Model", modelCombo, "Type any model id, or discover vision models from your endpoint."),
            testRow,
            saveKeyButton,
            discoverButton,
            selectOpenCodeButton,
            discoverStatus);

        var advancedSection = SettingsUi.ExpanderCard(
            "Advanced / Developer",
            "Custom API endpoint (base URL) overrides for local routers such as 9Router, Ollama or LM Studio.",
            UiKit.Field("API endpoint (Base URL)", baseUrlBox, "API root URL, e.g. https://openrouter.ai/api/v1 or http://localhost:20128/v1 (9Router). Empty = provider default."));

        var endpointSection = SettingsUi.Card(
            "Language & speed",
            "Language and processing speed used by the brain.",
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
            advancedSection,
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
                baseUrlBox.Text);
        };
    }

    private bool _autoTested;
    private CancellationTokenSource? _connectionTestCts;
    private int _connectionTestSeq;
    private bool _connectionSaveBusy;

    private CancellationToken BeginConnectionTest(out int seq)
    {
        seq = ++_connectionTestSeq;
        _connectionTestCts?.Cancel();
        _connectionTestCts?.Dispose();
        _connectionTestCts = new CancellationTokenSource();
        return _connectionTestCts.Token;
    }

    private void CancelConnectionTest()
    {
        _connectionTestSeq++;
        _connectionTestCts?.Cancel();
        _connectionTestCts?.Dispose();
        _connectionTestCts = null;
    }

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

    private async Task TestApiKeyAsync(string apiKey, string provider, string model, string baseUrl)
    {
        var token = BeginConnectionTest(out var seq);
        try
        {
            var ep = ResolveFormEndpoint(apiKey, provider, model, baseUrl);
            if (!SupportsHttpApiTest(ep))
            {
                var skip = $"{ep.Label} does not use an HTTP chat API test (it runs locally or through its own app).";
                SetConnectionResult(skip, UiStatusTone.Neutral);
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
                SetConnectionResult(hint, UiStatusTone.Error);
                return;
            }
            if (string.IsNullOrWhiteSpace(ep.Model))
            {
                SetConnectionResult("No model selected. Type or discover a model id first.", UiStatusTone.Error);
                return;
            }

            SetConnectionResult($"Testing a real API request with {ep.Label} ({ep.Model})…", UiStatusTone.Pending);
            var result = await ModelClient.TestConnectionAsync(ep, token);
            if (seq != _connectionTestSeq) return;
            SetConnectionResult(result.Ok ? $"API OK: {result.Message}" : $"API test failed: {result.Message}",
                result.Ok ? UiStatusTone.Success : UiStatusTone.Error);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (seq != _connectionTestSeq) return;
            SetConnectionResult($"Could not test API: {ex.Message}", UiStatusTone.Error);
        }
    }

    private async Task<bool> SaveApiKeyAsync(PasswordBox keyBox, string provider, string model, string baseUrl, SettingsManager settings)
    {
        if (_connectionSaveBusy) return false;
        _connectionSaveBusy = true;
        CancelConnectionTest();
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
                    ? "Enter an OpenCode API key first. OpenCode Zen free models only work inside the OpenCode app; external clients need an OpenCode API key (opencode.ai)."
                    : $"Paste a {ep.Label} API key first.";
                SetConnectionResult(message, UiStatusTone.Error);
                return false;
            }

            var testable = SupportsHttpApiTest(ep);
            ModelClient.ConnectionTestResult? test = null;
            if (testable)
            {
                SetConnectionResult($"Testing API with {ep.Label} ({ep.Model}) before saving…", UiStatusTone.Pending);
                test = await ModelClient.TestConnectionAsync(ep, CancellationToken.None);
                if (test.AuthRejected)
                {
                    SetConnectionResult($"Not saved: {test.Message}", UiStatusTone.Error);
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(account) && !string.IsNullOrWhiteSpace(effectiveKey))
            {
                var existingKey = CredentialManager.Read(account);
                if (!string.Equals(existingKey, effectiveKey, StringComparison.Ordinal) &&
                    !CredentialManager.Write(account, effectiveKey))
                {
                    SetConnectionResult($"Windows did not save {account}.", UiStatusTone.Error);
                    return false;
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
            SetConnectionResult(finalMessage, finalOk ? UiStatusTone.Success : UiStatusTone.Error);
            return true;
        }
        catch (Exception ex)
        {
            SetConnectionResult($"Could not save key: {ex.Message}", UiStatusTone.Error);
            return false;
        }
        finally
        {
            _connectionSaveBusy = false;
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
        SettingsUi.AttachEscRevert(hubUrl, hubUrl.Text);

        // The phone pair URL was generated at pairing time; just show it.
        var pairUrl = UiKit.TextInput(
            "Displays the URL the Android app should open; read-only",
            "");
        SettingsUi.AttachEscRevert(pairUrl, pairUrl.Text);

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

        var phoneAdvanced = SettingsUi.ExpanderCard(
            "Advanced / Developer",
            "Brain WebSocket and pairing endpoints. Change these only if you run the brain on another host or port.",
            SettingsUi.Row("Brain WebSocket URL", "", hubUrl, AppIconKind.Globe),
            SettingsUi.Row("Pair URL", "", pairUrl, AppIconKind.Globe));

        var phoneSection = SettingsUi.Page(
            Loc.Get("settings.pagePhone"),
            Loc.Get("settings.pagePhoneSubtitle"),
            SettingsUi.Row("Confirm sensitive actions", null, sensitiveSwitch, AppIconKind.Check),
            phoneAdvanced,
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
    private Border _micGuardBanner = null!;
    private TextBlock _micGuardText = null!;
    private int _lastWorkingMicIndex;
    private int _micProbeSeq;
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
                _deviceCombo.IsEnabled = false;
                _lastWorkingMicIndex = 0;
                _updatingMicControls = false;
                _micGuardBanner.Visibility = Visibility.Collapsed;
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
            _ = SwitchMicWithGuardAsync(_deviceCombo.SelectedIndex);
        };
        panel.Children.Add(UiKit.Field("Microphone", _deviceCombo));

        _micGuardBanner = UiKit.StatusBanner(out _micGuardText);
        _micGuardBanner.Visibility = Visibility.Collapsed;
        panel.Children.Add(_micGuardBanner);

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
            _lastWorkingMicIndex = selected;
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

    private async Task SwitchMicWithGuardAsync(int targetIndex)
    {
        var previousIndex = _lastWorkingMicIndex;
        if (previousIndex < 0 || previousIndex > _devices.Count) previousIndex = 0;
        var previousPref = previousIndex == 0 ? "" : _devices[previousIndex - 1].Id;
        var previousName = previousIndex == 0 ? "Automatic (Windows default)" : _devices[previousIndex - 1].Name;

        if (targetIndex < 0 || targetIndex > _devices.Count) return;
        var targetPref = targetIndex == 0 ? "" : _devices[targetIndex - 1].Id;
        var targetName = targetIndex == 0 ? "Automatic (Windows default)" : _devices[targetIndex - 1].Name;

        _updatingMicControls = true;
        _autoMicToggle.IsOn = targetIndex == 0;
        _deviceCombo.IsEnabled = targetIndex != 0;
        _updatingMicControls = false;

        _micGuardBanner.Visibility = Visibility.Visible;
        UiKit.SetStatusBanner(_micGuardBanner, _micGuardText, $"Testing {targetName}...", UiStatusTone.Pending);

        var seq = Interlocked.Increment(ref _micProbeSeq);
        StreamingMicCapture.WritePreference(targetPref);

        var opened = false;
        double peak = 0;
        try
        {
            using var mic = new StreamingMicCapture();
            opened = await mic.StartAsync(targetPref);
            if (opened)
            {
                await Task.Delay(350);
                peak = mic.PeakLevel;
                mic.Stop();
            }
        }
        catch
        {
            opened = false;
        }

        if (seq != _micProbeSeq) return;

        if (!opened || peak <= 0)
        {
            StreamingMicCapture.WritePreference(previousPref);
            _updatingMicControls = true;
            _deviceCombo.SelectedIndex = previousIndex;
            _autoMicToggle.IsOn = previousIndex == 0;
            _deviceCombo.IsEnabled = previousIndex != 0;
            _updatingMicControls = false;

            var reason = !opened ? "could not open" : "produced zero signal";
            _micGuardBanner.Visibility = Visibility.Visible;
            UiKit.SetStatusBanner(_micGuardBanner, _micGuardText,
                $"'{targetName}' {reason}. Reverted to {previousName}.",
                UiStatusTone.Error);
            return;
        }

        _lastWorkingMicIndex = targetIndex;
        _micGuardBanner.Visibility = Visibility.Visible;
        UiKit.SetStatusBanner(_micGuardBanner, _micGuardText,
            targetIndex == 0
                ? "Using Automatic (Windows default) microphone."
                : $"Switched microphone to {targetName}.",
            UiStatusTone.Success);
        _micStatus.Text = targetIndex == 0
            ? "Following Windows default input device."
            : $"Pinned to {targetName}. It will be used on the next voice session.";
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
        SettingsUi.AttachEscRevert(wakeBox, wakeBox.Text);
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
        SettingsUi.AttachEscRevert(instructionsBox, instructionsBox.Text);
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

        var notchState = NotchTaskStore.Load();
        var preview = new SettingsPreviewCard(
            "Live preview — notch theme, shape, material, opacity and mascot outfit update instantly.");
        preview.SetTheme(notchState.NotchTheme);
        preview.SetShape(notchState.NotchShape);
        preview.SetMaterial(notchState.NotchMaterial);
        preview.SetOpacityPercent(notchState.OpacityPercent);
        preview.SetOutfit(notchState.Outfit);
        preview.SetVoiceStyle(preferencesState?.VoiceStyle ?? "");
        preview.SetBlackout(preferencesState?.Blackout ?? false);

        var notchShapeOptions = new[] { "Notch", "Island" };
        var notchShapeCombo = SettingsUi.Combo(notchShapeOptions);
        notchShapeCombo.SelectedItem = notchShapeOptions.Contains(notchState.NotchShape) ? notchState.NotchShape : notchShapeOptions[0];
        notchShapeCombo.SelectionChanged += (_, _) =>
        {
            if (notchShapeCombo.SelectedItem is string shape)
            {
                var latest = NotchTaskStore.Load();
                latest.NotchShape = shape;
                NotchTaskStore.Save(latest);
                VectorNotchWindow.SetLook(latest.NotchShape, latest.NotchMaterial);
                preview.SetShape(latest.NotchShape);
            }
        };

        var notchMaterialOptions = new[] { "Solid", "Glass" };
        var notchMaterialCombo = SettingsUi.Combo(notchMaterialOptions);
        notchMaterialCombo.SelectedItem = notchMaterialOptions.Contains(notchState.NotchMaterial) ? notchState.NotchMaterial : notchMaterialOptions[0];
        notchMaterialCombo.SelectionChanged += (_, _) =>
        {
            if (notchMaterialCombo.SelectedItem is string material)
            {
                var latest = NotchTaskStore.Load();
                latest.NotchMaterial = material;
                NotchTaskStore.Save(latest);
                VectorNotchWindow.SetLook(latest.NotchShape, latest.NotchMaterial);
                preview.SetMaterial(latest.NotchMaterial);
            }
        };

        var notchThemeOptions = new[] { "Terminal", "Nixi" };
        var notchThemeCombo = SettingsUi.Combo(notchThemeOptions);
        notchThemeCombo.SelectedItem = notchThemeOptions.Contains(notchState.NotchTheme) ? notchState.NotchTheme : notchThemeOptions[0];
        notchThemeCombo.SelectionChanged += (_, _) =>
        {
            if (notchThemeCombo.SelectedItem is string theme)
            {
                var latest = NotchTaskStore.Load();
                latest.NotchTheme = theme;
                NotchTaskStore.Save(latest);
                VectorNotchWindow.SetTheme(theme);
                preview.SetTheme(theme);
            }
        };

        var outfitOptions = new[] { "None", "Headphones", "Shades", "Glasses", "Bow" };
        var outfitCombo = SettingsUi.Combo(outfitOptions);
        outfitCombo.SelectedItem = outfitOptions.Contains(notchState.Outfit) ? notchState.Outfit : outfitOptions[0];
        outfitCombo.SelectionChanged += (_, _) =>
        {
            if (outfitCombo.SelectedItem is string outfit)
            {
                var latest = NotchTaskStore.Load();
                latest.Outfit = outfit;
                NotchTaskStore.Save(latest);
                VectorNotchWindow.SetOutfit(outfit);
                preview.SetOutfit(outfit);
            }
        };

        var opacitySlider = new Slider
        {
            Minimum = 30,
            Maximum = 100,
            StepFrequency = 1,
            Width = 220,
            Value = notchState.OpacityPercent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        opacitySlider.ValueChanged += (_, e) =>
        {
            var percent = Math.Clamp((int)Math.Round(e.NewValue), 30, 100);
            var latest = NotchTaskStore.Load();
            latest.OpacityPercent = percent;
            NotchTaskStore.Save(latest);
            VectorNotchWindow.SetOpacityPercent(percent);
            preview.SetOpacityPercent(percent);
        };

        var snapNotchButton = SettingsUi.SmallButton(
            "Snap Notch to Top",
            () => VectorNotchWindow.SnapHome(),
            AppIconKind.ChevronUp);

        var notchSection = SettingsUi.Card(
            "Notch",
            "Theme, shape, material, mascot outfit, opacity and screen placement for the desktop notch.",
            UiKit.Field(
                "Notch theme",
                notchThemeCombo,
                "Terminal is the matte monochrome HUD; Nixi is the blue-accented iOS look with two white eyes."),
            UiKit.Field(
                "Notch shape",
                notchShapeCombo,
                "Notch docks at the top edge with MacBook-style shoulders; Island floats as a rounded capsule."),
            UiKit.Field(
                "Notch material",
                notchMaterialCombo,
                "Solid uses pure OLED black; Glass uses a frosted translucent finish."),
            UiKit.Field(
                "Mascot outfit",
                outfitCombo,
                "Cosmetic outfit drawn on the notch mascot. Shades also changes the eyes."),
            UiKit.Field("Notch opacity (%)", opacitySlider, "30% is very transparent; 100% is fully opaque."),
            SettingsUi.Divider(),
            SettingsUi.Row(
                "Snap to top-center",
                "Return a detached desktop pill to its top-center home position.",
                snapNotchButton,
                AppIconKind.Monitor));

        Content = SettingsUi.Page(
            Loc.Get("settings.pagePreferences"),
            Loc.Get("settings.pagePreferencesSubtitle"),
            preview.Root,
            startupSection,
            voiceSection,
            plansSection,
            interactionSection,
            assistantSection,
            notchSection);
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
        SettingsUi.AttachEscRevert(sampleBox, sampleBox.Text);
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

public sealed partial class MemoryPrivacySettingsPage : Page
{
    private readonly AppState _state;
    private readonly StackPanel _destinationsPanel = new() { Spacing = 6 };
    private readonly StackPanel _factsList = new() { Spacing = 8 };
    private readonly StackPanel _notesList = new() { Spacing = 8 };
    private readonly StackPanel _pathsList = new() { Spacing = 6 };
    private readonly TextBlock _statusText = UiKit.Text("", UiTextStyle.Caption, wrap: true);
    private readonly TextBox _factSearchBox = UiKit.TextInput("Filter remembered facts...");
    private readonly List<(string Id, string Text, string Source)> _facts = new();
    private PrivacyBlackoutDashboard _dashboard = null!;
    private string _dataDir = "";

    public MemoryPrivacySettingsPage(AppState state)
    {
        _state = state;
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void InitializeComponent()
    {
        SettingsUi.AttachEscRevert(_factSearchBox, _factSearchBox.Text);
        _factSearchBox.TextChanged += (_, _) => RenderFacts();

        _dashboard = new PrivacyBlackoutDashboard(
            _state,
            () => XamlRoot,
            refreshSiblings: RefreshAsync,
            autoLoadReport: false);

        var destinationsCard = SettingsUi.Card(
            Loc.Get("privacy.whatLeaves"),
            null,
            _destinationsPanel);

        var factsCard = SettingsUi.Card(
            Loc.Get("privacy.rememberedFacts"),
            null,
            _factSearchBox,
            _factsList);

        var clearAllNotesBtn = SettingsUi.SmallButton("Clear all notes", async () =>
        {
            if (!await UiKit.ShowConfirm("Clear all per-app notes?", XamlRoot)) return;
            var res = await BrainCli.RunAsync("notes", "clear");
            if (res == null || res.ExitCode != 0)
            {
                _statusText.Text = res?.Stderr ?? "Failed to clear notes.";
                return;
            }
            await RefreshAsync();
        }, AppIconKind.Stop);

        var notesCard = SettingsUi.Card(
            Loc.Get("privacy.perAppNotes"),
            null,
            clearAllNotesBtn,
            _notesList);

        var dataActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        dataActions.Children.Add(SettingsUi.SmallButton(Loc.Get("privacy.openFolder"), () =>
        {
            if (!string.IsNullOrWhiteSpace(_dataDir) && System.IO.Directory.Exists(_dataDir))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", _dataDir) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    _statusText.Text = ex.Message;
                }
            }
            else
            {
                _statusText.Text = "Data folder does not exist yet.";
            }
        }, AppIconKind.Folder));
        dataActions.Children.Add(SettingsUi.SmallButton(Loc.Get("privacy.clearUsage"), async () =>
        {
            if (!await UiKit.ShowConfirm("Clear all recorded token usage?", XamlRoot)) return;
            var res = await BrainCli.RunAsync("usage", "--clear", "--json");
            if (res == null || res.ExitCode != 0)
            {
                _statusText.Text = res?.Stderr ?? "Failed to clear usage.";
                return;
            }
            await RefreshAsync();
        }, AppIconKind.Stop));
        dataActions.Children.Add(SettingsUi.SmallButton(Loc.Get("privacy.clearActivity"), async () =>
        {
            if (!await UiKit.ShowConfirm("Clear all activity records?", XamlRoot)) return;
            var res = await BrainCli.RunAsync("activity", "clear", "--json");
            if (res == null || res.ExitCode != 0)
            {
                _statusText.Text = res?.Stderr ?? "Failed to clear activity.";
                return;
            }
            await RefreshAsync();
        }, AppIconKind.Stop));

        var localDataCard = SettingsUi.Card(
            Loc.Get("privacy.localData"),
            null,
            dataActions,
            _pathsList);

        Content = SettingsUi.Page(
            Loc.Get("settings.pageMemoryPrivacy"),
            Loc.Get("settings.pageMemoryPrivacySubtitle"),
            _dashboard.Root,
            _statusText,
            destinationsCard,
            factsCard,
            notesCard,
            localDataCard);
    }

    private async Task RefreshAsync()
    {
        _statusText.Text = "";
        _dashboard?.SyncFromState();
        _destinationsPanel.Children.Clear();
        _facts.Clear();
        _factsList.Children.Clear();
        _notesList.Children.Clear();
        _pathsList.Children.Clear();

        var res = await BrainCli.RunAsync("privacy", "report", "--json");
        if (res == null || res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.Stdout))
        {
            _statusText.Text = res?.Stderr ?? "Could not load Memory & Privacy report.";
            return;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(res.Stdout);
            var root = doc.RootElement;
            _dashboard?.ApplyReport(root);

            if (root.TryGetProperty("destinations", out var dest))
            {
                var primary = dest.TryGetProperty("provider", out var p) ? p.GetString() ?? "" : "";
                var decider = dest.TryGetProperty("decider", out var d) ? d.GetString() ?? "" : "";
                var offline = dest.TryGetProperty("offline_provider", out var op) ? op.GetString() ?? "" : "";
                var lite = dest.TryGetProperty("lite_mode", out var lm) && lm.GetBoolean();
                var appNotesFlag = dest.TryGetProperty("app_notes", out var anf) && anf.GetBoolean();
                var fallbacks = new List<string>();
                if (dest.TryGetProperty("fallback_providers", out var fbs) && fbs.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var fb in fbs.EnumerateArray())
                    {
                        var s = fb.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) fallbacks.Add(s);
                    }
                }
                _destinationsPanel.Children.Add(UiKit.Text($"Primary provider: {primary}", UiTextStyle.Body, wrap: true));
                _destinationsPanel.Children.Add(UiKit.Text($"Decider: {(string.IsNullOrWhiteSpace(decider) ? "same as primary" : decider)}", UiTextStyle.Body, wrap: true));
                _destinationsPanel.Children.Add(UiKit.Text($"Fallback chain: {(fallbacks.Count == 0 ? "none" : string.Join(", ", fallbacks))}", UiTextStyle.Body, wrap: true));
                _destinationsPanel.Children.Add(UiKit.Text($"Offline fallback: {(string.IsNullOrWhiteSpace(offline) ? "none" : offline)}", UiTextStyle.Body, wrap: true));
                _destinationsPanel.Children.Add(UiKit.Text($"Lite mode: {(lite ? "ON (no screen/app control)" : "OFF")} · Private mode: {(_state.CaptureMode == "app" ? $"ON ({_state.PrivateApp})" : "OFF")} · App notes: {(appNotesFlag ? "ON" : "OFF")}", UiTextStyle.Caption, wrap: true));
            }

            if (root.TryGetProperty("memory", out var mem) && mem.TryGetProperty("facts", out var factsEl))
            {
                foreach (var f in factsEl.EnumerateArray())
                {
                    var id = f.TryGetProperty("id", out var idEl)
                        ? (idEl.ValueKind == System.Text.Json.JsonValueKind.String ? idEl.GetString() ?? "" : idEl.ToString())
                        : "";
                    var text = f.TryGetProperty("text", out var tEl) ? tEl.GetString() ?? "" : "";
                    var src = f.TryGetProperty("source", out var sEl) ? sEl.GetString() ?? "" : "";
                    _facts.Add((id, text, src));
                }
            }
            RenderFacts();

            if (root.TryGetProperty("app_notes", out var notesEl) && notesEl.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                bool anyNotes = false;
                foreach (var prop in notesEl.EnumerateObject())
                {
                    anyNotes = true;
                    var appName = prop.Name;
                    var lines = new List<string>();
                    foreach (var ln in prop.Value.EnumerateArray())
                    {
                        var s = ln.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) lines.Add(s);
                    }
                    var removeBtn = SettingsUi.SmallButton("Delete", async () =>
                    {
                        if (!await UiKit.ShowConfirm($"Delete notes for {appName}?", XamlRoot)) return;
                        var r = await BrainCli.RunAsync("notes", "remove", appName);
                        if (r == null || r.ExitCode != 0)
                        {
                            _statusText.Text = r?.Stderr ?? $"Failed to remove notes for {appName}.";
                            return;
                        }
                        await RefreshAsync();
                    }, AppIconKind.Stop);
                    _notesList.Children.Add(SettingsUi.Row(appName, string.Join(" | ", lines), removeBtn, AppIconKind.Folder));
                }
                if (!anyNotes)
                {
                    _notesList.Children.Add(UiKit.Text("No per-app notes stored.", UiTextStyle.Caption));
                }
            }

            if (root.TryGetProperty("local_paths", out var pathsEl))
            {
                foreach (var p in pathsEl.EnumerateArray())
                {
                    var name = p.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var path = p.TryGetProperty("path", out var pEl) ? pEl.GetString() ?? "" : "";
                    var exists = p.TryGetProperty("exists", out var eEl) && eEl.GetBoolean();
                    var bytes = p.TryGetProperty("bytes", out var bEl) ? bEl.GetInt64() : 0;
                    if (name == "data_dir") _dataDir = path;
                    var sizeText = exists ? (name == "data_dir" ? "directory" : $"{bytes} bytes") : "not created";
                    _pathsList.Children.Add(UiKit.Text($"{name}: {path} ({sizeText})", UiTextStyle.Caption, wrap: true));
                }
            }
        }
        catch (Exception ex)
        {
            _statusText.Text = ex.Message;
        }
    }

    private void RenderFacts()
    {
        _factsList.Children.Clear();
        var query = (_factSearchBox.Text ?? "").Trim();
        var shown = 0;
        foreach (var (id, text, src) in _facts)
        {
            if (!string.IsNullOrEmpty(query) && !text.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            shown++;
            var editBox = UiKit.TextInput("Fact text");
            editBox.Text = text;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            actions.Children.Add(SettingsUi.SmallButton("Save", async () =>
            {
                var updated = (editBox.Text ?? "").Trim();
                if (string.IsNullOrEmpty(updated)) return;
                var r = await BrainCli.RunAsync("memory", "edit", id, updated, "--json");
                if (r == null || r.ExitCode != 0)
                {
                    _statusText.Text = r?.Stderr ?? "Failed to update fact.";
                    return;
                }
                await RefreshAsync();
            }, AppIconKind.Check));
            actions.Children.Add(SettingsUi.SmallButton("Delete", async () =>
            {
                if (!await UiKit.ShowConfirm("Delete this remembered fact?", XamlRoot)) return;
                var r = await BrainCli.RunAsync("memory", "delete", id, "--json");
                if (r == null || r.ExitCode != 0)
                {
                    _statusText.Text = r?.Stderr ?? "Failed to delete fact.";
                    return;
                }
                await RefreshAsync();
            }, AppIconKind.Stop));
            var body = new StackPanel { Spacing = 4, Children = { editBox, UiKit.Text($"Source: {src}", UiTextStyle.Caption) } };
            _factsList.Children.Add(SettingsUi.Card($"Fact #{id}", null, body, actions));
        }
        if (shown == 0)
        {
            _factsList.Children.Add(UiKit.Text("No remembered facts.", UiTextStyle.Caption));
        }
    }
}

public sealed partial class ActivitySettingsPage : Page
{
    private readonly StackPanel _activityList = new() { Spacing = 8 };
    private readonly StackPanel _approvalsList = new() { Spacing = 8 };
    private readonly TextBlock _statusText = UiKit.Text("", UiTextStyle.Caption, wrap: true);
    private string _filter = "all";

    public ActivitySettingsPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void InitializeComponent()
    {
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        filters.Children.Add(SettingsUi.SmallButton(Loc.Get("activity.filterAll"), () => { _filter = "all"; _ = RefreshAsync(); }));
        filters.Children.Add(SettingsUi.SmallButton(Loc.Get("activity.filterFailed"), () => { _filter = "failed"; _ = RefreshAsync(); }));
        filters.Children.Add(SettingsUi.SmallButton(Loc.Get("activity.filterRoutines"), () => { _filter = "routine"; _ = RefreshAsync(); }));
        filters.Children.Add(SettingsUi.SmallButton(Loc.Get("activity.filterApprovals"), () => { _filter = "approval"; _ = RefreshAsync(); }));
        filters.Children.Add(SettingsUi.SmallButton(Loc.Get("activity.clear"), async () =>
        {
            await BrainCli.RunAsync("activity", "clear", "--json");
            await RefreshAsync();
        }, AppIconKind.Stop));

        var activityCard = SettingsUi.Card(
            Loc.Get("settings.pageActivity"),
            Loc.Get("settings.pageActivitySubtitle"),
            filters,
            _statusText,
            _activityList);

        var approvalsCard = SettingsUi.Card(
            Loc.Get("activity.alwaysAllowed"),
            null,
            _approvalsList);

        Content = SettingsUi.Page(
            Loc.Get("settings.pageActivity"),
            Loc.Get("settings.pageActivitySubtitle"),
            activityCard,
            approvalsCard);
    }

    private async Task RefreshAsync()
    {
        _activityList.Children.Clear();
        _approvalsList.Children.Clear();
        _statusText.Text = "";

        var actArgs = new List<string> { "activity", "list", "--limit", "50", "--json" };
        if (_filter == "failed") actArgs.Add("--failed");
        else if (_filter is "routine" or "approval") { actArgs.Add("--kind"); actArgs.Add(_filter); }

        var actRes = await BrainCli.RunAsync(actArgs.ToArray());
        if (actRes == null || string.IsNullOrWhiteSpace(actRes.Stdout))
        {
            _activityList.Children.Add(UiKit.Text(Loc.Get("activity.empty"), UiTextStyle.Caption));
        }
        else
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(actRes.Stdout);
                if (doc.RootElement.GetArrayLength() == 0)
                {
                    _activityList.Children.Add(UiKit.Text(Loc.Get("activity.empty"), UiTextStyle.Caption));
                }
                else
                {
                    foreach (var row in doc.RootElement.EnumerateArray())
                    {
                        var kind = row.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
                        var status = row.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
                        var summary = row.TryGetProperty("summary", out var sm) ? sm.GetString() ?? "" : "";
                        var error = row.TryGetProperty("error", out var er) ? er.GetString() ?? "" : "";
                        var hasRoutineId = row.TryGetProperty("routine_id", out var ridEl) && ridEl.ValueKind == System.Text.Json.JsonValueKind.Number;
                        var routineId = hasRoutineId ? ridEl.GetInt32() : 0;

                        var stack = new StackPanel
                        {
                            Spacing = 4,
                            Children =
                            {
                                UiKit.Text($"[{kind}] {status} — {summary}", UiTextStyle.BodyStrong, wrap: true),
                            }
                        };
                        if (!string.IsNullOrWhiteSpace(error))
                        {
                            stack.Children.Add(UiKit.Text(error, UiTextStyle.Caption, wrap: true));
                        }
                        if (kind == "routine" && hasRoutineId)
                        {
                            var idCopy = routineId;
                            stack.Children.Add(SettingsUi.SmallButton(Loc.Get("activity.runAgain"), async () =>
                            {
                                _statusText.Text = $"Running routine {idCopy}...";
                                var runRes = await BrainCli.RunAsync("routines", "run", idCopy.ToString(), "--json");
                                await RefreshAsync();
                                if (runRes == null || runRes.ExitCode != 0)
                                {
                                    _statusText.Text = !string.IsNullOrWhiteSpace(runRes?.Stderr)
                                        ? runRes.Stderr
                                        : $"Failed to run routine {idCopy}.";
                                }
                            }, AppIconKind.Play));
                        }
                        _activityList.Children.Add(new Border
                        {
                            Padding = new Thickness(10),
                            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
                            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                            BorderThickness = new Thickness(1),
                            Child = stack,
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _statusText.Text = ex.Message;
            }
        }

        var appRes = await BrainCli.RunAsync("approvals", "list", "--json");
        if (appRes == null || string.IsNullOrWhiteSpace(appRes.Stdout))
        {
            _approvalsList.Children.Add(UiKit.Text(Loc.Get("activity.emptyApprovals"), UiTextStyle.Caption));
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(appRes.Stdout);
            if (doc.RootElement.GetArrayLength() == 0)
            {
                _approvalsList.Children.Add(UiKit.Text(Loc.Get("activity.emptyApprovals"), UiTextStyle.Caption));
                return;
            }
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                var id = row.GetProperty("id").GetString() ?? "";
                var key = row.GetProperty("key").GetString() ?? "";
                var label = row.TryGetProperty("label", out var lb) ? lb.GetString() ?? key : key;
                var revokeBtn = SettingsUi.SmallButton(Loc.Get("activity.revoke"), async () =>
                {
                    await BrainCli.RunAsync("approvals", "revoke", id, "--json");
                    await RefreshAsync();
                }, AppIconKind.Stop);
                _approvalsList.Children.Add(SettingsUi.Row(label, key, revokeBtn, AppIconKind.Shield));
            }
        }
        catch (Exception ex)
        {
            _approvalsList.Children.Add(UiKit.Text(ex.Message, UiTextStyle.Caption, wrap: true));
        }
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
        SettingsUi.AttachEscRevert(searchBox, searchBox.Text);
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
        SettingsUi.AttachEscRevert(notesBox, notesBox.Text);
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

public sealed partial class RoutinesSettingsPage : Page
{
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly TextBox _titleBox = UiKit.TextInput("Title (e.g. Morning weather)");
    private readonly TextBox _instructionBox = UiKit.TextInput("Instruction (e.g. check weather in Delhi)");
    private readonly TextBox _whenBox = UiKit.TextInput("Schedule (e.g. daily at 08:30, weekdays at 09:00)");
    private readonly TextBlock _statusText = UiKit.Text("", UiTextStyle.Caption, wrap: true);

    private sealed record RoutineItem(
        int Id, string Text, string Instruction, string Repeat, double DueAt,
        string NextRun, string LastRun, string LastResult, string LastRunId, bool Paused, bool Done);

    private int? _editingId;
    private readonly Button _addButton;

    public RoutinesSettingsPage()
    {
        _addButton = SettingsUi.SmallButton("Add Routine", null, AppIconKind.Plus, primary: true);
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void InitializeComponent()
    {
        _addButton.Click += async (_, _) =>
        {
            var title = _titleBox.Text?.Trim() ?? "";
            var instruction = _instructionBox.Text?.Trim() ?? "";
            var when = _whenBox.Text?.Trim() ?? "";
            if (title.Length == 0 || instruction.Length == 0 || when.Length == 0)
            {
                _statusText.Text = "Title, instruction, and schedule are required.";
                return;
            }
            _addButton.IsEnabled = false;
            var res = _editingId is int editId
                ? await BrainCli.RunAsync("routines", "edit", editId.ToString(), "--title", title, "--instruction", instruction, "--when", when, "--json")
                : await BrainCli.RunAsync("routines", "add", title, instruction, when, "--json");
            if (res == null || res.ExitCode != 0)
            {
                _statusText.Text = string.IsNullOrWhiteSpace(res?.Stderr) ? "Could not save routine." : res!.Stderr.Trim();
            }
            else
            {
                _statusText.Text = _editingId != null ? "Routine updated." : "Routine added.";
                _editingId = null;
                _addButton.Content = "Add Routine";
                _titleBox.Text = "";
                _instructionBox.Text = "";
                _whenBox.Text = "";
                await RefreshAsync();
            }
            _addButton.IsEnabled = true;
        };

        var addCard = SettingsUi.Card(
            "New Routine",
            "Scheduled agent jobs run their instruction through the normal router and safety gate. Sensitive actions still ask for confirmation.",
            UiKit.Field("Title", _titleBox),
            UiKit.Field("Instruction", _instructionBox),
            UiKit.Field("Schedule", _whenBox),
            _addButton,
            _statusText);

        var listCard = SettingsUi.Card(
            "Routines",
            "Active and paused scheduled agent jobs.",
            _list);

        Content = SettingsUi.Page(
            "Routines",
            "Scheduled agent jobs with claim-before-run and full safety-gate enforcement.",
            addCard,
            listCard);
    }

    private async Task RefreshAsync()
    {
        _list.Children.Clear();
        var result = await BrainCli.RunAsync("routines", "list", "--json");
        if (result == null || string.IsNullOrWhiteSpace(result.Stdout))
        {
            _list.Children.Add(UiKit.Text("No routines yet.", UiTextStyle.Caption));
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(result.Stdout);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            {
                _list.Children.Add(UiKit.Text("No routines yet.", UiTextStyle.Caption));
                return;
            }
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var id = el.GetProperty("id").GetInt32();
                var text = el.GetProperty("text").GetString() ?? "";
                var instruction = el.TryGetProperty("instruction", out var inst) ? inst.GetString() ?? "" : "";
                var nextRun = el.TryGetProperty("next_run", out var nr) ? nr.GetString() ?? "" : "";
                var lastRun = el.TryGetProperty("last_run", out var lr) ? lr.GetString() ?? "never" : "never";
                var lastResult = el.TryGetProperty("last_result", out var lres) ? lres.GetString() ?? "" : "";
                var lastRunId = el.TryGetProperty("last_run_id", out var lrid) ? lrid.GetString() ?? "" : "";
                var paused = el.TryGetProperty("paused", out var p) && p.GetBoolean();
                var done = el.TryGetProperty("done", out var d) && d.GetBoolean();
                var stateLabel = paused ? "Paused" : (done ? "Done" : "Active");

                var titleBlock = UiKit.Text($"{text} [{stateLabel}]", UiTextStyle.BodyStrong, wrap: true);
                var instBlock = UiKit.Text(instruction, UiTextStyle.Caption, wrap: true);
                var runInfo = $"Next: {nextRun}  |  Last: {lastRun}";
                if (!string.IsNullOrWhiteSpace(lastResult)) runInfo += $" ({lastResult})";
                if (!string.IsNullOrWhiteSpace(lastRunId)) runInfo += $" [{lastRunId}]";
                var metaBlock = UiKit.Text(runInfo, UiTextStyle.Caption, wrap: true);

                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                buttons.Children.Add(SettingsUi.SmallButton("Run now", async () =>
                {
                    _statusText.Text = $"Running routine {id}...";
                    await BrainCli.RunAsync("routines", "run", id.ToString(), "--json");
                    _statusText.Text = $"Routine {id} finished.";
                    await RefreshAsync();
                }, AppIconKind.Play));
                buttons.Children.Add(SettingsUi.SmallButton(paused ? "Resume" : "Pause", async () =>
                {
                    await BrainCli.RunAsync("routines", paused ? "resume" : "pause", id.ToString(), "--json");
                    await RefreshAsync();
                }, AppIconKind.Stop));
                buttons.Children.Add(SettingsUi.SmallButton("Edit", () =>
                {
                    _editingId = id;
                    _titleBox.Text = text;
                    _instructionBox.Text = instruction;
                    _whenBox.Text = nextRun;
                    _addButton.Content = "Save Routine";
                    _statusText.Text = $"Editing routine {id}.";
                }, AppIconKind.Sliders));
                buttons.Children.Add(SettingsUi.SmallButton("Delete", async () =>
                {
                    await BrainCli.RunAsync("routines", "delete", id.ToString(), "--json");
                    await RefreshAsync();
                }, AppIconKind.Stop));

                var row = new StackPanel { Spacing = 4, Children = { titleBlock, instBlock, metaBlock, buttons } };
                _list.Children.Add(new Border
                {
                    Padding = new Thickness(10),
                    CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
                    BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                    BorderThickness = new Thickness(1),
                    Child = row,
                });
            }
        }
        catch (Exception ex)
        {
            _list.Children.Add(UiKit.Text($"Could not load routines: {ex.Message}", UiTextStyle.Caption, wrap: true));
        }
    }
}

public sealed partial class SkillsSettingsPage : Page
{
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly TextBox _urlBox = UiKit.TextInput("https://raw.githubusercontent.com/.../SKILL.md");
    private readonly TextBlock _previewText = UiKit.Text("", UiTextStyle.Caption, wrap: true);
    private readonly Button _confirmInstallButton;
    private string _pendingInstallUrl = "";

    public SkillsSettingsPage()
    {
        _confirmInstallButton = SettingsUi.SmallButton("Confirm & Install", () => { _ = ConfirmInstallAsync(); }, AppIconKind.Check, primary: true);
        _confirmInstallButton.Visibility = Visibility.Collapsed;
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void InitializeComponent()
    {
        var autoToggle = new ToggleSwitch { OnContent = "On", OffContent = "Off" };
        autoToggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.LearnSkillsAuto)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });

        var learnCard = SettingsUi.Card(
            "Learn from runs",
            "Say \"Remember how to do this\" after a successful live run, or enable automatic learning (off by default; never captures passwords or credentials).",
            SettingsUi.Row("Learn skills automatically", "Successful non-sensitive runs may be saved as shortcuts.", autoToggle, AppIconKind.Check));

        var previewBtn = SettingsUi.SmallButton("Preview URL", () => { _ = PreviewUrlAsync(); }, AppIconKind.Search, primary: true);
        var urlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        _urlBox.Width = 360;
        urlRow.Children.Add(_urlBox);
        urlRow.Children.Add(previewBtn);
        urlRow.Children.Add(_confirmInstallButton);

        var installCard = SettingsUi.Card(
            "Install skill by URL",
            "Fetches and validates a SKILL.md or JSON workflow definition without executing anything. Explicit confirmation is required before saving.",
            urlRow,
            _previewText);

        var listCard = SettingsUi.Card(
            "Saved Skills, Workflows & Shortcuts",
            "All steps run through the ordinary parser and safety gate.",
            _list);

        Content = SettingsUi.Page(
            "Skills",
            "Unified workflows, learned shortcuts, and URL-installed skills.",
            learnCard,
            installCard,
            listCard);
    }

    private async Task PreviewUrlAsync()
    {
        var url = _urlBox.Text?.Trim() ?? "";
        if (url.Length == 0) return;
        _previewText.Text = "Fetching skill preview...";
        _confirmInstallButton.Visibility = Visibility.Collapsed;
        var res = await BrainCli.RunAsync("skills", "install", url, "--preview", "--json");
        if (res == null || res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.Stdout))
        {
            _previewText.Text = res?.Stderr?.Trim() ?? "Could not fetch skill.";
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(res.Stdout);
            var preview = doc.RootElement.GetProperty("preview");
            var name = preview.GetProperty("name").GetString() ?? "";
            var desc = preview.GetProperty("description").GetString() ?? "";
            var steps = new List<string>();
            foreach (var s in preview.GetProperty("steps").EnumerateArray())
            {
                steps.Add(s.GetString() ?? "");
            }
            _pendingInstallUrl = url;
            _previewText.Text = $"Name: {name}\nDescription: {desc}\nSteps ({steps.Count}):\n  - " + string.Join("\n  - ", steps);
            _confirmInstallButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            _previewText.Text = $"Invalid preview: {ex.Message}";
        }
    }

    private async Task ConfirmInstallAsync()
    {
        if (string.IsNullOrWhiteSpace(_pendingInstallUrl)) return;
        var res = await BrainCli.RunAsync("skills", "install", _pendingInstallUrl, "--yes", "--json");
        _confirmInstallButton.Visibility = Visibility.Collapsed;
        _pendingInstallUrl = "";
        _urlBox.Text = "";
        _previewText.Text = res != null && res.ExitCode == 0 ? "Skill installed." : (res?.Stderr?.Trim() ?? "Install failed.");
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _list.Children.Clear();
        var res = await BrainCli.RunAsync("skills", "list", "--json");
        if (res == null || string.IsNullOrWhiteSpace(res.Stdout))
        {
            _list.Children.Add(UiKit.Text("No skills saved yet.", UiTextStyle.Caption));
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(res.Stdout);
            var root = doc.RootElement;
            int count = 0;

            void AddItem(string kind, string name, string detail)
            {
                count++;
                var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                if (kind != "shortcut")
                {
                    btns.Children.Add(SettingsUi.SmallButton("Run (dry-run)", async () =>
                    {
                        var runRes = await BrainCli.RunAsync("skills", "run", name, "--dry-run", "--json");
                        if (runRes == null || runRes.ExitCode != 0)
                        {
                            _previewText.Text = string.IsNullOrWhiteSpace(runRes?.Stderr)
                                ? $"Dry-run failed for {name}."
                                : runRes!.Stderr.Trim();
                        }
                        else
                        {
                            _previewText.Text = $"Dry-run succeeded for {name}.";
                        }
                    }, AppIconKind.Play));
                }
                btns.Children.Add(SettingsUi.SmallButton("Delete", async () =>
                {
                    var rmRes = await BrainCli.RunAsync("skills", "remove", name, "--json");
                    if (rmRes == null || rmRes.ExitCode != 0)
                    {
                        _previewText.Text = string.IsNullOrWhiteSpace(rmRes?.Stderr)
                            ? $"Failed to remove {name}."
                            : rmRes!.Stderr.Trim();
                        return;
                    }
                    await RefreshAsync();
                }, AppIconKind.Stop));
                var stack = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        UiKit.Text($"[{kind}] {name}", UiTextStyle.BodyStrong, wrap: true),
                        UiKit.Text(detail, UiTextStyle.Caption, wrap: true),
                        btns
                    }
                };
                _list.Children.Add(new Border
                {
                    Padding = new Thickness(10),
                    CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
                    BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                    BorderThickness = new Thickness(1),
                    Child = stack,
                });
            }

            if (root.TryGetProperty("workflows", out var wfs))
                foreach (var w in wfs.EnumerateArray())
                    AddItem("workflow", w.GetProperty("name").GetString() ?? "", w.GetProperty("body").GetString() ?? "");

            if (root.TryGetProperty("installed", out var inst))
                foreach (var i in inst.EnumerateArray())
                    AddItem("installed", i.GetProperty("name").GetString() ?? "", i.GetProperty("description").GetString() ?? "");

            if (root.TryGetProperty("shortcuts", out var scs))
                foreach (var s in scs.EnumerateArray())
                    AddItem("shortcut", s.GetProperty("template").GetString() ?? "", string.Join("; ", s.GetProperty("lines").EnumerateArray().Select(x => x.GetString() ?? "")));

            if (count == 0)
                _list.Children.Add(UiKit.Text("No skills saved yet.", UiTextStyle.Caption));
        }
        catch (Exception ex)
        {
            _list.Children.Add(UiKit.Text($"Could not load skills: {ex.Message}", UiTextStyle.Caption, wrap: true));
        }
    }
}

public sealed partial class ConnectionsSettingsPage : Page
{
    private readonly StackPanel _serversList = new() { Spacing = 8 };
    private readonly TextBox _nameBox = UiKit.TextInput("Server name (e.g. github)");
    private readonly ComboBox _transportCombo = SettingsUi.Combo(new[] { "stdio", "streamable_http", "sse" });
    private readonly TextBox _targetBox = UiKit.TextInput("Command (for stdio) or https://... URL");
    private readonly TextBox _argsBox = UiKit.TextInput("Args (space-separated, stdio) or token env var (HTTP)");
    private readonly TextBlock _statusText = UiKit.Text("", UiTextStyle.Caption, wrap: true);

    public ConnectionsSettingsPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void InitializeComponent()
    {
        _transportCombo.SelectedItem = "stdio";
        var addBtn = SettingsUi.SmallButton("Add Server", () => { _ = AddServerAsync(); }, AppIconKind.Plus, primary: true);
        var addCard = SettingsUi.Card(
            "Add MCP Server",
            "Config is stored owner-only in ~/.voxclick/connections.json. Newly discovered tools default to disabled until you review and enable them.",
            UiKit.Field("Name", _nameBox),
            UiKit.Field("Transport", _transportCombo),
            UiKit.Field("Command / URL", _targetBox),
            UiKit.Field("Args / Token Env Var", _argsBox),
            addBtn,
            _statusText);

        var listCard = SettingsUi.Card(
            "Configured Connections & Tool Permissions",
            "Inspect a server to discover its tools, then enable only the tools you trust.",
            _serversList);

        Content = SettingsUi.Page(
            "Connections (MCP)",
            "External MCP servers and per-tool permission review.",
            addCard,
            listCard);
    }

    private async Task AddServerAsync()
    {
        var name = _nameBox.Text?.Trim() ?? "";
        var transport = _transportCombo.SelectedItem as string ?? "stdio";
        var target = _targetBox.Text?.Trim() ?? "";
        var extra = _argsBox.Text?.Trim() ?? "";
        if (name.Length == 0 || target.Length == 0) return;

        BrainCli.Result? res;
        if (transport == "stdio")
        {
            var args = new List<string> { "connections", "add-stdio", name, target };
            if (extra.Length > 0) args.AddRange(extra.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            args.Add("--json");
            res = await BrainCli.RunAsync(args.ToArray());
        }
        else
        {
            var args = new List<string> { "connections", "add-url", name, target, "--transport", transport };
            if (extra.Length > 0) { args.Add("--token-env"); args.Add(extra); }
            args.Add("--json");
            res = await BrainCli.RunAsync(args.ToArray());
        }
        _statusText.Text = res != null && res.ExitCode == 0 ? $"Added {name}." : (res?.Stderr?.Trim() ?? "Failed to add server.");
        _nameBox.Text = "";
        _targetBox.Text = "";
        _argsBox.Text = "";
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _serversList.Children.Clear();
        var res = await BrainCli.RunAsync("connections", "list", "--json");
        if (res == null || string.IsNullOrWhiteSpace(res.Stdout))
        {
            _serversList.Children.Add(UiKit.Text("No MCP connections configured.", UiTextStyle.Caption));
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(res.Stdout);
            var servers = doc.RootElement.GetProperty("servers");
            if (servers.GetArrayLength() == 0)
            {
                _serversList.Children.Add(UiKit.Text("No MCP connections configured.", UiTextStyle.Caption));
                return;
            }
            foreach (var srv in servers.EnumerateArray())
            {
                var name = srv.GetProperty("name").GetString() ?? "";
                var transport = srv.GetProperty("transport").GetString() ?? "";
                var enabled = srv.GetProperty("enabled").GetBoolean();
                var target = transport == "stdio"
                    ? srv.GetProperty("command").GetString() ?? ""
                    : srv.GetProperty("url").GetString() ?? "";
                var toolsHost = new StackPanel { Spacing = 4 };
                var statusLabel = UiKit.Text($"{name} ({transport}) - {(enabled ? "Enabled" : "Disabled")}", UiTextStyle.BodyStrong, wrap: true);
                var targetLabel = UiKit.Text(target, UiTextStyle.Caption, wrap: true);

                var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                btns.Children.Add(SettingsUi.SmallButton("Inspect / Connect", async () =>
                {
                    toolsHost.Children.Clear();
                    toolsHost.Children.Add(UiKit.Text("Connecting...", UiTextStyle.Caption));
                    var insp = await BrainCli.RunAsync("connections", "inspect", name, "--json");
                    toolsHost.Children.Clear();
                    if (insp == null || string.IsNullOrWhiteSpace(insp.Stdout))
                    {
                        toolsHost.Children.Add(UiKit.Text("Inspect failed.", UiTextStyle.Caption));
                        return;
                    }
                    using var idoc = System.Text.Json.JsonDocument.Parse(insp.Stdout);
                    var status = idoc.RootElement.GetProperty("status").GetString() ?? "error";
                    var err = idoc.RootElement.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";
                    toolsHost.Children.Add(UiKit.Text($"Status: {status}" + (err.Length > 0 ? $" ({err})" : ""), UiTextStyle.Caption, wrap: true));
                    foreach (var tool in idoc.RootElement.GetProperty("tools").EnumerateArray())
                    {
                        var tName = tool.GetProperty("name").GetString() ?? "";
                        var ns = tool.GetProperty("namespaced").GetString() ?? "";
                        var desc = tool.GetProperty("description").GetString() ?? "";
                        var tEnabled = tool.GetProperty("enabled").GetBoolean();
                        var toggle = new ToggleSwitch { IsOn = tEnabled, OnContent = "Enabled", OffContent = "Disabled" };
                        toggle.Toggled += async (_, _) =>
                        {
                            await BrainCli.RunAsync("connections", toggle.IsOn ? "enable-tool" : "disable-tool", name, tName, "--json");
                        };
                        toolsHost.Children.Add(SettingsUi.Row(ns, desc, toggle, AppIconKind.Shield));
                    }
                }, AppIconKind.Refresh));
                btns.Children.Add(SettingsUi.SmallButton(enabled ? "Disable" : "Enable", async () =>
                {
                    await BrainCli.RunAsync("connections", enabled ? "disable" : "enable", name, "--json");
                    await RefreshAsync();
                }, AppIconKind.Stop));
                btns.Children.Add(SettingsUi.SmallButton("Remove", async () =>
                {
                    await BrainCli.RunAsync("connections", "remove", name, "--json");
                    await RefreshAsync();
                }, AppIconKind.Stop));

                var card = new StackPanel { Spacing = 6, Children = { statusLabel, targetLabel, btns, toolsHost } };
                _serversList.Children.Add(new Border
                {
                    Padding = new Thickness(10),
                    CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
                    BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                    BorderThickness = new Thickness(1),
                    Child = card,
                });
            }
        }
        catch (Exception ex)
        {
            _serversList.Children.Add(UiKit.Text($"Could not load connections: {ex.Message}", UiTextStyle.Caption, wrap: true));
        }
    }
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
    private readonly AppState _state;

    public GeneralSettingsPage(AppState state)
    {
        _state = state;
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
            CreateToggleSetting("Cursor sidekick while pointing", "SidekickEnabled", "Show the small companion face beside the click target while VoxClick points."),
            SettingsUi.Divider(),
            CreateToggleSetting("Let model see VoxClick's own windows", "LetModelSeeVoxClick", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Show VoxClick in screenshots", "ShowInScreenshots", "When on, VoxClick's windows appear in screenshots and screen recordings. Off keeps them hidden."),
            SettingsUi.Divider(),
            CreateNumberSetting("Buddy speed", "Speed", 0.1, 2.0, 0.1));

        var drawingsSection = SettingsUi.Card(
            "Drawings (Guide Mode)",
            null,
            CreateToggleSetting("Enable drawings", "DrawingOn", null),
            SettingsUi.Divider(),
            CreateToggleSetting("Model sees drawings", "DrawingsVisible", null));

        var animCombo = new ComboBox { MinWidth = 260 };
        var animMap = new (string Id, string Label)[]
        {
            ("auto", "Auto (Fast stage + Three.js hybrid)"),
            ("fast", "Fast Stage only (instant <1s)"),
            ("threejs", "Interactive Three.js 3D"),
            ("manim", "Manim Video Generator (may take 15–60s)"),
        };
        foreach (var (_, label) in animMap) animCombo.Items.Add(label);
        var curAnim = _state.AnimationMode;
        var animIdx = Array.FindIndex(animMap, x => string.Equals(x.Id, curAnim, StringComparison.OrdinalIgnoreCase));
        animCombo.SelectedIndex = animIdx >= 0 ? animIdx : 0;
        var animNote = SettingsUi.Caption(
            curAnim == "manim"
                ? "Manim Video Generator renders high-detail math/algorithm MP4 animations — may take a little time (~15–60s)."
                : "Auto picks the instant pre-loaded stage or interactive Three.js automatically.");
        animCombo.SelectionChanged += (_, _) =>
        {
            if (animCombo.SelectedIndex >= 0 && animCombo.SelectedIndex < animMap.Length)
            {
                var picked = animMap[animCombo.SelectedIndex].Id;
                _state.AnimationMode = picked;
                animNote.Text = picked == "manim"
                    ? "Manim Video Generator renders high-detail math/algorithm MP4 animations — may take a little time (~15–60s)."
                    : "Auto picks the instant pre-loaded stage or interactive Three.js automatically.";
            }
        };

        var releaseNotes = SettingsUi.Caption("");
        var newBuildSection = SettingsUi.Card(
            "New in this build",
            "Live 3D lessons that build and animate as they speak, readAhead priming, safer actions, redaction, camera and document tools.",
            UiKit.Field("3D & Animation Engine", animCombo),
            animNote,
            SettingsUi.SmallButton("Try live 3D lesson", () =>
            {
                // Go through the long-lived brain: its loopback stage server must
                // stay alive after this click, unlike a short-lived CLI process.
                _state.ShowLesson("explain how an electric motor works");
            }),
            SettingsUi.SmallButton("Starter models", () =>
            {
                _state.ShowExplainer3D("show me a 3D cube");
            }),
            SettingsUi.SmallButton("What's new", async () =>
            {
                try
                {
                    var res = await BrainCli.RunAsync("whats-new");
                    if (res is not null && res.ExitCode == 0) releaseNotes.Text = res.Stdout.Trim();
                }
                catch { }
            }),
            releaseNotes);

        var liteSection = SettingsUi.Card(
            "Lite Mode (Small Local Models)",
            "Recommended for small local models (Ollama / LM Studio). Chat, reminders, memory, web tools, and dictation keep working; screen capture, OCR, overlays, app control, and file/shell actions are disabled.",
            CreateToggleSetting("Enable Lite mode", "LiteMode", "Enforced in the brain for every turn and command."));

        Content = SettingsUi.Page(
            Loc.Get("settings.pageGeneral"),
            Loc.Get("settings.pageGeneralSubtitle"),
            startupSection,
            behaviorSection,
            newBuildSection,
            drawingsSection,
            liteSection);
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

public sealed partial class ModelsSettingsPage : Page, ISettingsPageWithSave
{
    private ComboBox _providerCombo = null!;
    private ComboBox _modelCombo = null!;
    private TextBox _customModelBox = null!;
    private TextBox _baseUrlBox = null!;
    private Button _chatGptButton = null!;
    private Button _claudeButton = null!;
    private TextBlock _claudeStatusText = null!;
    private TextBlock _usageSummaryText = null!;
    private TextBlock _keyStatusText = null!;
    private TextBlock _apiStatusText = null!;
    private Border _apiStatusBanner = null!;
    private Border _providerKeySavedBanner = null!;
    private Border _openAiKeyStatusBanner = null!;
    private Func<Task<bool>>? _savePending;
    private bool _autoTested;
    private CancellationTokenSource? _apiTestCts;
    private int _apiTestSeq;
    private TextBlock _providerKeyLabel = null!;
    private PasswordBox _providerKeyBox = null!;
    private TextBlock _providerKeySaved = null!;
    private PasswordBox _openAiKeyBox = null!;
    private TextBlock _openAiKeyStatus = null!;

    public ModelsSettingsPage()
    {
        InitializeComponent();
    }

    public Task<bool> SavePendingAsync() => _savePending != null ? _savePending() : Task.FromResult(true);

    private void InitializeComponent()
    {
        _keyStatusText = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        _apiStatusBanner = UiKit.StatusBanner(out _apiStatusText,
            "Click Test API to send a real chat request with the selected provider and model.");
        _apiStatusBanner.MaxWidth = 400;

        var testApiButton = SettingsUi.SmallButton("Test API", () => { _ = TestCurrentApiAsync(); }, AppIconKind.Refresh, primary: true);
        var testRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        testRow.Children.Add(testApiButton);
        testRow.Children.Add(_apiStatusBanner);
        var providerField = UiKit.Field("Provider", CreateProviderCombo());
        var baseUrlField = UiKit.Field("API endpoint (Base URL)", CreateBaseUrlBox(), "API root URL, e.g. http://localhost:20128/v1 for 9Router or http://localhost:11434/v1 for Ollama. Empty = provider default.");
        var modelField = UiKit.Field("Model", CreateModelCombo());
        var customField = UiKit.Field("Custom", CreateCustomModelBox());

        var providerSection = SettingsUi.Card(
            "Model Provider",
            "Choose the provider, model and optional custom model id.",
            providerField,
            modelField,
            customField,
            testRow,
            _keyStatusText);

        // API keys, stored in Windows Credential Manager
        _providerKeyLabel = UiKit.Text("OPENROUTER_API_KEY", UiTextStyle.MonoSmall);
        _providerKeyLabel.Width = 180;
        _providerKeyLabel.VerticalAlignment = VerticalAlignment.Center;
        _providerKeyBox = UiKit.PasswordInput("Paste your API key");
        _providerKeyBox.Width = 280;
        _providerKeyBox.PasswordChar = "•";
        _openAiKeyBox = UiKit.PasswordInput("Paste your OpenAI key");
        _openAiKeyBox.Width = 280;
        _openAiKeyBox.PasswordChar = "•";
        _providerKeySavedBanner = UiKit.StatusBanner(out _providerKeySaved);
        _providerKeySavedBanner.MaxWidth = 480;
        _openAiKeyStatusBanner = UiKit.StatusBanner(out _openAiKeyStatus);
        _openAiKeyStatusBanner.MaxWidth = 480;

        var providerKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        providerKeyRow.Children.Add(_providerKeyLabel);
        providerKeyRow.Children.Add(_providerKeyBox);
        providerKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.test"), () => TestKey(_providerKeyLabel.Text, _providerKeyBox, _providerKeySaved)));
        providerKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.save"), () => { _ = SaveKeyAsync(_providerKeyLabel.Text, _providerKeyBox, _providerKeySaved); }, primary: true));

        var openAiKeyLabel = UiKit.Text("OPENAI_API_KEY", UiTextStyle.MonoSmall);
        openAiKeyLabel.Width = 180;
        openAiKeyLabel.VerticalAlignment = VerticalAlignment.Center;
        var openAiKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        openAiKeyRow.Children.Add(openAiKeyLabel);
        openAiKeyRow.Children.Add(_openAiKeyBox);
        openAiKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.test"), () => TestKey("OPENAI_API_KEY", _openAiKeyBox, _openAiKeyStatus)));
        openAiKeyRow.Children.Add(SettingsUi.SmallButton(Loc.Get("common.save"), () => { _ = SaveKeyAsync("OPENAI_API_KEY", _openAiKeyBox, _openAiKeyStatus); }, primary: true));

        _savePending = async () =>
        {
            SyncBaseUrlSetting();
            var ok = true;
            if (!string.IsNullOrWhiteSpace(_providerKeyBox.Password) &&
                !await SaveKeyAsync(_providerKeyLabel.Text, _providerKeyBox, _providerKeySaved))
            {
                ok = false;
            }
            if (!string.IsNullOrWhiteSpace(_openAiKeyBox.Password) &&
                !await SaveKeyAsync("OPENAI_API_KEY", _openAiKeyBox, _openAiKeyStatus))
            {
                ok = false;
            }
            return ok;
        };

        var keysSection = SettingsUi.Card(
            "API Keys",
            "Keys are stored in Windows Credential Manager and passed only to the brain process. Speech to text and the safety check use OPENAI_API_KEY, unless you pick another speech engine in Settings > Voice.",
            providerKeyRow,
            _providerKeySavedBanner,
            openAiKeyRow,
            _openAiKeyStatusBanner);

        _chatGptButton = UiKit.PrimaryButton("Connect ChatGPT Plan");
        _chatGptButton.HorizontalAlignment = HorizontalAlignment.Left;
        var chatGptSection = SettingsUi.Card(
            "ChatGPT Plan",
            "Use your ChatGPT Plus/Pro/Team plan with no API key.",
            _chatGptButton);

        _claudeStatusText = UiKit.Text("Checking Claude Code CLI...", UiTextStyle.Caption, wrap: true);
        _claudeButton = UiKit.PrimaryButton("Sign in with Claude", () => { _ = SignInWithClaudeAsync(); });
        _claudeButton.HorizontalAlignment = HorizontalAlignment.Left;
        var claudeSection = SettingsUi.Card(
            "Claude Subscription",
            "Reuse your signed-in Claude Code CLI without storing API keys or OAuth tokens in VoxClick.",
            _claudeButton,
            _claudeStatusText);

        _usageSummaryText = UiKit.Text("Loading local token usage...", UiTextStyle.Caption, wrap: true);
        var usageButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        usageButtons.Children.Add(SettingsUi.SmallButton("Refresh", () => { _ = RefreshUsageAsync(); }, AppIconKind.Refresh));
        usageButtons.Children.Add(SettingsUi.SmallButton("Clear", () => { _ = ClearUsageAsync(); }, AppIconKind.Stop));
        var usageSection = SettingsUi.Card(
            "Token Usage & Cost (Local-only)",
            "Estimated from pricing.json. Models without a known price show \"unknown\" (never $0).",
            _usageSummaryText,
            usageButtons);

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
            _ = RefreshClaudeStatusAsync();
            _ = RefreshUsageAsync();
            if (_autoTested || XamlRoot == null) return;
            _autoTested = true;
            await TestCurrentApiAsync();
        };

        var fallbackBox = UiKit.TextInput("e.g. anthropic:claude-sonnet-4-5, openai:gpt-4.1-mini");
        fallbackBox.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.FallbackProviders)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        SettingsUi.AttachEscRevert(fallbackBox, fallbackBox.Text);
        var offlineBox = UiKit.TextInput("e.g. ollama:qwen3:8b");
        offlineBox.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.OfflineProvider)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        SettingsUi.AttachEscRevert(offlineBox, offlineBox.Text);

        var fastModelBox = UiKit.TextInput("e.g. gemini:gemini-2.5-flash-lite or claude-haiku-4-5");
        fastModelBox.SetBinding(TextBox.TextProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.FastModel)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });
        SettingsUi.AttachEscRevert(fastModelBox, fastModelBox.Text);

        var advancedSection = SettingsUi.ExpanderCard(
            "Advanced / Developer",
            "Custom API endpoint (base URL), cloud fallback providers, offline degrade and fast model routing. Cloud fallback providers may receive the screen on transient errors; offline fallback runs local-only in Lite mode; the fast model handles short simple actions on a cheaper tier.",
            baseUrlField,
            UiKit.Field(Loc.Get("models.fallbackProviders"), fallbackBox),
            UiKit.Field(Loc.Get("models.offlineProvider"), offlineBox),
            UiKit.Field("Fast model for simple actions (optional)", fastModelBox));

        Content = SettingsUi.Page(
            Loc.Get("settings.pageModels"),
            Loc.Get("settings.pageModelsSubtitle"),
            BuildHardwareFitBadge(),
            providerSection,
            advancedSection,
            keysSection,
            chatGptSection,
            claudeSection,
            usageSection,
            infoSection);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static UIElement BuildHardwareFitBadge()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        string message;
        UiStatusTone tone;
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            message = "System RAM: unavailable";
            tone = UiStatusTone.Neutral;
        }
        else
        {
            var totalGb = (int)Math.Round(mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0));
            if (totalGb < 12)
            {
                message = $"System RAM: {totalGb} GB · Tight for 14B+ — cloud or 2B/4B recommended";
                tone = UiStatusTone.Neutral;
            }
            else if (totalGb >= 32)
            {
                message = $"System RAM: {totalGb} GB · Fits up to 27B";
                tone = UiStatusTone.Success;
            }
            else
            {
                message = $"System RAM: {totalGb} GB · Fits 7B/9B local models";
                tone = UiStatusTone.Success;
            }
        }

        return UiKit.StatusBanner(out _, message, tone);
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
        SettingsUi.AttachEscRevert(_customModelBox, _customModelBox.Text);
        return _customModelBox;
    }

    private UIElement CreateBaseUrlBox()
    {
        var state = App.Current.GetService<AppState>();
        var settings = App.Current.GetService<SettingsManager>();
        var saved = "";
        if (settings != null)
        {
            saved = settings.Get("baseUrl", "");
            if (string.IsNullOrWhiteSpace(saved)) saved = settings.Get("BaseUrl", "");
        }
        if (string.IsNullOrWhiteSpace(saved)) saved = BrainLaunch.BaseUrlForProvider(state?.Provider ?? "OpenRouter");
        _baseUrlBox = UiKit.TextInput("https://openrouter.ai/api/v1 or http://localhost:20128/v1");
        _baseUrlBox.Text = saved;
        SettingsUi.AttachEscRevert(_baseUrlBox, saved);
        _baseUrlBox.LostFocus += (_, _) =>
        {
            var value = ModelEndpoints.NormalizeBaseUrl(_baseUrlBox.Text);
            var st = App.Current.GetService<AppState>();
            if (st != null)
            {
                st.ApplyConnectionSettings(st.Provider, st.Model, reconnect: true, baseUrl: value);
            }
            else
            {
                App.Current.GetService<SettingsManager>()?.Set("baseUrl", value);
            }
        };
        return _baseUrlBox;
    }

    private static bool IsPresetOrEmptyBaseUrl(string? url)
    {
        var normalized = ModelEndpoints.NormalizeBaseUrl(url ?? "");
        if (normalized.Length == 0) return true;
        foreach (var name in BrainLaunch.PlannerProviderNames)
        {
            var preset = ModelEndpoints.NormalizeBaseUrl(BrainLaunch.BaseUrlForProvider(name));
            if (preset.Length > 0 && preset.Equals(normalized, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private void SyncBaseUrlSetting()
    {
        if (_baseUrlBox == null) return;
        var value = ModelEndpoints.NormalizeBaseUrl(_baseUrlBox.Text);
        App.Current.GetService<SettingsManager>()?.Set("baseUrl", value);
    }

    private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_providerCombo.SelectedItem is not string provider) return;
        var models = GetModelsForProvider(provider);
        _modelCombo.ItemsSource = models;

        var presetBaseUrl = IsPresetOrEmptyBaseUrl(_baseUrlBox?.Text);
        var nextBaseUrl = presetBaseUrl
            ? BrainLaunch.BaseUrlForProvider(provider)
            : ModelEndpoints.NormalizeBaseUrl(_baseUrlBox!.Text);
        if (_baseUrlBox != null && presetBaseUrl) _baseUrlBox.Text = nextBaseUrl;

        var nextModel = BrainLaunch.DefaultModelForProvider(provider);
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            // Always apply the provider and model: with a custom base URL the
            // old code left the brain on the previous provider with a new model.
            state.ApplyConnectionSettings(provider, nextModel, reconnect: true, baseUrl: nextBaseUrl);
            UpdateKeyStatus();
            if (_apiStatusText != null)
            {
                SetModelStatus(_apiStatusText, "Provider changed. Click Test API to verify the selected model answers.");
            }
        }
        else
        {
            var settings = App.Current.GetService<SettingsManager>();
            settings?.Set("provider", provider);
            settings?.Set("model", nextModel);
            settings?.Set("baseUrl", ModelEndpoints.NormalizeBaseUrl(nextBaseUrl));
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
            SetModelStatus(_openAiKeyStatus, hasOpenAi
                ? "OPENAI_API_KEY is saved."
                : "No OPENAI_API_KEY saved. Voice and the safety check need it, or pick another speech engine in Settings > Voice.");
        }
    }

    private static bool SupportsHttpApiTest(ModelEndpoint endpoint) =>
        endpoint.Protocol != ModelProtocol.Gemini ||
        endpoint.Vendor.Equals("gemini", StringComparison.OrdinalIgnoreCase);

    private static void SetModelStatus(TextBlock status, string message, bool error = false, bool pending = false)
    {
        var tone = error ? UiStatusTone.Error : pending ? UiStatusTone.Pending : UiStatusTone.Neutral;
        if (status.Parent is Border banner)
        {
            UiKit.SetStatusBanner(banner, status, message, tone);
            return;
        }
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

    private CancellationToken BeginApiTest(out int seq)
    {
        seq = ++_apiTestSeq;
        _apiTestCts?.Cancel();
        _apiTestCts?.Dispose();
        _apiTestCts = new CancellationTokenSource();
        return _apiTestCts.Token;
    }

    private async Task TestCurrentApiAsync()
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;
        var token = BeginApiTest(out var seq);
        try
        {
            SyncBaseUrlSetting();
            var ep = state.CurrentModelEndpoint();
            if (!SupportsHttpApiTest(ep))
            {
                var skip = $"{ep.Label} does not use an HTTP chat API test (it runs locally or through its own app).";
                SetModelStatus(_apiStatusText, skip);
                return;
            }
            if (ep.RequiresApiKey && string.IsNullOrWhiteSpace(ep.ApiKey))
            {
                var message = ep.Vendor.Equals("opencode", StringComparison.OrdinalIgnoreCase)
                    ? "No OPENCODE_API_KEY saved. OpenCode Zen free models only work inside the OpenCode app; external clients need an OpenCode API key (opencode.ai). Paste it below and Save, then Test API."
                    : $"No API key saved for {ep.Label}. Paste the key below and Save first.";
                SetModelStatus(_apiStatusText, message, error: true);
                return;
            }
            if (string.IsNullOrWhiteSpace(ep.Model))
            {
                SetModelStatus(_apiStatusText, "No model selected. Type or pick a model first.", error: true);
                return;
            }

            SetModelStatus(_apiStatusText, $"Testing a real API request with {ep.Label} ({ep.Model})…", pending: true);
            var result = await ModelClient.TestConnectionAsync(ep, token);
            if (seq != _apiTestSeq) return;
            SetModelStatus(_apiStatusText, result.Ok ? $"API OK: {result.Message}" : $"API test failed: {result.Message}", error: !result.Ok);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (seq != _apiTestSeq) return;
            SetModelStatus(_apiStatusText, $"Could not test API: {ex.Message}", error: true);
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

        SyncBaseUrlSetting();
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

    private async Task<bool> SaveKeyAsync(string envVar, PasswordBox box, TextBlock status)
    {
        if (string.IsNullOrWhiteSpace(envVar) || envVar == "No key needed")
        {
            SetModelStatus(status, "This provider needs no API key; use Save in Settings > Connection to apply the provider.");
            return false;
        }
        var key = box.Password.Trim();
        if (key.Length == 0)
        {
            SetModelStatus(status, "Paste a key first.", error: true);
            return false;
        }

        SyncBaseUrlSetting();
        var ep = EndpointForKey(envVar, key);
        ModelClient.ConnectionTestResult? test = null;
        if (SupportsHttpApiTest(ep))
        {
            SetModelStatus(status, $"Testing real API with {ep.Label} ({ep.Model}) before saving…", pending: true);
            test = await ModelClient.TestConnectionAsync(ep, CancellationToken.None);
            if (test.AuthRejected)
            {
                SetModelStatus(status, $"Not saved: {test.Message}", error: true);
                return false;
            }
        }

        if (!CredentialManager.Write(envVar, key))
        {
            SetModelStatus(status, $"Windows did not save {envVar}.", error: true);
            return false;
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
        return true;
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

    private async Task RefreshClaudeStatusAsync()
    {
        var result = await BrainCli.RunAsync("claude-status", "--json");
        if (result == null || string.IsNullOrWhiteSpace(result.Stdout))
        {
            _claudeStatusText.Text = "Unavailable: Python brain not found. Use an Anthropic API key above.";
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(result.Stdout);
            var root = doc.RootElement;
            var signedIn = root.TryGetProperty("signed_in", out var s) && s.GetBoolean();
            var detail = root.TryGetProperty("detail", out var d) ? d.GetString() : null;
            _claudeStatusText.Text = detail ?? (signedIn ? "Connected via Claude Code CLI." : "Unavailable.");
        }
        catch
        {
            _claudeStatusText.Text = result.Stdout.Trim();
        }
    }

    private async Task SignInWithClaudeAsync()
    {
        _claudeStatusText.Text = "Checking Claude Code CLI...";
        var result = await BrainCli.RunAsync("claude-status", "--json");
        if (result == null || string.IsNullOrWhiteSpace(result.Stdout))
        {
            _claudeStatusText.Text = "Unavailable: Python brain not found. Use an Anthropic API key above.";
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(result.Stdout);
            var root = doc.RootElement;
            var signedIn = root.TryGetProperty("signed_in", out var s) && s.GetBoolean();
            var detail = root.TryGetProperty("detail", out var d) ? d.GetString() : null;
            if (signedIn)
            {
                var state = App.Current.GetService<AppState>();
                if (state != null)
                {
                    state.Provider = "Claude Plan";
                    state.Model = "sonnet";
                    _providerCombo.SelectedItem = "Claude Plan";
                }
                _claudeStatusText.Text = detail ?? "Connected via Claude Code CLI.";
            }
            else
            {
                _claudeStatusText.Text = detail ?? "Unavailable: run `claude login` in your terminal or use an Anthropic API key above.";
            }
        }
        catch
        {
            _claudeStatusText.Text = result.Stdout.Trim();
        }
    }

    private async Task RefreshUsageAsync()
    {
        var result = await BrainCli.RunAsync("usage", "--json");
        if (result == null || string.IsNullOrWhiteSpace(result.Stdout))
        {
            _usageSummaryText.Text = "No usage data recorded yet.";
            return;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(result.Stdout);
            var root = doc.RootElement;
            var total = root.GetProperty("total");
            var turns = total.GetProperty("turns").GetInt32();
            var inTok = total.GetProperty("input_tokens").GetInt64();
            var outTok = total.GetProperty("output_tokens").GetInt64();
            var costDisplay = total.GetProperty("cost_display").GetString() ?? "unknown";
            var lines = new List<string>
            {
                $"All-time: {turns} turn(s) | {inTok:N0} in / {outTok:N0} out | est. cost: {costDisplay}"
            };
            if (root.TryGetProperty("by_provider", out var byProv) && byProv.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (var prop in byProv.EnumerateObject())
                {
                    var pTurns = prop.Value.GetProperty("turns").GetInt32();
                    var pIn = prop.Value.GetProperty("input_tokens").GetInt64();
                    var pOut = prop.Value.GetProperty("output_tokens").GetInt64();
                    var pCost = prop.Value.GetProperty("cost_display").GetString() ?? "unknown";
                    lines.Add($"  {prop.Name}: {pTurns} turn(s), {pIn:N0} in / {pOut:N0} out ({pCost})");
                }
            }
            _usageSummaryText.Text = string.Join("\n", lines);
        }
        catch
        {
            _usageSummaryText.Text = result.Stdout.Trim();
        }
    }

    private async Task ClearUsageAsync()
    {
        await BrainCli.RunAsync("usage", "--clear", "--json");
        await RefreshUsageAsync();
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

        var preview = new SettingsPreviewCard(
            "Live voice preview — voice style, outfit and notch look update instantly.",
            "Uses the same local speech engine as spoken replies and Live mode.");
        preview.SetVoiceStyle(voiceState?.VoiceStyle ?? "");
        var previewNotch = NotchTaskStore.Load();
        preview.SetOutfit(previewNotch.Outfit);
        preview.SetTheme(previewNotch.NotchTheme);
        preview.SetShape(previewNotch.NotchShape);
        preview.SetMaterial(previewNotch.NotchMaterial);
        preview.SetOpacityPercent(previewNotch.OpacityPercent);
        preview.SetBlackout(voiceState?.Blackout ?? false);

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
            "Cloud engines need their key in Settings > Models (OpenAI, DeepSeek or Gemini). The local Whisper server runs on this PC at 127.0.0.1:8178 and starts automatically. Download a model under Speech Models (Local) — no API key or server setup needed. When 'Voice stays on this PC' is on, the local Whisper server is always used.",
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
        SettingsUi.AttachEscRevert(azureRegionBox, azureRegionBox.Text);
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

        var voiceStyleCombo = new ComboBox { MinWidth = 220 };
        var styleMap = new (string Id, string Label)[]
        {
            ("", "Default (terse)"),
            ("conversation", "Conversation"),
            ("operator", "Operator (concise)"),
            ("calm", "Calm"),
            ("witty", "Witty"),
            ("nixi", "Nixi (friendly)"),
        };
        foreach (var (_, label) in styleMap) voiceStyleCombo.Items.Add(label);
        var curStyle = voiceState?.VoiceStyle ?? "";
        var curIdx = Array.FindIndex(styleMap, x => string.Equals(x.Id, curStyle, StringComparison.OrdinalIgnoreCase));
        voiceStyleCombo.SelectedIndex = curIdx >= 0 ? curIdx : 0;
        voiceStyleCombo.SelectionChanged += (_, _) =>
        {
            if (voiceStyleCombo.SelectedIndex >= 0 && voiceStyleCombo.SelectedIndex < styleMap.Length)
            {
                if (App.Current.GetService<AppState>() is { } state)
                {
                    state.VoiceStyle = styleMap[voiceStyleCombo.SelectedIndex].Id;
                }
                preview.SetVoiceStyle(styleMap[voiceStyleCombo.SelectedIndex].Id);
            }
        };

        var playTestButton = UiKit.PrimaryButton("Play Test Reply", () => App.Current.GetService<AppState>()?.PlayTestReply());
        playTestButton.HorizontalAlignment = HorizontalAlignment.Left;
        var spokenSection = SettingsUi.Card(
            "Spoken Replies",
            "Spoken replies, the test button and Live all use the same voice. Kokoro runs on this PC and needs no API key. Azure uses a local key and picks a neural voice from the reply's script so a Telugu reply is never read with a Hindi voice.",
            CreateToggleSetting("Speak replies aloud", "VoiceOn"),
            CreateToggleSetting("Instant feedback sounds", "CuesOn", "Short listening/done/error cues played in under 20 ms."),
            CreateToggleSetting("Conversation voice (short, plain spoken replies)", "VoiceProfile"),
            UiKit.Field("Voice style preset", voiceStyleCombo),
            UiKit.Field("Speech engine", ttsEngineCombo),
            UiKit.Field("Voice", voiceCombo),
            CreateNumberSetting("Speech Rate", "VoiceRate", 0.25, 2.0, 0.05),
            playTestButton);

        var azureAdvanced = SettingsUi.ExpanderCard(
            "Advanced / Developer",
            "Optional Azure Speech credentials and cloud endpoint settings.",
            UiKit.Field("Azure Speech key", azureKeyBox),
            UiKit.Field("Azure region", azureRegionBox),
            saveAzureButton,
            azureStatus);

        var powerUpsSection = BuildNotchPowerUpsSection();

        var modelsPanel = new StackPanel { Spacing = 8 };
        var modelsStatus = UiKit.Text("Checking installed models...", UiTextStyle.Caption, wrap: true);
        var modelsSection = SettingsUi.Card(
            "Speech Models (Local)",
            "Download speech models for offline speech-to-text: Parakeet, Canary or Whisper. Models stay on this PC and need no API key. Already downloaded models are detected automatically.",
            modelsPanel,
            modelsStatus);

        Content = SettingsUi.Page(
            Loc.Get("settings.pageVoice"),
            Loc.Get("settings.pageVoiceSubtitle"),
            preview.Root,
            sttSection,
            spokenSection,
            azureAdvanced,
            powerUpsSection,
            modelsSection);

        Loaded += async (_, _) => await RefreshModelsAsync(modelsPanel, modelsStatus);
    }

    private static async Task RefreshModelsAsync(StackPanel panel, TextBlock status, string? message = null)
    {
        var voiceState = App.Current.GetService<AppState>();
        var result = await SpeechModels.StatusAsync();
        panel.Children.Clear();

        if (message != null)
        {
            status.Text = message;
        }
        else if (result.Runtime)
        {
            var activeLabel = SpeechModels.LabelFor(result.ActiveModel);
            var missing = SpeechModels.Catalog
                .Where(item => !LocalWhisperServer.IsRuntimeInstalled(item.Spec))
                .Select(item => SpeechModels.LabelFor(item.Spec))
                .ToList();
            var suffix = missing.Count > 0
                ? $" Runtime not installed for: {string.Join(", ", missing)}."
                : "";
            status.Text = $"Local speech runtime is ready. Active model: {activeLabel}. Models download from Hugging Face and stay on this PC; downloaded models are detected automatically.{suffix}";
        }
        else
        {
            status.Text = result.Error ?? "Local speech runtime is not installed.";
        }

        foreach (var (spec, label, detail) in SpeechModels.Catalog)
        {
            var runtimeReady = LocalWhisperServer.IsRuntimeInstalled(spec);
            var downloaded = result.Downloaded.TryGetValue(spec, out var isDownloaded) && isDownloaded;
            var active = downloaded && string.Equals(spec, result.ActiveModel, StringComparison.OrdinalIgnoreCase);

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(UiKit.Text(label, UiTextStyle.BodyStrong));
            info.Children.Add(UiKit.Text(detail, UiTextStyle.Caption, wrap: true));

            var stateText = UiKit.Text(
                active ? "Active" : downloaded ? "Downloaded" : runtimeReady ? "Not downloaded" : "Runtime missing",
                UiTextStyle.Caption);
            stateText.VerticalAlignment = VerticalAlignment.Center;
            stateText.Foreground = UiKit.Brush(active || downloaded ? "AppTextSecondaryBrush" : "AppTextMutedBrush");

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };

            if (downloaded)
            {
                if (!active)
                {
                    var useButton = SettingsUi.SmallButton("Use", null, primary: true);
                    useButton.IsEnabled = runtimeReady;
                    useButton.Click += async (_, _) =>
                    {
                        useButton.IsEnabled = false;
                        stateText.Text = "Switching...";
                        status.Text = $"Starting local speech with {label}...";
                        if (voiceState != null)
                        {
                            voiceState.LocalWhisperModel = spec;
                        }
                        var started = await LocalWhisperServer.SwitchModelAsync(spec);
                        await RefreshModelsAsync(
                            panel,
                            status,
                            started
                                ? $"{label} is now the active local speech model."
                                : $"Could not start the local speech model {label}. Check the startup log.");
                    };
                    actions.Children.Add(useButton);
                }

                var removeButton = SettingsUi.SmallButton("Remove", null, AppIconKind.Trash);
                removeButton.IsEnabled = !active;
                removeButton.Click += async (_, _) =>
                {
                    removeButton.IsEnabled = false;
                    stateText.Text = "Removing...";
                    var (_, removeMessage) = await SpeechModels.RemoveAsync(spec);
                    await RefreshModelsAsync(panel, status, removeMessage);
                };
                actions.Children.Add(removeButton);
            }
            else
            {
                var downloadButton = SettingsUi.SmallButton("Download", null, AppIconKind.ArrowDown, primary: true);
                downloadButton.IsEnabled = runtimeReady;
                downloadButton.Click += async (_, _) =>
                {
                    downloadButton.IsEnabled = false;
                    stateText.Text = "Downloading... 0%";
                    status.Text = $"Downloading {label} from Hugging Face...";

                    void OnProgress(double value)
                    {
                        var percent = (int)Math.Round(Math.Clamp(value, 0, 1) * 100);
                        stateText.DispatcherQueue.TryEnqueue(() =>
                        {
                            stateText.Text = percent >= 100
                                ? "Finishing..."
                                : $"Downloading... {percent}%";
                        });
                    }

                    var (ok, installMessage) = await SpeechModels.InstallAsync(spec, OnProgress);
                    if (ok && voiceState != null &&
                        !SpeechModels.IsDownloaded(voiceState.LocalWhisperModel))
                    {
                        voiceState.LocalWhisperModel = spec;
                        var started = await LocalWhisperServer.SwitchModelAsync(spec);
                        installMessage = started
                            ? $"{label} downloaded and selected."
                            : $"{label} downloaded, but the local speech server could not start. Check the startup log.";
                    }
                    else if (ok)
                    {
                        installMessage = $"{label} downloaded. Click Use to switch to it.";
                    }
                    await RefreshModelsAsync(panel, status, installMessage);
                };
                actions.Children.Add(downloadButton);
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

    private UIElement BuildNotchPowerUpsSection()
    {
        var notchData = NotchTaskStore.Load();

        var heardBox = UiKit.TextInput("Heard (e.g. vox click)");
        var writtenBox = UiKit.TextInput("Written (e.g. VoxClick)");
        var dictStatus = UiKit.Text($"{notchData.PersonalDictionary.Count} dictionary entry(ies)", UiTextStyle.Caption);
        var addDictBtn = SettingsUi.SmallButton("Add", null, AppIconKind.Check, primary: true);
        addDictBtn.Click += (_, _) =>
        {
            var heard = (heardBox.Text ?? "").Trim();
            var written = (writtenBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(heard) || string.IsNullOrEmpty(written)) return;
            var latest = NotchTaskStore.Load();
            latest.PersonalDictionary[heard] = written;
            NotchTaskStore.Save(latest);
            heardBox.Text = "";
            writtenBox.Text = "";
            dictStatus.Text = $"Added '{heard}' -> '{written}' ({latest.PersonalDictionary.Count} total)";
        };

        var dictRow = new Grid { ColumnSpacing = UiTokens.Space2 };
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(heardBox, 0);
        Grid.SetColumn(writtenBox, 1);
        Grid.SetColumn(addDictBtn, 2);
        dictRow.Children.Add(heardBox);
        dictRow.Children.Add(writtenBox);
        dictRow.Children.Add(addDictBtn);

        var triggerBox = UiKit.TextInput("Trigger (e.g. my email)");
        var expansionBox = UiKit.TextInput("Expansion (e.g. me@example.com)");
        var snippetStatus = UiKit.Text($"{notchData.Snippets.Count} snippet(s)", UiTextStyle.Caption);
        var addSnippetBtn = SettingsUi.SmallButton("Add", null, AppIconKind.Check, primary: true);
        addSnippetBtn.Click += (_, _) =>
        {
            var trigger = (triggerBox.Text ?? "").Trim();
            var expansion = (expansionBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(trigger) || string.IsNullOrEmpty(expansion)) return;
            var latest = NotchTaskStore.Load();
            latest.Snippets[trigger] = expansion;
            NotchTaskStore.Save(latest);
            triggerBox.Text = "";
            expansionBox.Text = "";
            snippetStatus.Text = $"Added '{trigger}' ({latest.Snippets.Count} total)";
        };

        var snippetRow = new Grid { ColumnSpacing = UiTokens.Space2 };
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(triggerBox, 0);
        Grid.SetColumn(expansionBox, 1);
        Grid.SetColumn(addSnippetBtn, 2);
        snippetRow.Children.Add(triggerBox);
        snippetRow.Children.Add(expansionBox);
        snippetRow.Children.Add(addSnippetBtn);

        var latchToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = notchData.DoubleTapLatch,
            Foreground = UiKit.Brush("AppTextPrimaryBrush"),
        };
        latchToggle.Toggled += (_, _) =>
        {
            var latest = NotchTaskStore.Load();
            latest.DoubleTapLatch = latchToggle.IsOn;
            NotchTaskStore.Save(latest);
        };

        var probeStatus = UiKit.Text("Ready", UiTextStyle.Caption);
        probeStatus.VerticalAlignment = VerticalAlignment.Center;
        var testMicBtn = SettingsUi.SmallButton("Test Microphone", null, AppIconKind.Mic);
        testMicBtn.Click += async (_, _) =>
        {
            testMicBtn.IsEnabled = false;
            probeStatus.Text = "Probing...";
            try
            {
                using var mic = new StreamingMicCapture();
                if (!await mic.StartAsync())
                {
                    probeStatus.Text = "Silent (Muted or Blocked)";
                    return;
                }
                await Task.Delay(350);
                var peak = mic.PeakLevel;
                mic.Stop();
                probeStatus.Text = peak >= 0.02
                    ? "OK"
                    : peak >= 0.002
                        ? "Quiet"
                        : "Silent (Muted or Blocked)";
            }
            catch
            {
                probeStatus.Text = "Silent (Muted or Blocked)";
            }
            finally
            {
                testMicBtn.IsEnabled = true;
            }
        };

        var probeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { testMicBtn, probeStatus },
        };

        return SettingsUi.Card(
            "Notch & Dictation Power-Ups",
            "Quick-add personal dictionary corrections, voice snippets, double-tap PTT latch, and a fast mic check.",
            UiKit.Field("Personal Dictionary", dictRow),
            dictStatus,
            SettingsUi.Divider(),
            UiKit.Field("Snippets", snippetRow),
            snippetStatus,
            SettingsUi.Divider(),
            SettingsUi.Row("Double-Tap PTT Latch", "Double-tap push-to-talk to latch hands-free recording.", latchToggle, AppIconKind.Mic),
            SettingsUi.Divider(),
            SettingsUi.Row("Microphone Probe", "350 ms input level check.", probeRow, AppIconKind.Waveform));
    }

    private UIElement CreateToggleSetting(string label, string propertyName, string? description = null)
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

    private UIElement BuildNotchPowerUpsSection()
    {
        var notchData = NotchTaskStore.Load();

        var heardBox = UiKit.TextInput("Heard (e.g. vox click)");
        var writtenBox = UiKit.TextInput("Written (e.g. VoxClick)");
        var dictStatus = UiKit.Text($"{notchData.PersonalDictionary.Count} dictionary entry(ies)", UiTextStyle.Caption);
        var addDictBtn = SettingsUi.SmallButton("Add", null, AppIconKind.Check, primary: true);
        addDictBtn.Click += (_, _) =>
        {
            var heard = (heardBox.Text ?? "").Trim();
            var written = (writtenBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(heard) || string.IsNullOrEmpty(written)) return;
            var latest = NotchTaskStore.Load();
            latest.PersonalDictionary[heard] = written;
            NotchTaskStore.Save(latest);
            heardBox.Text = "";
            writtenBox.Text = "";
            dictStatus.Text = $"Added '{heard}' -> '{written}' ({latest.PersonalDictionary.Count} total)";
        };

        var dictRow = new Grid { ColumnSpacing = UiTokens.Space2 };
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(heardBox, 0);
        Grid.SetColumn(writtenBox, 1);
        Grid.SetColumn(addDictBtn, 2);
        dictRow.Children.Add(heardBox);
        dictRow.Children.Add(writtenBox);
        dictRow.Children.Add(addDictBtn);

        var triggerBox = UiKit.TextInput("Trigger (e.g. my email)");
        var expansionBox = UiKit.TextInput("Expansion (e.g. me@example.com)");
        var snippetStatus = UiKit.Text($"{notchData.Snippets.Count} snippet(s)", UiTextStyle.Caption);
        var addSnippetBtn = SettingsUi.SmallButton("Add", null, AppIconKind.Check, primary: true);
        addSnippetBtn.Click += (_, _) =>
        {
            var trigger = (triggerBox.Text ?? "").Trim();
            var expansion = (expansionBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(trigger) || string.IsNullOrEmpty(expansion)) return;
            var latest = NotchTaskStore.Load();
            latest.Snippets[trigger] = expansion;
            NotchTaskStore.Save(latest);
            triggerBox.Text = "";
            expansionBox.Text = "";
            snippetStatus.Text = $"Added '{trigger}' ({latest.Snippets.Count} total)";
        };

        var snippetRow = new Grid { ColumnSpacing = UiTokens.Space2 };
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(triggerBox, 0);
        Grid.SetColumn(expansionBox, 1);
        Grid.SetColumn(addSnippetBtn, 2);
        snippetRow.Children.Add(triggerBox);
        snippetRow.Children.Add(expansionBox);
        snippetRow.Children.Add(addSnippetBtn);

        var latchToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = notchData.DoubleTapLatch,
            Foreground = UiKit.Brush("AppTextPrimaryBrush"),
        };
        latchToggle.Toggled += (_, _) =>
        {
            var latest = NotchTaskStore.Load();
            latest.DoubleTapLatch = latchToggle.IsOn;
            NotchTaskStore.Save(latest);
        };

        var probeStatus = UiKit.Text("Ready", UiTextStyle.Caption);
        probeStatus.VerticalAlignment = VerticalAlignment.Center;
        var testMicBtn = SettingsUi.SmallButton("Test Microphone", null, AppIconKind.Mic);
        testMicBtn.Click += async (_, _) =>
        {
            testMicBtn.IsEnabled = false;
            probeStatus.Text = "Probing...";
            try
            {
                using var mic = new StreamingMicCapture();
                if (!await mic.StartAsync())
                {
                    probeStatus.Text = "Silent (Muted or Blocked)";
                    return;
                }
                await Task.Delay(350);
                var peak = mic.PeakLevel;
                mic.Stop();
                probeStatus.Text = peak >= 0.02
                    ? "OK"
                    : peak >= 0.002
                        ? "Quiet"
                        : "Silent (Muted or Blocked)";
            }
            catch
            {
                probeStatus.Text = "Silent (Muted or Blocked)";
            }
            finally
            {
                testMicBtn.IsEnabled = true;
            }
        };

        var probeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { testMicBtn, probeStatus },
        };

        return SettingsUi.Card(
            "Notch & Dictation Power-Ups",
            "Quick-add personal dictionary corrections, voice snippets, double-tap PTT latch, and a fast mic check.",
            UiKit.Field("Personal Dictionary", dictRow),
            dictStatus,
            SettingsUi.Divider(),
            UiKit.Field("Snippets", snippetRow),
            snippetStatus,
            SettingsUi.Divider(),
            SettingsUi.Row("Double-Tap PTT Latch", "Double-tap push-to-talk to latch hands-free recording.", latchToggle, AppIconKind.Mic),
            SettingsUi.Divider(),
            SettingsUi.Row("Microphone Probe", "350 ms input level check.", probeRow, AppIconKind.Waveform));
    }

    private UIElement CreateToggleSetting(string label, string propertyName, string? description = null)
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
    private PrivacyBlackoutDashboard _dashboard = null!;

    public PrivacySettingsPage()
    {
        _state = App.Current.GetService<AppState>();
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        _dashboard = new PrivacyBlackoutDashboard(_state, () => XamlRoot);
        Loaded += (_, _) => _dashboard.SyncFromState();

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
            CreateToggleSetting("Blackout privacy mode (local-only, block network tools)", "Blackout", "Forces local model & speech, disables CloudSpeech, and blocks outbound network tools.", on => _dashboard.SyncFromState(on)),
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
            _dashboard.Root,
            captureSection,
            sharingSection,
            BuildSentAuditSection(),
            BuildMemorySection(),
            disclosureSection,
            BuildSupportBundleSection());
    }

    private static UIElement BuildSentAuditSection()
    {
        var statusBanner = UiKit.StatusBanner(out var statusText);
        statusBanner.Visibility = Visibility.Collapsed;

        var logText = UiKit.Text("", UiTextStyle.MonoSmall, wrap: true);
        var logContainer = new Border
        {
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Visibility = Visibility.Collapsed,
            Child = logText,
        };

        void LoadAuditLog()
        {
            try
            {
                var entries = ReadSanitizedSentLogLines();
                if (entries.Count == 0)
                {
                    logContainer.Visibility = Visibility.Collapsed;
                    logText.Text = string.Empty;
                    UiKit.SetStatusBanner(
                        statusBanner,
                        statusText,
                        "No recent latency, engine, or lrclib network events found in startup-error.log.",
                        UiStatusTone.Neutral);
                    return;
                }

                logText.Text = string.Join(Environment.NewLine, entries);
                logContainer.Visibility = Visibility.Visible;
                UiKit.SetStatusBanner(
                    statusBanner,
                    statusText,
                    $"Showing {entries.Count} recent network {(entries.Count == 1 ? "event" : "events")} (timestamp · destination · fields).",
                    UiStatusTone.Success);
            }
            catch (Exception ex)
            {
                logContainer.Visibility = Visibility.Collapsed;
                UiKit.SetStatusBanner(
                    statusBanner,
                    statusText,
                    $"Could not read startup-error.log: {ex.Message}",
                    UiStatusTone.Error);
            }
        }

        var viewButton = SettingsUi.SmallButton("View Sent Log", LoadAuditLog, AppIconKind.History);
        var refreshButton = SettingsUi.SmallButton("Refresh", LoadAuditLog, AppIconKind.Refresh);
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
        };
        buttonRow.Children.Add(viewButton);
        buttonRow.Children.Add(refreshButton);

        return SettingsUi.Card(
            "What VoxClick Sent",
            "Outbound policy: VoxClick only sends active audio, transcripts, or screen context when you trigger an action, directly to your configured provider, speech engine, or LRCLIB. Local logs never store user text or API keys.",
            buttonRow,
            statusBanner,
            logContainer);
    }

    private static List<string> ReadSanitizedSentLogLines()
    {
        var logPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VoxClick",
            "startup-error.log");

        if (!System.IO.File.Exists(logPath))
        {
            return new List<string>();
        }

        var recentLines = new Queue<string>(1000);
        using (var fs = new System.IO.FileStream(
            logPath,
            System.IO.FileMode.Open,
            System.IO.FileAccess.Read,
            System.IO.FileShare.ReadWrite))
        using (var reader = new System.IO.StreamReader(fs))
        {
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (recentLines.Count >= 1000) recentLines.Dequeue();
                recentLines.Enqueue(line);
            }
        }

        var timestampRegex = new Regex(@"^(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})\s+(.*)$", RegexOptions.Compiled);
        var hostRegex = new Regex(@"(?:https?://|host=)([A-Za-z0-9.-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        var fieldRegex = new Regex(@"\b[A-Za-z_][A-Za-z0-9_]*=", RegexOptions.Compiled);

        var grouped = new List<(string Timestamp, string Header, string Body)>();
        string? curTs = null;
        string? curHeader = null;
        var curBody = new System.Text.StringBuilder();

        foreach (var raw in recentLines)
        {
            var m = timestampRegex.Match(raw);
            if (m.Success)
            {
                if (curTs != null)
                {
                    grouped.Add((curTs, curHeader ?? string.Empty, curBody.ToString()));
                }
                curTs = m.Groups[1].Value;
                curHeader = m.Groups[2].Value.Trim();
                curBody.Clear();
            }
            else if (curTs != null && !string.IsNullOrWhiteSpace(raw))
            {
                if (curBody.Length > 0) curBody.Append(' ');
                curBody.Append(raw.Trim());
            }
        }
        if (curTs != null)
        {
            grouped.Add((curTs, curHeader ?? string.Empty, curBody.ToString()));
        }

        var results = new List<string>();
        for (var i = grouped.Count - 1; i >= 0 && results.Count < 15; i--)
        {
            var (ts, header, body) = grouped[i];
            var combined = string.IsNullOrEmpty(body) ? header : $"{header} {body}";
            var hasLatency = combined.Contains("latency", StringComparison.OrdinalIgnoreCase);
            var hasEngine = combined.Contains("engine", StringComparison.OrdinalIgnoreCase);
            var hasLrclib = combined.Contains("lrclib", StringComparison.OrdinalIgnoreCase);
            if (!hasLatency && !hasEngine && !hasLrclib) continue;

            var hostMatch = hostRegex.Match(combined);
            var destination = hostMatch.Success
                ? hostMatch.Groups[1].Value.ToLowerInvariant()
                : hasLrclib
                    ? "lrclib"
                    : hasLatency
                        ? "latency"
                        : "engine";

            var fieldCount = fieldRegex.Matches(combined).Count;
            if (fieldCount == 0 && !combined.Contains("(redacted", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(body))
            {
                fieldCount = 1;
            }

            results.Add($"{ts}  ·  {destination}  ·  {fieldCount} {(fieldCount == 1 ? "field" : "fields")}");
        }

        return results;
    }

    private UIElement BuildSupportBundleSection()
    {
        var statusBanner = UiKit.StatusBanner(out var statusText);
        statusBanner.Visibility = Visibility.Collapsed;

        var exportButton = UiKit.SecondaryButton("Export Support Bundle", () =>
        {
            try
            {
                var notch = NotchTaskStore.Load();
                var dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "VoxClick");
                System.IO.Directory.CreateDirectory(dir);
                var bundlePath = System.IO.Path.Combine(dir, "support-bundle.json");

                var payload = new
                {
                    timestampUtc = DateTime.UtcNow.ToString("o"),
                    appVersion = typeof(SettingsWindow).Assembly.GetName().Version?.ToString() ?? "unknown",
                    osVersion = Environment.OSVersion.VersionString,
                    architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
                    activeMode = _state?.Mode.ToString() ?? notch.CoreMode,
                    provider = _state?.Provider ?? "",
                    model = _state?.Model ?? "",
                    dictationStyle = notch.DictationStyle,
                    totalDictatedWords = notch.TotalDictatedWords,
                };

                var json = System.Text.Json.JsonSerializer.Serialize(
                    payload,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                System.IO.File.WriteAllText(bundlePath, json);

                statusBanner.Visibility = Visibility.Visible;
                UiKit.SetStatusBanner(statusBanner, statusText, $"Saved to {bundlePath}", UiStatusTone.Success);

                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "explorer.exe", $"/select,\"{bundlePath}\"")
                    { UseShellExecute = true });
                }
                catch { }
            }
            catch (Exception ex)
            {
                statusBanner.Visibility = Visibility.Visible;
                UiKit.SetStatusBanner(statusBanner, statusText, $"Export failed: {ex.Message}", UiStatusTone.Error);
            }
        }, AppIconKind.Folder);
        exportButton.HorizontalAlignment = HorizontalAlignment.Left;

        return SettingsUi.Card(
            "Help & Support Bundle",
            "Export a text-free diagnostic summary (version, OS, architecture, mode, provider, model, dictation style, and word count). Zero chat text, zero audio, and zero screenshots.",
            exportButton,
            statusBanner);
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

    private UIElement BuildNotchPowerUpsSection()
    {
        var notchData = NotchTaskStore.Load();

        var heardBox = UiKit.TextInput("Heard (e.g. vox click)");
        var writtenBox = UiKit.TextInput("Written (e.g. VoxClick)");
        var dictStatus = UiKit.Text($"{notchData.PersonalDictionary.Count} dictionary entry(ies)", UiTextStyle.Caption);
        var addDictBtn = SettingsUi.SmallButton("Add", null, AppIconKind.Check, primary: true);
        addDictBtn.Click += (_, _) =>
        {
            var heard = (heardBox.Text ?? "").Trim();
            var written = (writtenBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(heard) || string.IsNullOrEmpty(written)) return;
            var latest = NotchTaskStore.Load();
            latest.PersonalDictionary[heard] = written;
            NotchTaskStore.Save(latest);
            heardBox.Text = "";
            writtenBox.Text = "";
            dictStatus.Text = $"Added '{heard}' -> '{written}' ({latest.PersonalDictionary.Count} total)";
        };

        var dictRow = new Grid { ColumnSpacing = UiTokens.Space2 };
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dictRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(heardBox, 0);
        Grid.SetColumn(writtenBox, 1);
        Grid.SetColumn(addDictBtn, 2);
        dictRow.Children.Add(heardBox);
        dictRow.Children.Add(writtenBox);
        dictRow.Children.Add(addDictBtn);

        var triggerBox = UiKit.TextInput("Trigger (e.g. my email)");
        var expansionBox = UiKit.TextInput("Expansion (e.g. me@example.com)");
        var snippetStatus = UiKit.Text($"{notchData.Snippets.Count} snippet(s)", UiTextStyle.Caption);
        var addSnippetBtn = SettingsUi.SmallButton("Add", null, AppIconKind.Check, primary: true);
        addSnippetBtn.Click += (_, _) =>
        {
            var trigger = (triggerBox.Text ?? "").Trim();
            var expansion = (expansionBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(trigger) || string.IsNullOrEmpty(expansion)) return;
            var latest = NotchTaskStore.Load();
            latest.Snippets[trigger] = expansion;
            NotchTaskStore.Save(latest);
            triggerBox.Text = "";
            expansionBox.Text = "";
            snippetStatus.Text = $"Added '{trigger}' ({latest.Snippets.Count} total)";
        };

        var snippetRow = new Grid { ColumnSpacing = UiTokens.Space2 };
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        snippetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(triggerBox, 0);
        Grid.SetColumn(expansionBox, 1);
        Grid.SetColumn(addSnippetBtn, 2);
        snippetRow.Children.Add(triggerBox);
        snippetRow.Children.Add(expansionBox);
        snippetRow.Children.Add(addSnippetBtn);

        var latchToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = notchData.DoubleTapLatch,
            Foreground = UiKit.Brush("AppTextPrimaryBrush"),
        };
        latchToggle.Toggled += (_, _) =>
        {
            var latest = NotchTaskStore.Load();
            latest.DoubleTapLatch = latchToggle.IsOn;
            NotchTaskStore.Save(latest);
        };

        var probeStatus = UiKit.Text("Ready", UiTextStyle.Caption);
        probeStatus.VerticalAlignment = VerticalAlignment.Center;
        var testMicBtn = SettingsUi.SmallButton("Test Microphone", null, AppIconKind.Mic);
        testMicBtn.Click += async (_, _) =>
        {
            testMicBtn.IsEnabled = false;
            probeStatus.Text = "Probing...";
            try
            {
                using var mic = new StreamingMicCapture();
                if (!await mic.StartAsync())
                {
                    probeStatus.Text = "Silent (Muted or Blocked)";
                    return;
                }
                await Task.Delay(350);
                var peak = mic.PeakLevel;
                mic.Stop();
                probeStatus.Text = peak >= 0.02
                    ? "OK"
                    : peak >= 0.002
                        ? "Quiet"
                        : "Silent (Muted or Blocked)";
            }
            catch
            {
                probeStatus.Text = "Silent (Muted or Blocked)";
            }
            finally
            {
                testMicBtn.IsEnabled = true;
            }
        };

        var probeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { testMicBtn, probeStatus },
        };

        return SettingsUi.Card(
            "Notch & Dictation Power-Ups",
            "Quick-add personal dictionary corrections, voice snippets, double-tap PTT latch, and a fast mic check.",
            UiKit.Field("Personal Dictionary", dictRow),
            dictStatus,
            SettingsUi.Divider(),
            UiKit.Field("Snippets", snippetRow),
            snippetStatus,
            SettingsUi.Divider(),
            SettingsUi.Row("Double-Tap PTT Latch", "Double-tap push-to-talk to latch hands-free recording.", latchToggle, AppIconKind.Mic),
            SettingsUi.Divider(),
            SettingsUi.Row("Microphone Probe", "350 ms input level check.", probeRow, AppIconKind.Waveform));
    }

    private UIElement CreateToggleSetting(string label, string propertyName, string? description = null, Action<bool>? onChanged = null)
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
        if (onChanged != null)
        {
            toggle.Toggled += (_, _) => onChanged(toggle.IsOn);
        }
        return SettingsUi.Row(label, description, toggle);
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
        SettingsUi.AttachEscRevert(brainBox, brainBox.Text);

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
        var envOverride = Environment.GetEnvironmentVariable("VOXCLICK_REALTIME_VISION");
        var rvNote = string.IsNullOrWhiteSpace(envOverride)
            ? "Uses a persistent Gemini Live WebSocket for Path A screen turns (falls back automatically on disconnect)."
            : $"Overridden by VOXCLICK_REALTIME_VISION={envOverride}.";
        var rvToggle = new ToggleSwitch
        {
            Header = "Persistent Live Vision fast-path",
            IsOn = App.Current.GetService<AppState>()?.FeatureRealtimeVision ?? false,
        };
        rvToggle.Toggled += (_, _) =>
        {
            if (App.Current.GetService<AppState>() is { } st) st.FeatureRealtimeVision = rvToggle.IsOn;
        };
        var liveSection = SettingsUi.Card(
            "Live Model",
            "Provider for Live mode (always-on voice + screen).",
            UiKit.Field("Live Provider", liveCombo),
            rvToggle,
            UiKit.Text(rvNote, UiTextStyle.Caption, wrap: true));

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
