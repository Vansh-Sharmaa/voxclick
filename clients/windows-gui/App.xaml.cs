using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using VoxClick.Windows.UI;

namespace VoxClick.Windows;

public sealed partial class App : Application
{
    private IServiceProvider? _services;
    private Dictionary<string, Window> _windows = new();

    public App()
    {
        this.InitializeComponent();
        UnhandledException += (s, e) => StartupLog.Write("unhandled", e.Exception);
    }

    public void Initialize(IServiceProvider services)
    {
        _services = services;
        ThemeManager.Initialize(services.GetService<SettingsManager>());
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // App is already running from Main, just ensure we have the main window
        // The main UI is the system tray, not a visible window
    }

    public Window? GetOrCreateWindow(string name, Func<Window> factory)
    {
        if (_windows.TryGetValue(name, out var existing) && existing.Content != null)
        {
            existing.BringToForeground();
            return existing;
        }

        var window = factory();
        // Applies the "Show VoxClick in screenshots" setting to the new window.
        CaptureExclusion.Apply(window);
        ThemeManager.RegisterWindow(window);
        _windows[name] = window;
        window.Closed += (s, e) => _windows.Remove(name);
        window.Activate();
        return window;
    }

    public void CloseWindow(string name)
    {
        if (_windows.TryGetValue(name, out var window))
        {
            window.Close();
            _windows.Remove(name);
        }
    }

    public void ParkWindow(string name)
    {
        if (_windows.TryGetValue(name, out var window))
        {
            window.HideWindow();
        }
    }

    public void RestoreWindow(string name)
    {
        if (_windows.TryGetValue(name, out var window))
        {
            try { window.ShowWindow(); } catch { }
            window.BringToForeground();
        }
    }

    public T? GetService<T>() where T : class
    {
        return _services?.GetService<T>();
    }

    public IntPtr WindowHandle(string name)
    {
        if (_windows.TryGetValue(name, out var window))
        {
            try { return WinRT.Interop.WindowNative.GetWindowHandle(window); } catch { }
        }

        return IntPtr.Zero;
    }
}