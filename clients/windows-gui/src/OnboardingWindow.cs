using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VoxClick.Windows.UI;

public sealed partial class OnboardingWindow : Window
{
    private const int WindowWidthDip = 560;
    private const int WindowHeightDip = 720;

    private readonly AppState _state;
    private Frame _frame = null!;
    private int _currentStep = 0;
    private readonly string[] _steps = { "welcome", "aboutyou", "permissions", "models", "voice", "shortcuts", "disclosure", "done" };

    private Button _backButton = null!;
    private Button _skipButton = null!;
    private Button _nextButton = null!;
    private TextBlock _stepLabel = null!;
    private MascotFace _companionFace = null!;
    private TextBlock _companionHint = null!;
    private readonly List<Border> _stepDots = new();
    private readonly List<Border> _stepLines = new();
    private readonly List<TextBlock> _stepNumbers = new();
    private EventHandler<AppTheme>? _themeHandler;
    private bool _hasPlayedHeroReveal;

    public OnboardingWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        SetupWindow();
        HookThemeChanges();
    }

    private void InitializeComponent()
    {
        Title = Loc.Get("onboarding.title");
        _stepDots.Clear();
        _stepLines.Clear();
        _stepNumbers.Clear();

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

        // Progress rail: numbered monochrome dots that mirror the active step.
        var progressPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 10),
        };
        for (int i = 0; i < _steps.Length; i++)
        {
            var number = UiKit.Text((i + 1).ToString(), UiTextStyle.MonoSmall);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            number.VerticalAlignment = VerticalAlignment.Center;
            number.TextAlignment = TextAlignment.Center;
            number.FontSize = 11;

            var dot = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Child = number,
            };
            _stepDots.Add(dot);
            _stepNumbers.Add(number);
            progressPanel.Children.Add(dot);

            if (i < _steps.Length - 1)
            {
                var line = new Border
                {
                    Width = 18,
                    Height = 2,
                    CornerRadius = new CornerRadius(1),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _stepLines.Add(line);
                progressPanel.Children.Add(line);
            }
        }
        var headerStack = new StackPanel { Spacing = 8 };
        headerStack.Children.Add(progressPanel);

        // Live companion header: Nixi reacts to each step and guides what comes next.
        _companionFace = new MascotFace(0.95);
        _companionFace.Update(HudState.Answer, 0, 0, false, voiceStyle: _state.VoiceStyle);
        _companionHint = UiKit.Text("Hi! Let's get you set up in under a minute.", UiTextStyle.Caption, wrap: true);
        _companionHint.VerticalAlignment = VerticalAlignment.Center;

        var facePill = new Border
        {
            Width = 42,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 14, 14, 16)),
            Child = _companionFace.Root,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var companionBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        companionBar.Children.Add(facePill);
        companionBar.Children.Add(_companionHint);
        var companionCard = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusPill),
            Padding = new Thickness(10, 6, 14, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(16, 0, 16, 6),
            Child = companionBar,
        };
        headerStack.Children.Add(companionCard);

        Grid.SetRow(headerStack, 0);
        root.Children.Add(headerStack);

        _frame = new Frame { Background = UiKit.Brush("AppCanvasBrush") };
        Grid.SetRow(_frame, 1);
        root.Children.Add(_frame);

        // Footer navigation: Back on the left, step count in the middle, Skip + Continue on the right.
        _backButton = UiKit.SecondaryButton(Loc.Get("common.back"), () => GoBack());
        _backButton.IsEnabled = false;

        _stepLabel = UiKit.Text(Loc.Get("onboarding.welcome"), UiTextStyle.Caption);
        _stepLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _stepLabel.VerticalAlignment = VerticalAlignment.Center;

        _skipButton = UiKit.SecondaryButton("Skip for now", () => GoNext());
        _skipButton.Visibility = Visibility.Collapsed;

        _nextButton = UiKit.PrimaryButton(Loc.Get("common.continue"), () => GoNext());

        var rightButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        rightButtons.Children.Add(_skipButton);
        rightButtons.Children.Add(_nextButton);

        var navGrid = new Grid
        {
            Padding = new Thickness(22, 12, 22, 16),
            ColumnSpacing = UiTokens.Space3,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(_backButton, 0);
        Grid.SetColumn(_stepLabel, 1);
        Grid.SetColumn(rightButtons, 2);
        navGrid.Children.Add(_backButton);
        navGrid.Children.Add(_stepLabel);
        navGrid.Children.Add(rightButtons);

        var navFooter = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = navGrid,
        };
        Grid.SetRow(navFooter, 2);
        root.Children.Add(navFooter);

        UiKit.ApplyControlResources(root);
        Content = root;

        _frame.Content = new WelcomeStepPage(animateReveal: !_hasPlayedHeroReveal);
        _hasPlayedHeroReveal = true;
        UpdateProgressIndicators(0);
    }

    private void SetupWindow()
    {
        UiKit.ConfigureWindow(
            this,
            Loc.Get("onboarding.title"),
            WindowWidthDip,
            WindowHeightDip,
            resizable: false,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);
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
            // If the user closes without completing, Onboarded stays false.
        };
    }

    private void RebuildForTheme()
    {
        var step = _currentStep;
        InitializeComponent();
        ThemeManager.ApplyToWindow(this);
        NavigateToStep(step);
    }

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
        _stepLabel.Text = Loc.Format("onboarding.step", step + 1, _steps.Length);
        SetNextLabel(Loc.Get(step == _steps.Length - 1 ? "common.finish" : "common.continue"));
        bool canSkip = step is 1 or 3 or 4 or 5;
        _skipButton.Visibility = canSkip ? Visibility.Visible : Visibility.Collapsed;

        var (hudState, hint, heart) = step switch
        {
            0 => (HudState.Answer, "Hi! Let's get you set up in under a minute.", false),
            1 => (HudState.Thinking, "Tell me a bit about you — or skip for now.", false),
            2 => (HudState.Listening, "Next: quick mic & screen permissions.", false),
            3 => (HudState.Thinking, "Pick your AI model, or start free with Demo/Local.", false),
            4 => (HudState.Listening, "Choose how I listen and speak back to you.", false),
            5 => (HudState.Listening, "Try your talk shortcut right now, or skip.", false),
            6 => (HudState.Answer, "Choose Standard or 100% offline Blackout privacy.", false),
            _ => (HudState.Done, "All set! Press Ctrl+Space anytime to talk.", true),
        };
        _companionFace?.Update(hudState, step, 0.35, false, heart: heart, voiceStyle: _state.VoiceStyle);
        if (_companionHint != null) _companionHint.Text = hint;

        Page page = step switch
        {
            0 => new WelcomeStepPage(),
            1 => new AboutYouStepPage(),
            2 => new PermissionsStepPage(),
            3 => new ModelsStepPage(),
            4 => new VoiceStepPage(),
            5 => new ShortcutsStepPage(),
            6 => new DisclosureStepPage(),
            7 => new DoneStepPage(),
            _ => new WelcomeStepPage()
        };

        // The pages are built in code, so the XAML type provider does not know
        // them and Frame.Navigate would have to activate them by reflection.
        _frame.Content = page;
        UpdateProgressIndicators(step);
    }

    private void SetNextLabel(string label)
    {
        if (_nextButton.Content is TextBlock block)
        {
            block.Text = label;
        }
        else
        {
            _nextButton.Content = label;
        }
    }

    private void UpdateProgressIndicators(int activeStep)
    {
        var accent = UiKit.Brush("AppAccentBrush");
        var accentText = UiKit.Brush("AppAccentTextBrush");
        var raised = UiKit.Brush("AppSurfaceRaisedBrush");
        var sunken = UiKit.Brush("AppSurfaceSunkenBrush");
        var strong = UiKit.Brush("AppBorderStrongBrush");
        var subtle = UiKit.Brush("AppBorderSubtleBrush");
        var primary = UiKit.Brush("AppTextPrimaryBrush");
        var muted = UiKit.Brush("AppTextMutedBrush");

        for (int i = 0; i < _stepDots.Count; i++)
        {
            var dot = _stepDots[i];
            if (i == activeStep)
            {
                dot.Background = accent;
                dot.BorderBrush = accent;
                _stepNumbers[i].Foreground = accentText;
            }
            else if (i < activeStep)
            {
                dot.Background = raised;
                dot.BorderBrush = strong;
                _stepNumbers[i].Foreground = primary;
            }
            else
            {
                dot.Background = sunken;
                dot.BorderBrush = subtle;
                _stepNumbers[i].Foreground = muted;
            }
        }

        for (int i = 0; i < _stepLines.Count; i++)
        {
            _stepLines[i].Background = i < activeStep ? accent : subtle;
        }
    }

    private void CompleteOnboarding()
    {
        _state.Onboarded = true;
        _state.Reconnect();
        Close();
    }
}

internal static class OnboardingUi
{
    public static ScrollViewer Page(params UIElement[] children)
    {
        var stack = new StackPanel
        {
            Spacing = 18,
            Width = 440,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        foreach (var child in children)
        {
            if (child != null) stack.Children.Add(child);
        }

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(28, 18, 28, 20),
            Background = UiKit.Brush("AppCanvasBrush"),
            Content = stack,
        };
        UiKit.ApplyControlResources(scroll);
        return scroll;
    }

    public static StackPanel Header(string title, string subtitle)
    {
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(UiKit.Text(title, UiTextStyle.Title));
        stack.Children.Add(UiKit.Text(subtitle, UiTextStyle.Secondary, wrap: true));
        return stack;
    }

    public static Border Card(string? title, params UIElement[] children)
    {
        return SettingsUi.Card(title ?? "", null, children);
    }

    public static Border BulletRow(string text, AppIconKind icon = AppIconKind.Check)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var glyph = AppIcons.Create(icon, 15, UiKit.Brush("AppTextSecondaryBrush"));
        glyph.VerticalAlignment = VerticalAlignment.Top;
        glyph.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetColumn(glyph, 0);
        var label = UiKit.Text(text, UiTextStyle.Body, wrap: true);
        Grid.SetColumn(label, 1);
        grid.Children.Add(glyph);
        grid.Children.Add(label);
        return new Border { Child = grid };
    }

    public static ToggleSwitch Toggle(bool isOn, string? onContent = null, string? offContent = null)
    {
        return new ToggleSwitch
        {
            OnContent = onContent ?? Loc.Get("common.on"),
            OffContent = offContent ?? Loc.Get("common.off"),
            IsOn = isOn,
            Foreground = UiKit.Brush("AppTextPrimaryBrush"),
        };
    }

    public static StackPanel ToggleBlock(string title, string? description, ToggleSwitch toggle)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(UiKit.Text(title, UiTextStyle.BodyStrong, wrap: true));
        if (!string.IsNullOrWhiteSpace(description))
        {
            stack.Children.Add(UiKit.Text(description!, UiTextStyle.Meta, wrap: true));
        }
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(toggle);
        return stack;
    }
}

// Step Pages
public sealed partial class WelcomeStepPage : Page
{
    private const double RevealDurationMs = 420.0;
    private const uint SpiGetClientAreaAnimation = 0x1042;

    private readonly bool _animateReveal;
    private Grid? _heroContainer;
    private StackPanel? _headline;
    private Border? _lightLine;
    private ScaleTransform? _headlineScale;
    private ScaleTransform? _lineScale;
    private EventHandler<object>? _renderHandler;
    private long _revealStartTimestamp;

    public WelcomeStepPage(bool animateReveal = false)
    {
        _animateReveal = animateReveal;
        InitializeComponent();
        if (_animateReveal)
        {
            Loaded += OnPageLoaded;
            Unloaded += OnPageUnloaded;
        }
    }

    private void InitializeComponent()
    {
        var headline = new StackPanel { Spacing = 10 };
        headline.Children.Add(UiKit.IconBadge(AppIconKind.Mark, 56, accent: true, radius: 16));
        headline.Children.Add(UiKit.Text(Loc.Get("onboarding.welcomeHeadline"), UiTextStyle.Title));
        headline.Children.Add(UiKit.Text(
            Loc.Get("onboarding.welcomeSubtitle"),
            UiTextStyle.Secondary,
            wrap: true));

        UIElement heroElement = headline;
        if (_animateReveal && AreOsAnimationsEnabled())
        {
            _headlineScale = new ScaleTransform { ScaleX = 0.08, ScaleY = 1.0 };
            headline.RenderTransformOrigin = new global::Windows.Foundation.Point(0.5, 0.5);
            headline.RenderTransform = _headlineScale;
            headline.Opacity = 0.0;
            _headline = headline;

            _lineScale = new ScaleTransform { ScaleX = 0.04, ScaleY = 1.0 };
            _lightLine = new Border
            {
                Height = 2,
                CornerRadius = new CornerRadius(1),
                Background = UiKit.Brush("AppAccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 27, 0, 0),
                Opacity = 1.0,
                RenderTransformOrigin = new global::Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = _lineScale,
            };

            _heroContainer = new Grid();
            _heroContainer.Children.Add(headline);
            _heroContainer.Children.Add(_lightLine);
            heroElement = _heroContainer;
        }

        var bullets = new StackPanel { Spacing = 10 };
        bullets.Children.Add(OnboardingUi.BulletRow(Loc.Get("onboarding.bulletStream"), AppIconKind.Screen));
        bullets.Children.Add(OnboardingUi.BulletRow(Loc.Get("onboarding.bulletActs"), AppIconKind.Waveform));
        bullets.Children.Add(OnboardingUi.BulletRow(Loc.Get("onboarding.bulletModels"), AppIconKind.Sliders));
        bullets.Children.Add(OnboardingUi.BulletRow(Loc.Get("onboarding.bulletBackground"), AppIconKind.Monitor));
        bullets.Children.Add(OnboardingUi.BulletRow(Loc.Get("onboarding.bulletStop"), AppIconKind.Stop));

        var card = OnboardingUi.Card(Loc.Get("onboarding.whatDoes"), bullets);

        Content = OnboardingUi.Page(heroElement, card);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (_headline == null || _headlineScale == null || _lightLine == null || _lineScale == null)
        {
            return;
        }
        if (_renderHandler != null) return;

        _revealStartTimestamp = Stopwatch.GetTimestamp();
        _renderHandler = OnRevealTick;
        CompositionTarget.Rendering += _renderHandler;
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        StopReveal();
    }

    private void OnRevealTick(object? sender, object e)
    {
        if (_headline == null || _headlineScale == null || _lightLine == null || _lineScale == null)
        {
            StopReveal();
            return;
        }

        var elapsedMs = (Stopwatch.GetTimestamp() - _revealStartTimestamp) * 1000.0 / Stopwatch.Frequency;
        var t = Math.Clamp(elapsedMs / RevealDurationMs, 0.0, 1.0);

        // Ease-out cubic for crisp horizontal expansion into the welcome header.
        var inv = 1.0 - t;
        var easeOut = 1.0 - (inv * inv * inv);

        _headlineScale.ScaleX = 0.08 + (0.92 * easeOut);
        _headline.Opacity = easeOut;

        // Thin horizontal light line shoots across first, then fades out cleanly.
        var lineExpand = Math.Clamp(t / 0.40, 0.0, 1.0);
        var lineInv = 1.0 - lineExpand;
        _lineScale.ScaleX = 0.04 + (0.96 * (1.0 - (lineInv * lineInv * lineInv)));
        _lightLine.Opacity = t <= 0.35 ? 1.0 : Math.Max(0.0, 1.0 - ((t - 0.35) / 0.65));

        if (t >= 1.0)
        {
            _headlineScale.ScaleX = 1.0;
            _headline.Opacity = 1.0;
            _lightLine.Opacity = 0.0;
            _lightLine.Visibility = Visibility.Collapsed;
            StopReveal();
        }
    }

    private void StopReveal()
    {
        if (_renderHandler != null)
        {
            try { CompositionTarget.Rendering -= _renderHandler; } catch { }
            _renderHandler = null;
        }
    }

    private static bool AreOsAnimationsEnabled()
    {
        try
        {
            return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) ? enabled : true;
        }
        catch
        {
            return true;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);
}

public sealed partial class AboutYouStepPage : Page
{
    public AboutYouStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var state = App.Current.GetService<AppState>();

        var nameBox = new TextBox { PlaceholderText = "Your name (e.g. Sam)" };
        nameBox.Text = state?.UserName ?? "";
        nameBox.TextChanged += (_, _) => { if (state != null) state.UserName = nameBox.Text; };

        var customAddressBox = new TextBox { PlaceholderText = "Custom title (e.g. Captain)" };
        customAddressBox.Visibility = Visibility.Collapsed;
        customAddressBox.TextChanged += (_, _) =>
        {
            if (state != null && customAddressBox.Visibility == Visibility.Visible)
                state.UserAddressAs = customAddressBox.Text;
        };

        var addressChoices = new[] { "By name", "Sir", "Ma'am", "Boss", "Custom" };
        var addressCombo = new ComboBox { MinWidth = 220 };
        foreach (var c in addressChoices) addressCombo.Items.Add(c);
        var curAddr = state?.UserAddressAs ?? "";
        var addrIdx = Array.FindIndex(addressChoices, x => string.Equals(x, curAddr, StringComparison.OrdinalIgnoreCase));
        if (addrIdx >= 0) addressCombo.SelectedIndex = addrIdx;
        else if (!string.IsNullOrWhiteSpace(curAddr))
        {
            addressCombo.SelectedIndex = 4;
            customAddressBox.Text = curAddr;
            customAddressBox.Visibility = Visibility.Visible;
        }
        else addressCombo.SelectedIndex = 0;

        addressCombo.SelectionChanged += (_, _) =>
        {
            if (state == null || addressCombo.SelectedIndex < 0) return;
            var picked = addressChoices[addressCombo.SelectedIndex];
            if (picked == "Custom")
            {
                customAddressBox.Visibility = Visibility.Visible;
                state.UserAddressAs = customAddressBox.Text;
            }
            else
            {
                customAddressBox.Visibility = Visibility.Collapsed;
                state.UserAddressAs = picked;
            }
        };

        var roleChoices = new[] { "", "Developer", "Student", "Creator", "Writer", "Everyday use" };
        var roleLabels = new[] { "Prefer not to say", "Developer", "Student", "Creator", "Writer", "Everyday use" };
        var roleCombo = new ComboBox { MinWidth = 220 };
        foreach (var r in roleLabels) roleCombo.Items.Add(r);
        var curRoleIdx = Array.FindIndex(roleChoices, x => string.Equals(x, state?.UserRole ?? "", StringComparison.OrdinalIgnoreCase));
        roleCombo.SelectedIndex = curRoleIdx >= 0 ? curRoleIdx : 0;
        roleCombo.SelectionChanged += (_, _) =>
        {
            if (state != null && roleCombo.SelectedIndex >= 0)
                state.UserRole = roleChoices[roleCombo.SelectedIndex];
        };

        var genderChoices = new[] { "", "He / Him", "She / Her", "They / Them" };
        var genderLabels = new[] { "Prefer not to say", "He / Him", "She / Her", "They / Them" };
        var genderCombo = new ComboBox { MinWidth = 220 };
        foreach (var g in genderLabels) genderCombo.Items.Add(g);
        var curGenderIdx = Array.FindIndex(genderChoices, x => string.Equals(x, state?.UserGender ?? "", StringComparison.OrdinalIgnoreCase));
        genderCombo.SelectedIndex = curGenderIdx >= 0 ? curGenderIdx : 0;
        genderCombo.SelectionChanged += (_, _) =>
        {
            if (state != null && genderCombo.SelectedIndex >= 0)
                state.UserGender = genderChoices[genderCombo.SelectedIndex];
        };

        var styleMap = new (string Id, string Label)[]
        {
            ("nixi", "Nixi (warm & friendly)"),
            ("conversation", "Conversation (natural)"),
            ("operator", "Operator (ultra-concise)"),
            ("calm", "Calm (steady)"),
            ("witty", "Witty (JARVIS-like)"),
        };
        var styleCombo = new ComboBox { MinWidth = 220 };
        foreach (var (_, label) in styleMap) styleCombo.Items.Add(label);
        var curStyle = state?.VoiceStyle ?? "nixi";
        var sIdx = Array.FindIndex(styleMap, x => string.Equals(x.Id, curStyle, StringComparison.OrdinalIgnoreCase));
        styleCombo.SelectedIndex = sIdx >= 0 ? sIdx : 0;
        styleCombo.SelectionChanged += (_, _) =>
        {
            if (state != null && styleCombo.SelectedIndex >= 0)
                state.VoiceStyle = styleMap[styleCombo.SelectedIndex].Id;
        };

        var hearHelloButton = UiKit.SecondaryButton("Hear Hello", () => state?.SpeakSampleGreeting());
        hearHelloButton.HorizontalAlignment = HorizontalAlignment.Left;

        Content = OnboardingUi.Page(
            OnboardingUi.Header("Nice to meet you", "Tell me what to call you and how you'd like me to sound. Everything stays on your PC — or skip anytime."),
            OnboardingUi.Card(
                "About You",
                UiKit.Field("Your name", nameBox),
                UiKit.Field("What should I call you?", addressCombo),
                customAddressBox,
                UiKit.Field("What do you use your PC for?", roleCombo),
                UiKit.Field("Pronouns (optional)", genderCombo)),
            OnboardingUi.Card(
                "Companion Personality",
                UiKit.Field("Voice & reply style", styleCombo),
                hearHelloButton));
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
        var rows = new StackPanel { Spacing = 12 };
        var permissions = new[]
        {
            (Loc.Get("onboarding.permScreen"), Loc.Get("onboarding.permScreenDesc"), AppIconKind.Screen),
            (Loc.Get("onboarding.permMic"), Loc.Get("onboarding.permMicDesc"), AppIconKind.Mic),
            (Loc.Get("onboarding.permInput"), Loc.Get("onboarding.permInputDesc"), AppIconKind.Keyboard),
        };

        foreach (var (name, desc, icon) in permissions)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var badge = UiKit.IconBadge(icon, 38);
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(UiKit.Text(name, UiTextStyle.BodyStrong));
            text.Children.Add(UiKit.Text(desc, UiTextStyle.Meta, wrap: true));
            Grid.SetColumn(badge, 0);
            Grid.SetColumn(text, 1);
            row.Children.Add(badge);
            row.Children.Add(text);
            rows.Children.Add(row);
        }

        var note = OnboardingUi.BulletRow(Loc.Get("onboarding.permissionsNote"), AppIconKind.Check);

        Content = OnboardingUi.Page(
            OnboardingUi.Header(Loc.Get("onboarding.permissions"), Loc.Get("onboarding.permissionsSubtitle")),
            OnboardingUi.Card(null, rows),
            note);
    }
}

public sealed partial class ModelsStepPage : Page
{
    private ComboBox _providerCombo = null!;
    private ComboBox _modelCombo = null!;
    private TextBox _keyBox = null!;
    private TextBlock _keyHint = null!;
    private Border _liteSuggestionCard = null!;
    private ToggleSwitch _liteToggle = null!;

    public ModelsStepPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        _keyHint = UiKit.Text("", UiTextStyle.Caption, wrap: true);

        _providerCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var providerNames = BrainLaunch.PlannerProviderNames.ToArray();
        if (providerNames.Length == 0) providerNames = new[] { "OpenRouter" };
        foreach (var provider in providerNames)
        {
            _providerCombo.Items.Add(provider);
        }
        UiKit.StyleSelect(_providerCombo);
        _providerCombo.SelectionChanged += ProviderCombo_SelectionChanged;

        _modelCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEditable = true,
        };
        UiKit.StyleSelect(_modelCombo);
        _modelCombo.SelectionChanged += (_, _) =>
        {
            if (_modelCombo.SelectedItem is string m && !string.IsNullOrWhiteSpace(m) &&
                App.Current.GetService<AppState>() is { } st)
            {
                st.Model = m.Trim();
            }
        };
        _modelCombo.LostFocus += (_, _) =>
        {
            var text = (_modelCombo.Text ?? string.Empty).Trim();
            if (text.Length > 0 && App.Current.GetService<AppState>() is { } st)
            {
                st.Model = text;
            }
        };

        _keyBox = UiKit.TextInput(Loc.Get("onboarding.apiKeyPlaceholder"));
        _keyBox.LostFocus += (_, _) => SaveEnteredApiKey();
        _keyBox.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter) SaveEnteredApiKey();
        };

        var providerCard = OnboardingUi.Card(
            null,
            UiKit.Field(Loc.Get("onboarding.fieldProvider"), _providerCombo),
            UiKit.Field(Loc.Get("onboarding.fieldModel"), _modelCombo),
            UiKit.Field(Loc.Get("onboarding.fieldApiKey"), _keyBox),
            _keyHint);

        var openCodeButton = UiKit.PrimaryButton(Loc.Get("onboarding.useOpenCode"), () => UseOpenCodeFree(), AppIconKind.Check);
        openCodeButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        openCodeButton.HorizontalContentAlignment = HorizontalAlignment.Left;

        var demoButton = UiKit.SecondaryButton(Loc.Get("onboarding.useDemo"), () => UseDemo(), AppIconKind.Play);
        demoButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        demoButton.HorizontalContentAlignment = HorizontalAlignment.Left;

        var chatGptButton = UiKit.SecondaryButton(Loc.Get("onboarding.useChatGpt"), () => UseChatGPT(), AppIconKind.Command);
        chatGptButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        chatGptButton.HorizontalContentAlignment = HorizontalAlignment.Left;

        var localButton = UiKit.SecondaryButton(Loc.Get("onboarding.useLocal"), () => UseLocal(), AppIconKind.Monitor);
        localButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        localButton.HorizontalContentAlignment = HorizontalAlignment.Left;

        var quickButtons = new StackPanel { Spacing = 8 };
        quickButtons.Children.Add(openCodeButton);
        quickButtons.Children.Add(demoButton);
        quickButtons.Children.Add(chatGptButton);
        quickButtons.Children.Add(localButton);

        _liteToggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            IsOn = App.Current.GetService<AppState>()?.LiteMode ?? false,
        };
        _liteToggle.Toggled += (_, _) =>
        {
            if (App.Current.GetService<AppState>() is { } st) st.LiteMode = _liteToggle.IsOn;
        };
        var liteHeader = UiKit.Text("Suggested for local models: Lite mode", UiTextStyle.BodyStrong);
        var liteDesc = UiKit.Text(
            "Keeps chat, reminders, memory, web tools, and dictation working while disabling screen capture, OCR, overlays, and app control.",
            UiTextStyle.Caption,
            wrap: true);
        var liteRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 12,
        };
        var liteText = new StackPanel { Spacing = 2, Children = { liteHeader, liteDesc } };
        Grid.SetColumn(liteText, 0);
        Grid.SetColumn(_liteToggle, 1);
        liteRow.Children.Add(liteText);
        liteRow.Children.Add(_liteToggle);
        _liteSuggestionCard = OnboardingUi.Card(null, liteRow);
        _liteSuggestionCard.Visibility = Visibility.Collapsed;

        Content = OnboardingUi.Page(
            OnboardingUi.Header(Loc.Get("onboarding.modelsTitle"), Loc.Get("onboarding.modelsSubtitle")),
            providerCard,
            _liteSuggestionCard,
            OnboardingUi.Card(Loc.Get("onboarding.noKeyTry"), quickButtons));
        UpdateKeyHint();
    }

    private void SaveEnteredApiKey()
    {
        var key = (_keyBox.Text ?? string.Empty).Trim();
        if (key.Length == 0) return;
        var state = App.Current.GetService<AppState>();
        if (state == null) return;
        var providerInfo = BrainLaunch.ProviderForName(state.Provider);
        if (providerInfo?.KeyAccount == null) return;
        if (CredentialManager.Write(providerInfo.KeyAccount, key))
        {
            state.ApplyKeyChange();
        }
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
        var models = BrainLaunch.ModelSuggestionsForProvider(provider).ToArray();
        if (models.Length > 0) return models;
        return provider switch
        {
            "Demo" => new[] { "demo" },
            "Local only" or "Local only (no key, no network)" => new[] { "local" },
            // Router/custom endpoints advertise their own ids: the model
            // box is editable, and Settings > Connection can discover them.
            _ => Array.Empty<string>(),
        };
    }

    private void UpdateKeyHint()
    {
        var state = App.Current.GetService<AppState>();
        if (state == null) return;

        var providerInfo = BrainLaunch.ProviderForName(state.Provider);
        if (providerInfo?.KeyAccount != null)
        {
            if (providerInfo.Name == "OpenCode Zen")
            {
                _keyHint.Text = "OpenCode Zen needs an OPENCODE_API_KEY for external clients; its free models only work inside the OpenCode app. Get a Go/paid key at opencode.ai, then paste it above.";
            }
            else
            {
                _keyHint.Text = Loc.Format("onboarding.keyNeeded", providerInfo.KeyAccount);
            }
        }
        else
        {
            _keyHint.Text = Loc.Format("onboarding.keyNotNeeded", providerInfo?.Name ?? Loc.Get("onboarding.thisProvider"));
        }

        var isLocalProvider = IsLocalProviderName(state.Provider);
        if (_liteSuggestionCard != null)
        {
            _liteSuggestionCard.Visibility = isLocalProvider ? Visibility.Visible : Visibility.Collapsed;
            _liteToggle.IsOn = state.LiteMode;
        }
    }

    private static bool IsLocalProviderName(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider)) return false;
        var p = provider.Trim().ToLowerInvariant();
        return p.Contains("ollama") || p.Contains("lm studio") || p.Contains("lmstudio")
            || p.Contains("vllm") || p.Contains("local");
    }

    private void UseDemo()
    {
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            var name = BrainLaunch.CanonicalProviderName("demo");
            var model = BrainLaunch.DefaultModelForProvider(name);
            state.Provider = name;
            state.Model = model;
            _providerCombo.SelectedItem = name;
            _modelCombo.ItemsSource = GetModelsForProvider(name);
            _modelCombo.SelectedItem = model;
            _keyBox.Text = "";
            UpdateKeyHint();
        }
    }

    private void UseChatGPT()
    {
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            var name = BrainLaunch.CanonicalProviderName("chatgpt");
            var model = BrainLaunch.DefaultModelForProvider(name);
            state.Provider = name;
            state.Model = model;
            _providerCombo.SelectedItem = name;
            _modelCombo.ItemsSource = GetModelsForProvider(name);
            _modelCombo.SelectedItem = model;
            _keyBox.Text = "";
            UpdateKeyHint();
        }
    }

    private void UseLocal()
    {
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            var name = BrainLaunch.CanonicalProviderName("ollama");
            var model = BrainLaunch.DefaultModelForProvider(name);
            state.Provider = name;
            state.Model = model;
            _providerCombo.SelectedItem = name;
            _modelCombo.ItemsSource = GetModelsForProvider(name);
            _modelCombo.SelectedItem = model;
            _keyBox.Text = "";
            UpdateKeyHint();
        }
    }

    private void UseOpenCodeFree()
    {
        var state = App.Current.GetService<AppState>();
        if (state != null)
        {
            var name = BrainLaunch.CanonicalProviderName("opencode");
            var model = BrainLaunch.DefaultModelForProvider(name);
            state.Provider = name;
            state.Model = model;
            _providerCombo.SelectedItem = name;
            _modelCombo.ItemsSource = GetModelsForProvider(name);
            _modelCombo.SelectedItem = model;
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
        var localToggle = OnboardingUi.Toggle(false, Loc.Get("onboarding.voiceLocal"), Loc.Get("onboarding.voiceCloud"));
        localToggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.VoiceLocal)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });

        var languageCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var language in new[] { "Auto", "English", "Spanish", "French", "German", "Portuguese", "Chinese", "Japanese", "Korean" })
        {
            languageCombo.Items.Add(language);
        }
        UiKit.StyleSelect(languageCombo);
        languageCombo.SelectedIndex = 0;
        languageCombo.SetBinding(ComboBox.SelectedItemProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.VoiceLanguage)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });

        var speakToggle = OnboardingUi.Toggle(false);
        speakToggle.SetBinding(ToggleSwitch.IsOnProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = App.Current.GetService<AppState>(),
            Path = new PropertyPath(nameof(AppState.VoiceOn)),
            Mode = Microsoft.UI.Xaml.Data.BindingMode.TwoWay
        });

        var card = OnboardingUi.Card(
            null,
            OnboardingUi.ToggleBlock(
                Loc.Get("onboarding.voicePrivate"),
                Loc.Get("onboarding.voicePrivateDesc"),
                localToggle),
            UiKit.Field(Loc.Get("onboarding.language"), languageCombo),
            SettingsUi.Divider(),
            SettingsUi.Row(Loc.Get("onboarding.speakReplies"), null, speakToggle, AppIconKind.Speaker));

        Content = OnboardingUi.Page(
            OnboardingUi.Header(Loc.Get("onboarding.voiceTitle"), Loc.Get("onboarding.voiceSubtitle")),
            card);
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

        var rows = new StackPanel { Spacing = 12 };
        rows.Children.Add(CreateShortcutRow(Loc.Get("onboarding.talkHold"), "Talk", state?.Companion.Talk.Display ?? "Ctrl+Space"));
        rows.Children.Add(SettingsUi.Divider());
        rows.Children.Add(CreateShortcutRow(Loc.Get("onboarding.openBox"), "Open", state?.Companion.Open?.Display ?? Loc.Get("common.none")));
        rows.Children.Add(SettingsUi.Divider());
        rows.Children.Add(CreateShortcutRow(Loc.Get("onboarding.stopKey"), "Stop", state?.Companion.Stop?.Display ?? Loc.Get("common.none")));

        var tryCardStatus = UiKit.Text(
            "Press " + (state?.Companion.Talk.Display ?? "Ctrl+Space") + " anytime, or click below to test a safe dry-run.",
            UiTextStyle.Caption,
            wrap: true);
        var tryButton = UiKit.SecondaryButton("Try Saying Hello (Dry-Run)", () =>
        {
            tryCardStatus.Text = "Listening & checking local voice pipeline... Ready! Spoken replies and dry-run actions work.";
            state?.SpeakSampleGreeting();
        });
        tryButton.HorizontalAlignment = HorizontalAlignment.Left;

        Content = OnboardingUi.Page(
            OnboardingUi.Header(Loc.Get("onboarding.shortcuts"), Loc.Get("onboarding.shortcutsSubtitle")),
            OnboardingUi.Card(null, rows),
            OnboardingUi.Card("Try It Live", tryCardStatus, tryButton),
            UiKit.Text(
                Loc.Get("onboarding.shortcutsNote"),
                UiTextStyle.Secondary,
                wrap: true));
    }

    private UIElement CreateShortcutRow(string label, string propertyName, string shortcut)
    {
        // A Grid with a star-sized label column: fixed widths used to add up
        // to more than the card's inner width and pushed the Change button
        // past the right edge, where it was clipped to "Char".
        var grid = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelText = UiKit.Text(label, UiTextStyle.Body, wrap: true);
        labelText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(labelText, 0);
        grid.Children.Add(labelText);

        var valueText = UiKit.Text(shortcut, UiTextStyle.Mono);
        valueText.FontSize = UiTokens.FontMeta;
        valueText.VerticalAlignment = VerticalAlignment.Center;
        valueText.HorizontalAlignment = HorizontalAlignment.Center;
        valueText.TextAlignment = TextAlignment.Center;
        _valueTexts[propertyName] = valueText;

        var valueBox = new Border
        {
            Width = 132,
            Height = 34,
            Background = UiKit.Brush("AppSurfaceSunkenBrush"),
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            Child = valueText,
        };
        Grid.SetColumn(valueBox, 1);
        grid.Children.Add(valueBox);

        var changeButton = SettingsUi.SmallButton(Loc.Get("common.change"));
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
        if (_valueTexts.TryGetValue("Open", out var open)) open.Text = state.Companion.Open?.Display ?? Loc.Get("common.none");
        if (_valueTexts.TryGetValue("Stop", out var stop)) stop.Text = state.Companion.Stop?.Display ?? Loc.Get("common.none");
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
        var state = App.Current.GetService<AppState>();
        var recipients = state?.GetRecipients(true) ?? new[] { "OpenRouter", "Google", "OpenAI" };

        var recipientsPanel = new StackPanel { Spacing = 8 };
        foreach (var r in recipients)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dot = new Border
            {
                Width = 5,
                Height = 5,
                CornerRadius = new CornerRadius(3),
                Background = UiKit.Brush("AppTextPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var name = UiKit.Text(r, UiTextStyle.Body, wrap: true);
            Grid.SetColumn(dot, 0);
            Grid.SetColumn(name, 1);
            row.Children.Add(dot);
            row.Children.Add(name);
            recipientsPanel.Children.Add(row);
        }

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(UiKit.Text(Loc.Get("onboarding.disclosureBody"), UiTextStyle.Body, wrap: true));
        body.Children.Add(recipientsPanel);
        body.Children.Add(UiKit.Text(Loc.Get("onboarding.disclosureChange"), UiTextStyle.Caption, wrap: true));

        var privacyModeRadio = new RadioButtons
        {
            ItemsSource = new[]
            {
                "Standard mode — use your selected cloud or local model",
                "Blackout mode — 100% offline/local only (blocks network tools)",
            },
            SelectedIndex = (state?.Blackout ?? false) ? 1 : 0,
        };
        privacyModeRadio.Foreground = UiKit.Brush("AppTextPrimaryBrush");
        privacyModeRadio.SelectionChanged += (_, _) =>
        {
            if (state != null) state.Blackout = privacyModeRadio.SelectedIndex == 1;
        };

        var acceptButton = UiKit.PrimaryButton(Loc.Get("onboarding.disclosureAccept"), () => AcceptDisclosure());
        acceptButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        acceptButton.HorizontalContentAlignment = HorizontalAlignment.Center;

        Content = OnboardingUi.Page(
            OnboardingUi.Header(Loc.Get("onboarding.disclosureTitle"), Loc.Get("onboarding.disclosureSubtitle")),
            OnboardingUi.Card("Privacy Mode", privacyModeRadio),
            OnboardingUi.Card(null, body),
            acceptButton);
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
        var header = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        var badge = UiKit.IconBadge(AppIconKind.Check, 64, accent: true, radius: 32);
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        header.Children.Add(badge);
        var title = UiKit.Text(Loc.Get("onboarding.doneTitle"), UiTextStyle.Title, wrap: true);
        title.TextAlignment = TextAlignment.Center;
        header.Children.Add(title);
        var subtitle = UiKit.Text(
            Loc.Get("onboarding.doneBody"),
            UiTextStyle.Secondary,
            wrap: true);
        subtitle.TextAlignment = TextAlignment.Center;
        header.Children.Add(subtitle);

        var examples = new StackPanel { Spacing = 8 };
        examples.Children.Add(UiKit.Text(Loc.Get("onboarding.trySaying"), UiTextStyle.BodyStrong));
        foreach (var phrase in new[] { "\"Open Notepad\"", "\"Type hello world\"", "\"Scroll down\"", "\"Click the search box\"" })
        {
            examples.Children.Add(UiKit.Text(phrase, UiTextStyle.Mono));
        }

        Content = OnboardingUi.Page(
            header,
            OnboardingUi.Card(null, examples));
    }
}
