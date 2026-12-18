using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace Freefall.Windows.UI;

/// <summary>
/// Applies the monochrome VoxClick theme to registered windows and exposes
/// palette brushes to programmatic UI. Theme switching updates each window's
/// root RequestedTheme and caption-button colors without recreating windows.
/// </summary>
public static class ThemeManager
{
    public const string SettingKey = "appearance";

    // All VoxClick surfaces now resolve tokens from the active theme; dark is
    // the default until the user chooses System or Light in Settings.
    public const ThemeMode DefaultMode = ThemeMode.Dark;

    private static readonly List<WeakReference<Window>> RegisteredWindows = new();
    private static readonly object Gate = new();
    private static ThemeMode _mode = DefaultMode;
    private static AppTheme _currentTheme = AppTheme.Dark;
    private static DispatcherQueue? _dispatcher;
    private static UISettings? _uiSettings;
    private static bool _systemEventsAttached;

    public static event EventHandler<AppTheme>? ThemeChanged;

    public static ThemeMode CurrentMode
    {
        get
        {
            lock (Gate) return _mode;
        }
    }

    public static AppTheme CurrentTheme
    {
        get
        {
            lock (Gate) return _currentTheme;
        }
    }

    public static AppTheme SystemTheme => IsSystemDark() ? AppTheme.Dark : AppTheme.Light;

    public static void Initialize(SettingsManager? settings = null)
    {
        try
        {
            _dispatcher = DispatcherQueue.GetForCurrentThread();
        }
        catch
        {
            _dispatcher = null;
        }

        var stored = settings?.Get(SettingKey, "");
        var mode = TryParseMode(stored, out var parsed) ? parsed : DefaultMode;
        var theme = Resolve(mode, IsSystemDark());

        lock (Gate)
        {
            _mode = mode;
            _currentTheme = theme;
        }

        AttachSystemThemeEvents();
    }

    public static bool TryParseMode(string? value, out ThemeMode mode)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            mode = DefaultMode;
            return false;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "system":
            case "auto":
                mode = ThemeMode.System;
                return true;
            case "light":
            case "white":
                mode = ThemeMode.Light;
                return true;
            case "dark":
            case "black":
                mode = ThemeMode.Dark;
                return true;
            default:
                mode = DefaultMode;
                return false;
        }
    }

    public static AppTheme Resolve(ThemeMode mode, bool systemIsDark)
    {
        return mode switch
        {
            ThemeMode.Light => AppTheme.Light,
            ThemeMode.Dark => AppTheme.Dark,
            _ => systemIsDark ? AppTheme.Dark : AppTheme.Light,
        };
    }

    public static void SetMode(ThemeMode mode, SettingsManager? settings = null)
    {
        var next = Resolve(mode, IsSystemDark());
        bool changed;
        lock (Gate)
        {
            _mode = mode;
            changed = _currentTheme != next;
            _currentTheme = next;
        }

        settings?.Set(SettingKey, mode.ToString());
        if (changed)
        {
            ApplyToRegisteredWindows();
            ThemeChanged?.Invoke(null, next);
        }
    }

    public static SolidColorBrush Brush(string key)
    {
        return new SolidColorBrush(ThemePalette.ColorFor(ThemePalette.For(CurrentTheme), key));
    }

    public static global::Windows.UI.Color Color(string key)
    {
        return ThemePalette.ColorFor(ThemePalette.For(CurrentTheme), key);
    }

    public static void RegisterWindow(Window window)
    {
        if (window == null) return;

        bool alreadyRegistered = false;
        lock (Gate)
        {
            for (var i = RegisteredWindows.Count - 1; i >= 0; i--)
            {
                if (!RegisteredWindows[i].TryGetTarget(out var existing))
                {
                    RegisteredWindows.RemoveAt(i);
                    continue;
                }

                if (ReferenceEquals(existing, window))
                {
                    alreadyRegistered = true;
                }
            }

            if (!alreadyRegistered)
            {
                RegisteredWindows.Add(new WeakReference<Window>(window));
            }
        }

        if (!alreadyRegistered)
        {
            AppIconArt.ApplyToWindow(window);
        }
        ApplyToWindow(window);
    }

    public static void ApplyToWindow(Window window)
    {
        if (window == null) return;
        var theme = CurrentTheme;

        try
        {
            if (window.Content is FrameworkElement root)
            {
                root.RequestedTheme = ToElementTheme(theme);
            }
        }
        catch
        {
            // A window that is closing may no longer have content.
        }

        ApplyWindowChrome(window, theme);
    }

    public static void ApplyToElement(FrameworkElement element)
    {
        if (element == null) return;
        element.RequestedTheme = ToElementTheme(CurrentTheme);
    }

    public static ElementTheme ToElementTheme(AppTheme theme) =>
        theme == AppTheme.Dark ? ElementTheme.Dark : ElementTheme.Light;

    public static void ApplyWindowChrome(Window window, AppTheme? themeOverride = null)
    {
        try
        {
            var titleBar = window.AppWindow?.TitleBar;
            if (titleBar == null) return;

            var colors = ThemePalette.For(themeOverride ?? CurrentTheme);
            var foreground = ThemePalette.ColorFor(colors, "AppTextPrimaryBrush");
            var inactive = ThemePalette.ColorFor(colors, "AppTextMutedBrush");
            var hover = ThemePalette.ColorFor(colors, "AppSurfaceHoverBrush");
            var pressed = ThemePalette.ColorFor(colors, "AppSurfaceRaisedBrush");

            titleBar.ButtonBackgroundColor = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);
            titleBar.ButtonInactiveBackgroundColor = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonInactiveForegroundColor = inactive;
            titleBar.ButtonHoverBackgroundColor = hover;
            titleBar.ButtonHoverForegroundColor = foreground;
            titleBar.ButtonPressedBackgroundColor = pressed;
            titleBar.ButtonPressedForegroundColor = foreground;
        }
        catch
        {
            // Custom title bars and freshly created windows may not expose a title bar yet.
        }
    }

    public static void ApplyToRegisteredWindows()
    {
        List<Window> windows = new();
        lock (Gate)
        {
            for (var i = RegisteredWindows.Count - 1; i >= 0; i--)
            {
                if (RegisteredWindows[i].TryGetTarget(out var window))
                {
                    windows.Add(window);
                }
                else
                {
                    RegisteredWindows.RemoveAt(i);
                }
            }
        }

        foreach (var window in windows)
        {
            ApplyToWindow(window);
        }
    }

    public static bool IsSystemDark()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                null);
            if (value is int i) return i == 0;
        }
        catch
        {
            // Fall through to UISettings.
        }

        try
        {
            var ui = _uiSettings ?? new UISettings();
            var bg = ui.GetColorValue(UIColorType.Background);
            return (bg.R + bg.G + bg.B) < 382;
        }
        catch
        {
            return true;
        }
    }

    private static void AttachSystemThemeEvents()
    {
        if (_systemEventsAttached) return;
        try
        {
            _uiSettings ??= new UISettings();
            _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;
            _systemEventsAttached = true;
        }
        catch
        {
            // System theme change notifications are optional; Resolve still works.
        }
    }

    private static void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        void Refresh()
        {
            if (CurrentMode != ThemeMode.System) return;
            var next = SystemTheme;
            bool changed;
            lock (Gate)
            {
                changed = _currentTheme != next;
                _currentTheme = next;
            }

            if (changed)
            {
                ApplyToRegisteredWindows();
                ThemeChanged?.Invoke(null, next);
            }
        }

        if (_dispatcher != null)
        {
            _dispatcher.TryEnqueue(Refresh);
        }
        else
        {
            Refresh();
        }
    }
}
