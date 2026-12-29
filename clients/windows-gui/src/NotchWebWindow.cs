using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using WinRT.Interop;

namespace VoxClick.Windows.UI;

/// <summary>
/// Transparent, borderless, top-center Dynamic Island Notch hosted in WebView2
/// rendering the real React + motion/react Cult UI + affectUI + GooeyInput Notch.
/// </summary>
public sealed class NotchWebWindow : Window
{
    private const string VirtualHost = "studio.voxclick.local";
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint WdaExcludeFromCapture = 0x00000011;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public static NotchWebWindow? Instance { get; private set; }

    private readonly AppState _state;
    private readonly WebView2 _webView = new();
    private AppWindow? _appWindow;
    private IntPtr _hwnd;
    private bool _ready;
    private int _curW = 340;
    private int _curH = 58;
    private int _resizeSeq;

    public NotchWebWindow(AppState state)
    {
        _state = state;
        Instance = this;

        Title = "VoxClick Notch";
        _webView.DefaultBackgroundColor = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);

        var root = new Grid
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0)),
        };
        root.Children.Add(_webView);
        Content = root;

        ConfigureNotchWindow();

        Closed += (_, _) =>
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            try { _webView.Close(); } catch { }
        };

        _ = InitializeAsync();
    }

    public static NotchWebWindow EnsureShown(AppState state)
    {
        if (Instance == null)
        {
            Instance = new NotchWebWindow(state);
        }
        try { Instance.Activate(); } catch { }
        return Instance;
    }

    private void ConfigureNotchWindow()
    {
        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.SetBorderAndTitleBar(false, false);
        }

        var exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        exStyle |= WsExToolWindow | WsExNoActivate;
        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(exStyle));
        try { SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture); } catch { }

        ResizeAndCenter(_curW, _curH);
    }

    private void ResizeAndCenter(int width, int height)
    {
        _curW = width;
        _curH = height;
        if (_appWindow == null) return;
        try
        {
            var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var x = area.X + Math.Max(0, (area.Width - width) / 2);
            var y = area.Y + 4;
            _appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
        catch { }
    }

    private static string ResolveDistFolder()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "web-studio"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "web", "dist")),
            @"D:\freefall\VoxClick\clients\web\dist",
        };
        foreach (var dir in candidates)
        {
            try
            {
                if (File.Exists(Path.Combine(dir, "index.html"))) return dir;
            }
            catch { }
        }
        return "";
    }

    private async Task InitializeAsync()
    {
        try
        {
            await _webView.EnsureCoreWebView2Async();
            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += OnWebMessageReceived;

            var distDir = ResolveDistFolder();
            if (!string.IsNullOrEmpty(distDir))
            {
                core.SetVirtualHostNameToFolderMapping(
                    VirtualHost,
                    distDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                _webView.Source = new Uri($"https://{VirtualHost}/index.html?view=notch");
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write("notch-webview", ex);
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            var action = root.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            switch (action)
            {
                case "notch_ready":
                    _ready = true;
                    PushHostState();
                    break;

                case "notch_resize":
                {
                    var isOpen = root.TryGetProperty("open", out var o) && o.GetBoolean();
                    var isExpanded = root.TryGetProperty("expanded", out var ex) && ex.GetBoolean();
                    var hasDecision = root.TryGetProperty("hasDecision", out var d) && d.GetBoolean();
                    var sideOpen = root.TryGetProperty("sideOpen", out var so) && so.GetBoolean();
                    var seq = ++_resizeSeq;

                    if (isOpen && isExpanded)
                    {
                        ResizeAndCenter(820, 560);
                    }
                    else if (isOpen)
                    {
                        ResizeAndCenter(580, sideOpen ? 480 : 420);
                    }
                    else if (hasDecision)
                    {
                        ResizeAndCenter(450, 220);
                    }
                    else
                    {
                        // Delay shrinking the transparent host window so the collapse spring finishes smoothly without clipping.
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(280).ConfigureAwait(false);
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                if (seq == _resizeSeq) ResizeAndCenter(340, 58);
                            });
                        });
                    }
                    break;
                }

                case "fetch_briefing":
                    _ = FetchCliAndDispatchAsync("briefing", "briefing");
                    break;

                case "fetch_continuity":
                    _ = FetchCliAndDispatchAsync("continuity", "memory", "continuity");
                    break;

                case "set_exec_mode":
                {
                    var m = root.TryGetProperty("mode", out var mv) ? mv.GetString() ?? "Drive" : "Drive";
                    var mapped = m.ToLowerInvariant() switch
                    {
                        "dry run" => InputMode.DryRun,
                        "background" => InputMode.Background,
                        "guide" => InputMode.Guide,
                        _ => InputMode.Drive,
                    };
                    DispatcherQueue.TryEnqueue(() => _state.SelectMode(mapped));
                    break;
                }

                case "open_studio":
                    DispatcherQueue.TryEnqueue(() => StudioWindow.EnsureShown(_state));
                    break;

                case "submit_prompt":
                {
                    var text = root.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    var mode = root.TryGetProperty("mode", out var m) ? m.GetString() ?? "Command" : "Command";
                    if (string.IsNullOrWhiteSpace(text)) break;
                    var isExplicitJob = string.Equals(mode, "Job", StringComparison.OrdinalIgnoreCase)
                        || text.StartsWith("/job ", StringComparison.OrdinalIgnoreCase)
                        || text.StartsWith("job:", StringComparison.OrdinalIgnoreCase);
                    var allowAutoAgent = !string.Equals(mode, "Dry run", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(mode, "Guide", StringComparison.OrdinalIgnoreCase);

                    if (isExplicitJob || (allowAutoAgent && LooksLikeAutonomousAgentTask(text)))
                    {
                        var cleanGoal = text.StartsWith("/job ", StringComparison.OrdinalIgnoreCase)
                            ? text[5..].Trim()
                            : (text.StartsWith("job:", StringComparison.OrdinalIgnoreCase) ? text[4..].Trim() : text.Trim());
                        PushPhase("Spawning autonomous agent…");
                        _state.RunAutonomousJobAsync(cleanGoal);
                    }
                    else
                    {
                        DispatcherQueue.TryEnqueue(() => _state.Ask(text));
                    }
                    break;
                }

                case "update_setting":
                {
                    var key = root.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "";
                    if (key == "blackout" && root.TryGetProperty("value", out var bv))
                        _state.Blackout = bv.GetBoolean();
                    else if (key == "voiceOn" && root.TryGetProperty("value", out var vv))
                        _state.VoiceOn = vv.GetBoolean();
                    else if (key == "voiceStyle" && root.TryGetProperty("value", out var sv))
                        _state.VoiceStyle = sv.GetString() ?? "";
                    PushHostState();
                    StudioWindow.Instance?.PushHostState();
                    break;
                }

                case "open_native_settings":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (Microsoft.UI.Xaml.Application.Current is App app)
                            app.GetOrCreateWindow("settings", () => new SettingsWindow(_state));
                    });
                    break;

                case "open_artifact":
                {
                    var path = root.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
                    {
                        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
                    }
                    break;
                }

                case "refresh_jobs":
                    PushHostState();
                    break;

                case "ask_screen":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        try { _ = new AreaSnipOverlay((_, _) => { }); } catch { }
                    });
                    break;

                case "toggle_voice":
                    DispatcherQueue.TryEnqueue(() => _state.VoiceOn = !_state.VoiceOn);
                    PushHostState();
                    break;

                case "media_play_pause":
                    SendMediaKey(0xB3);
                    break;

                case "media_next":
                    SendMediaKey(0xB0);
                    break;
            }
        }
        catch { }
    }

    private static void SendMediaKey(byte vk)
    {
        try
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 2, UIntPtr.Zero);
        }
        catch { }
    }

    public void PushHostState()
    {
        var jobs = new List<object>();
        try
        {
            var jobsDir = Path.Combine(AppPaths.DataDirectory, "jobs");
            if (Directory.Exists(jobsDir))
            {
                foreach (var dir in new DirectoryInfo(jobsDir).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Take(8))
                {
                    var report = Path.Combine(dir.FullName, "report.md");
                    jobs.Add(new
                    {
                        id = dir.Name,
                        title = dir.Name,
                        status = File.Exists(report) ? "done" : "active",
                        updatedAt = dir.LastWriteTime.ToString("g"),
                        reportPath = File.Exists(report) ? report : "",
                        folderPath = dir.FullName,
                    });
                }
            }
        }
        catch { }

        DispatchEvent(new
        {
            type = "state",
            payload = new
            {
                blackout = _state.Blackout,
                voiceOn = _state.VoiceOn,
                voiceStyle = _state.VoiceStyle ?? "",
                captureMode = _state.CaptureMode ?? "default",
                smartRouter = true,
                coreMode = "Command",
                activeApp = "Desktop",
                jobs,
            },
        });
    }

    public void SetOpen(bool open) =>
        DispatchEvent(new { open });

    public void PushResultCard(JsonElement data)
    {
        string answer = "";
        var artifacts = new List<string>();
        try
        {
            if (data.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String)
                answer = a.GetString() ?? "";
            if (data.TryGetProperty("artifacts", out var art) && art.ValueKind == JsonValueKind.Array)
                foreach (var it in art.EnumerateArray())
                {
                    var s = it.ValueKind == JsonValueKind.String ? it.GetString() : it.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) artifacts.Add(s!);
                }
        }
        catch { }

        DispatchEvent(new { type = "result", answer, artifacts });
        PushHostState();
    }

    private async Task FetchCliAndDispatchAsync(string eventType, params string[] cliArgs)
    {
        try
        {
            var res = await BrainCli.RunAsync(cliArgs).ConfigureAwait(false);
            var text = res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout)
                ? res.Stdout.Trim()
                : (string.IsNullOrWhiteSpace(res.Stderr) ? "No data available." : res.Stderr.Trim());
            DispatchEvent(new { type = eventType, text });
        }
        catch (Exception ex)
        {
            DispatchEvent(new { type = eventType, text = ex.Message });
        }
    }

    private static readonly System.Text.RegularExpressions.Regex AutoAgentRegex = new(
        @"\b(?:excel|xlsx|csv|spreadsheet|pdf\s+report|word\s+doc|docx|generate\s+report|create\s+(?:a\s+)?report|export\s+(?:to|as)|research|investigate|deep\s+dive|compile\s+(?:a\s+)?list|find\s+top\s+\d+|gather\s+info|compare\s+.*\s+and\s+)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static bool LooksLikeAutonomousAgentTask(string text) =>
        !string.IsNullOrWhiteSpace(text) && AutoAgentRegex.IsMatch(text);

    public void PushPhase(string phase, bool done = false) =>
        DispatchEvent(new { type = "phase", phase, done });

    public void PushTool(string id, string name, string summary, string status) =>
        DispatchEvent(new { type = "tool", id, name, summary, status });

    public void PushMessage(string role, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            DispatchEvent(new { type = "message", role, text });
    }

    private void DispatchEvent(object payload)
    {
        if (!_ready) return;
        var json = JsonSerializer.Serialize(payload);
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                if (_webView.CoreWebView2 != null)
                {
                    await _webView.CoreWebView2.ExecuteScriptAsync($"window.__voxclickDispatch && window.__voxclickDispatch({json});");
                }
            }
            catch { }
        });
    }
}
