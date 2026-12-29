using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using VoxClick.Windows.UI;
using Windows.UI.Notifications;
using Windows.Data.Xml.Dom;

namespace VoxClick.Windows;

public sealed class SystemTrayManager : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private AppState? _state;
    private IntPtr _hWnd;
    private readonly uint _trayIconId = 1;
    private bool _disposed = false;
    private WndProcDelegate? _wndProc;
    private PropertyChangedEventHandler? _stateChangedHandler;
    private int _talkKey;
    private int _stopKey;
    private Icon _iconIdle = null!;
    private Icon _iconActive = null!;
    private Icon _iconError = null!;
    private bool? _iconLightTaskbar;
    private bool _appearanceSubscribed;
    
    // Win32 constants
    private const uint WM_USER = 0x0400;
    private const uint WM_TRAYICON = WM_USER + 1;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_STATE = 0x00000008;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIIF_INFO = 0x00000001;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_HOTKEY = 0x0312;
    private const int HotkeyTalk = 1;
    private const int HotkeyOpen = 2;
    private const int HotkeyStop = 3;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int CS_HREDRAW = 0x0002;
    private const int CS_VREDRAW = 0x0001;
    private const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int CW_USEDEFAULT = unchecked((int)0x80000000);
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    public SystemTrayManager()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        EnsureIcons(force: true);
    }

    public void Initialize(AppState state)
    {
        _state = state;
        CreateHiddenWindow();
        AddTrayIcon();
        RegisterShortcuts();
        SubscribeToStateChanges();
        SubscribeAppearanceChanges();
    }

    private void SubscribeAppearanceChanges()
    {
        if (_appearanceSubscribed) return;
        _appearanceSubscribed = true;
        ThemeManager.ThemeChanged += OnThemeChanged;
        try
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        catch
        {
            // Static system events are unavailable in some non-interactive sessions.
        }
    }

    private void UnsubscribeAppearanceChanges()
    {
        if (!_appearanceSubscribed) return;
        _appearanceSubscribed = false;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        try
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
        catch
        {
            // Ignore teardown failures from system event plumbing.
        }
    }

    private void OnThemeChanged(object? sender, AppTheme theme)
    {
        _dispatcher.TryEnqueue(RefreshIconAppearance);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        _dispatcher.TryEnqueue(RefreshIconAppearance);
    }

    private void RefreshIconAppearance()
    {
        if (_disposed || _state == null || _hWnd == IntPtr.Zero) return;
        EnsureIcons();
        UpdateTrayIcon();
    }

    private void EnsureIcons(bool force = false)
    {
        var lightTaskbar = AppIconArt.IsTaskbarLight();
        if (!force && _iconIdle != null && _iconLightTaskbar == lightTaskbar)
        {
            return;
        }

        DisposeIcons();
        _iconLightTaskbar = lightTaskbar;
        _iconIdle = AppIconArt.CreateTrayIcon(AppIconState.Idle, lightTaskbar);
        _iconActive = AppIconArt.CreateTrayIcon(AppIconState.Active, lightTaskbar);
        _iconError = AppIconArt.CreateTrayIcon(AppIconState.Error, lightTaskbar);
    }

    private void DisposeIcons()
    {
        _iconIdle?.Dispose();
        _iconActive?.Dispose();
        _iconError?.Dispose();
        _iconIdle = null!;
        _iconActive = null!;
        _iconError = null!;
        _iconLightTaskbar = null;
    }

    /// <summary>
    /// The talk key and the command box key, system-wide. Another app that
    /// already owns one keeps it; the user is told so rather than left
    /// wondering why nothing happens.
    /// </summary>
    private void RegisterShortcuts()
    {
        if (_state == null || _hWnd == IntPtr.Zero)
        {
            return;
        }

        // Clear old conflict notes first: a successful re-register (after the
        // user picks a new key) must not leave the previous warning behind.
        _state.TalkMovedNote = null;
        _state.OpenShortcutNote = null;
        _state.ShortcutNote = null;

        var talk = _state.Companion.Talk;
        _talkKey = VirtualKey(talk.Key);
        if (_talkKey == 0 || !RegisterHotKey(_hWnd, HotkeyTalk, Modifiers(talk.Modifiers) | MOD_NOREPEAT, (uint)_talkKey))
        {
            _talkKey = 0;
            _state.TalkMovedNote = $"{talk.Display} is taken by another app. Pick another talk key in Settings.";
        }

        var open = _state.WorkingOpenShortcut ?? _state.Companion.Open;
        if (open != null)
        {
            var key = VirtualKey(open.Key);
            if (key == 0 || !RegisterHotKey(_hWnd, HotkeyOpen, Modifiers(open.Modifiers) | MOD_NOREPEAT, (uint)key))
            {
                _state.OpenShortcutNote = $"{open.Display} is taken by another app. Pick another shortcut in Settings.";
            }
        }

        var stop = _state.Companion.Stop;
        _stopKey = 0;
        if (stop != null)
        {
            var key = VirtualKey(stop.Key);
            if (key == 0 || !RegisterHotKey(_hWnd, HotkeyStop, Modifiers(stop.Modifiers) | MOD_NOREPEAT, (uint)key))
            {
                _state.ShortcutNote = $"{stop.Display} is taken by another app. Pick another stop key in Settings.";
            }
            else
            {
                _stopKey = key;
            }
        }
    }

    private void UnregisterShortcuts()
    {
        if (_hWnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hWnd, HotkeyTalk);
            UnregisterHotKey(_hWnd, HotkeyOpen);
            UnregisterHotKey(_hWnd, HotkeyStop);
        }

        _talkKey = 0;
        _stopKey = 0;
    }

    /// <summary>Re-registers the global hotkeys after the user changes one.</summary>
    public void RefreshShortcuts()
    {
        if (_state == null || _hWnd == IntPtr.Zero)
        {
            return;
        }

        UnregisterShortcuts();
        RegisterShortcuts();
    }

    private static uint Modifiers(string modifiers)
    {
        uint flags = 0;
        foreach (var part in modifiers.Split('+', ',', ' '))
        {
            switch (part.Trim().ToLowerInvariant())
            {
                case "ctrl" or "control": flags |= MOD_CONTROL; break;
                case "alt" or "option": flags |= MOD_ALT; break;
                case "shift": flags |= MOD_SHIFT; break;
                case "win" or "meta" or "super": flags |= MOD_WIN; break;
            }
        }

        return flags;
    }

    private static int VirtualKey(string key)
    {
        var name = key.Trim();
        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            return char.IsLetterOrDigit(c) ? c : 0;
        }

        if (name.StartsWith("F", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name[1..], out var function)
            && function is >= 1 and <= 24)
        {
            return 0x6F + function;
        }

        return name.ToLowerInvariant() switch
        {
            "space" => 0x20,
            "return" or "enter" => 0x0D,
            "escape" or "esc" => 0x1B,
            "tab" => 0x09,
            "backspace" => 0x08,
            "delete" => 0x2E,
            _ => 0
        };
    }

    private void CreateHiddenWindow()
    {
        _wndProc = WndProc;
        
        var hInstance = GetModuleHandle(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            style = CS_HREDRAW | CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = "VoxClickTrayWindow",
            hCursor = LoadCursor(IntPtr.Zero, (IntPtr)32512), // IDC_ARROW
            hbrBackground = (IntPtr)5, // COLOR_WINDOW
        };

        RegisterClassEx(ref wc);

        _hWnd = CreateWindowEx(
            WS_EX_TOOLWINDOW,
            "VoxClickTrayWindow",
            "VoxClick Tray",
            0,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero
        );

        if (_hWnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create hidden window for tray icon");
        }
    }

    private void AddTrayIcon()
    {
        EnsureIcons();
        var nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hWnd,
            uID = _trayIconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _iconIdle.Handle,
            szTip = "VoxClick - Hold Ctrl+Space to talk"
        };

        Shell_NotifyIcon(NIM_ADD, ref nid);
    }

    private void UpdateTrayIcon()
    {
        if (_state == null || _hWnd == IntPtr.Zero) return;

        EnsureIcons();
        var activity = _state.MenuBarActivity;
        var icon = _state.StopNote != null
            ? _iconError
            : activity.IsActive ? _iconActive : _iconIdle;
        var tooltip = activity.IsActive 
            ? $"{_state.SendingText}. Hold {_state.Companion.Talk.Display} to talk."
            : $"VoxClick: hold {_state.Companion.Talk.Display} to talk. Not sending anything.";

        if (_state.StopNote != null)
        {
            tooltip = _state.StopNote;
        }

        var nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hWnd,
            uID = _trayIconId,
            uFlags = NIF_ICON | NIF_TIP,
            hIcon = icon.Handle,
            szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip
        };

        Shell_NotifyIcon(NIM_MODIFY, ref nid);
    }

    /// <summary>Shows a tray balloon for notices that arrive with no window open.</summary>
    public void ShowBalloon(string title, string message)
    {
        if (_hWnd == IntPtr.Zero) return;

        var nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hWnd,
            uID = _trayIconId,
            uFlags = NIF_INFO,
            szTip = "VoxClick",
            szInfo = message.Length > 255 ? message[..255] : message,
            szInfoTitle = title.Length > 63 ? title[..63] : title,
            uTimeout = 5000,
            dwInfoFlags = NIIF_INFO
        };

        Shell_NotifyIcon(NIM_MODIFY, ref nid);
    }

    private void SubscribeToStateChanges()
    {
        if (_state == null || _stateChangedHandler != null) return;

        _stateChangedHandler = (s, e) =>
        {
            if (_disposed) return;
            if (e.PropertyName is nameof(AppState.Status) or nameof(AppState.Label) or nameof(AppState.Listening) or nameof(AppState.Live) or nameof(AppState.StopNote))
            {
                _dispatcher.TryEnqueue(UpdateTrayIcon);
            }
            else if (e.PropertyName is nameof(AppState.Companion) or nameof(AppState.WorkingOpenShortcut))
            {
                if (_dispatcher.HasThreadAccess)
                {
                    RefreshShortcuts();
                }
                else
                {
                    _dispatcher.TryEnqueue(RefreshShortcuts);
                }
            }
        };
        _state.PropertyChanged += _stateChangedHandler;
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_HOTKEY)
        {
            var id = (int)wParam.ToInt64();
            if (id == HotkeyTalk)
            {
                _dispatcher.TryEnqueue(BeginTalk);
            }
            else if (id == HotkeyOpen)
            {
                _dispatcher.TryEnqueue(ShowCommandBox);
            }
            else if (id == HotkeyStop)
            {
                _dispatcher.TryEnqueue(StopEverything);
            }

            return IntPtr.Zero;
        }

        if (msg == WM_TRAYICON)
        {
            var mouseMsg = (uint)lParam.ToInt64();
            
            if (mouseMsg == WM_LBUTTONUP)
            {
                _dispatcher.TryEnqueue(() => ShowCommandBox());
            }
            else if (mouseMsg == WM_RBUTTONUP)
            {
                _dispatcher.TryEnqueue(() => ShowContextMenu());
            }
            return IntPtr.Zero;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowCommandBox()
    {
        if (_disposed || _state == null) return;
        if (UI.StudioWindow.HasWebBundle())
        {
            var notch = UI.NotchWebWindow.EnsureShown(_state);
            notch.SetOpen(true);
            return;
        }
        var app = App.Current as App;
        app?.GetOrCreateWindow("commandBox", () => new CommandBoxWindow(_state));
    }

    /// <summary>The extra stop key: silence speech, end listening and stop the session.</summary>
    private void StopEverything()
    {
        if (_disposed || _state == null) return;
        _state.StopListening();
        _state.StopSpeaking();
        _state.StopSession();
    }

    /// <summary>
    /// Holding the talk key is the whole gesture, and a hotkey only reports the
    /// press, so the release is watched on the key itself.
    /// </summary>
    private void BeginTalk()
    {
        if (_disposed || _state == null) return;
        var app = App.Current as App;
        var win = app?.GetOrCreateWindow("commandBox", () => new CommandBoxWindow(_state)) as CommandBoxWindow;
        win?.StartLocalVoice();
    }

    private void ShowContextMenu()
    {
        if (_disposed || _state == null || _hWnd == IntPtr.Zero) return;
        // Get cursor position
        GetCursorPos(out POINT pt);
        
        // Create a popup menu
        var menu = CreatePopupMenu();
        
        // Add menu items
        AppendMenu(menu, MF_STRING, 1001, Loc.Get("tray.open"));
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, 1004, Loc.Get("tray.today"));
        AppendMenu(menu, MF_STRING, 1005, Loc.Get("tray.apps"));
        AppendMenu(menu, MF_STRING, 1006, "System Check");
        AppendMenu(menu, MF_STRING, 1007, "Export Support Bundle");
        AppendMenu(menu, MF_STRING, 1002, Loc.Get("tray.settings"));
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, 1003, Loc.Get("tray.quit"));

        // Show menu and take the choice from the return value
        SetForegroundWindow(_hWnd);
        var command = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | TPM_LEFTALIGN, pt.x, pt.y, 0, _hWnd, IntPtr.Zero);
        DestroyMenu(menu);

        switch (command)
        {
            case 1001:
                ShowCommandBox();
                break;
            case 1004:
                ShowToday();
                break;
            case 1005:
                ShowApps();
                break;
            case 1006:
                _ = RunSystemCheckAsync();
                break;
            case 1007:
                _ = ExportSupportBundleAsync();
                break;
            case 1002:
                ShowSettings();
                break;
            case 1003:
                Quit();
                break;
        }
    }

    private async System.Threading.Tasks.Task RunSystemCheckAsync()
    {
        if (_disposed || _state == null) return;
        try
        {
            var items = await SystemCheckService.RunAsync(_state);
            var lines = new System.Text.StringBuilder();
            foreach (var item in items)
            {
                lines.AppendLine($"{(item.Ok ? "OK" : "FAIL")}  {item.Name}: {item.Detail}");
            }
            _state.Overlay?.ShowAnswer($"System Check\n{lines.ToString().TrimEnd()}", spoken: false);
        }
        catch (Exception ex)
        {
            StartupLog.Write("tray:system-check", ex);
            _state.Overlay?.ShowAnswer($"System check failed: {ex.Message}", spoken: false);
        }
    }

    private async System.Threading.Tasks.Task ExportSupportBundleAsync()
    {
        if (_state == null) return;
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dest = System.IO.Path.Combine(desktop, "voxclick-support.zip");
        try
        {
            var result = await BrainCli.RunAsync("privacy", "support-bundle", "--out", dest, "--json");
            var ok = result != null && result.ExitCode == 0 && System.IO.File.Exists(dest);
            _state.Overlay?.ShowAnswer(
                ok ? $"Support bundle saved to {dest}" : (string.IsNullOrWhiteSpace(result?.Stderr) ? "Could not export support bundle." : result.Stderr),
                spoken: false);
        }
        catch (Exception ex)
        {
            _state.Overlay?.ShowAnswer($"Support bundle export failed: {ex.Message}", spoken: false);
        }
    }

    private void ShowSettings()
    {
        var app = App.Current as App;
        app?.GetOrCreateWindow("settings", () => new SettingsWindow(_state!));
    }

    private void ShowToday()
    {
        var app = App.Current as App;
        app?.GetOrCreateWindow("today", () => new UI.TodayWindow(_state!));
    }

    private void ShowApps()
    {
        var app = App.Current as App;
        app?.GetOrCreateWindow("apps", () => new UI.AppCatalogWindow());
    }

    private void Quit()
    {
        _state?.Shutdown();
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnsubscribeAppearanceChanges();

        if (_state != null && _stateChangedHandler != null)
        {
            _state.PropertyChanged -= _stateChangedHandler;
            _stateChangedHandler = null;
        }

        if (_dispatcher != null && !_dispatcher.HasThreadAccess)
        {
            if (!_dispatcher.TryEnqueue(CleanupNativeResources))
            {
                DisposeIcons();
            }
            return;
        }

        CleanupNativeResources();
    }

    private void CleanupNativeResources()
    {
        if (_hWnd != IntPtr.Zero)
        {
            UnregisterShortcuts();

            var nid = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hWnd,
                uID = _trayIconId
            };
            Shell_NotifyIcon(NIM_DELETE, ref nid);
            
            DestroyWindow(_hWnd);
            _hWnd = IntPtr.Zero;
        }

        DisposeIcons();

        if (_wndProc != null)
        {
            UnregisterClass("VoxClickTrayWindow", GetModuleHandle(null));
            _wndProc = null;
        }
    }

    // Win32 imports
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx([In] ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle,
        string lpClassName,
        string lpWindowName,
        int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, [In] ref NOTIFYICONDATA lpdata);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x00000002;
    private const uint TPM_BOTTOMALIGN = 0x00000020;
    private const uint TPM_LEFTALIGN = 0x00000000;
}