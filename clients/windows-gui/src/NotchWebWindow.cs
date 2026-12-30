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
    private const int GwlStyle = -16;
    private const long WsBorder = 0x00800000;
    private const long WsThickFrame = 0x00040000;
    private const long WsCaption = 0x00C00000;
    private const int GwlExStyle = -20;
    private const long WsExWindowEdge = 0x00000100;
    private const long WsExClientEdge = 0x00000200;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExNoActivate = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public static NotchWebWindow? Instance { get; private set; }

    private readonly AppState _state;
    private readonly WebView2 _webView = new();
    private readonly WebHostBridge _bridge;
    private AppWindow? _appWindow;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _edgeTimer;
    private IntPtr _hwnd;
    private bool _ready;
    private bool _paintLogged;
    private readonly LatencyTrace _paintTrace;
    private int _curW = 340;
    private int _curH = 58;
    private int _resizeSeq;
    private readonly List<string> _pendingAttachments = new();
    private readonly object _attachmentGate = new();

    public NotchWebWindow(AppState state)
    {
        _state = state;
        Instance = this;
        _bridge = new WebHostBridge(state, DispatcherQueue, DispatchEvent);

        Title = "VoxClick Notch";
        SystemBackdrop = null;
        _webView.DefaultBackgroundColor = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);

        var root = new Grid
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0)),
        };
        root.Children.Add(_webView);
        Content = root;

        _paintTrace = LatencyTrace.Begin("notch-paint");
        ConfigureNotchWindow();
        Activated += (_, _) => { StripWindowEdges(); ApplyBorderlessPresenter(); };
        SizeChanged += (_, _) => StripWindowEdges();
        // WinUI re-applies WS_EX_WINDOWEDGE when the presenter refreshes after
        // show/activation, so keep the transparent edge-free style enforced.
        _edgeTimer = DispatcherQueue.CreateTimer();
        _edgeTimer.Interval = TimeSpan.FromMilliseconds(400);
        _edgeTimer.Tick += (_, _) => StripWindowEdges();
        _edgeTimer.Start();
        _state.ConfirmRequested += OnConfirmRequested;

        Closed += (_, _) =>
        {
            _edgeTimer?.Stop();
            _state.ConfirmRequested -= OnConfirmRequested;
            if (ReferenceEquals(Instance, this)) Instance = null;
            try { _webView.Close(); } catch { }
        };

        _ = InitializeAsync();
    }

    private void OnConfirmRequested(string id, string summary, double countdown)
    {
        DispatchEvent(new
        {
            type = "approval",
            id,
            title = "Approval needed",
            tool = "action",
            detail = summary,
            risk = "medium",
            countdown,
        });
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

        var style = GetWindowLongPtr(_hwnd, GwlStyle).ToInt64();
        style &= ~(WsBorder | WsThickFrame | WsCaption);
        SetWindowLongPtr(_hwnd, GwlStyle, new IntPtr(style));

        var exStyle = ComputeNotchExStyle(GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64(), interactive: false);
        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(exStyle));
        // WinUI's presenter enforces WS_BORDER / WS_EX_WINDOWEDGE; tell DWM not
        // to draw its 1px light frame or round the outer HWND corners.
        var noBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(_hwnd, 34, ref noBorder, sizeof(int));
        var noRound = 1; // DWMWCP_DONOTROUND
        DwmSetWindowAttribute(_hwnd, 33, ref noRound, sizeof(int));
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        CaptureExclusion.Apply(_hwnd);

        ResizeAndCenter(_curW, _curH);
    }

    internal static long ComputeNotchExStyle(long currentExStyle, bool interactive)
    {
        // Strip WinUI's raised/client edges: they draw a bright 1px white frame
        // around the transparent notch capsule on Windows 11.
        var style = (currentExStyle & ~(WsExWindowEdge | WsExClientEdge)) | WsExToolWindow;
        return interactive
            ? (style & ~WsExNoActivate)
            : (style | WsExNoActivate);
    }

    internal static RectInt32 ComputeNotchWindowBounds(
        int? requestedWidth,
        int? requestedHeight,
        RectInt32 workArea,
        bool isOpen,
        bool isExpanded,
        bool hasDecision,
        bool hasPeek,
        bool sideOpen,
        double dpiScale = 1.0)
    {
        int fallbackW;
        int fallbackH;
        if (isOpen && isExpanded)
        {
            fallbackW = 992;
            fallbackH = 580;
        }
        else if (isOpen)
        {
            fallbackW = 576;
            fallbackH = sideOpen ? 510 : 450;
        }
        else if (hasDecision)
        {
            fallbackW = 468;
            fallbackH = 260;
        }
        else if (hasPeek)
        {
            fallbackW = 450;
            fallbackH = 220;
        }
        else
        {
            fallbackW = 350;
            fallbackH = 56;
        }

        // ResizeObserver reports CSS pixels; AppWindow.MoveAndResize takes
        // physical pixels. Without the DPI conversion the WebView2 viewport is
        // 1/scale too small at 125%/150% and clips the island on both sides.
        var scale = Math.Clamp(dpiScale, 0.5, 3.0);
        const int shadowPadW = 32;
        const int shadowPadH = 20;
        var w = requestedWidth is > 100
            ? (int)Math.Ceiling(requestedWidth.Value * scale) + shadowPadW
            : (int)Math.Ceiling(fallbackW * scale);
        var h = requestedHeight is > 32
            ? (int)Math.Ceiling(requestedHeight.Value * scale) + shadowPadH
            : (int)Math.Ceiling(fallbackH * scale);

        w = Math.Clamp(w, 220, Math.Max(220, workArea.Width - 16));
        h = Math.Clamp(h, 48, Math.Max(48, workArea.Height - 16));

        var x = workArea.X + Math.Max(0, (workArea.Width - w) / 2);
        var y = workArea.Y + 4;
        return new RectInt32(x, y, w, h);
    }

    private double DpiScale => _hwnd == IntPtr.Zero ? 1.0 : GetDpiForWindow(_hwnd) / 96.0;

    private void ApplyBorderlessPresenter()
    {
        try
        {
            if (_appWindow?.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
            }
        }
        catch { }
    }

    private void StripWindowEdges()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var current = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
            var next = ComputeNotchExStyle(current, (current & WsExNoActivate) == 0);
            if (next != current)
            {
                SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(next));
            }
        }
        catch { }
    }

    private void SetInteractiveActivation(bool interactive)
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var current = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
            var wasInteractive = (current & WsExNoActivate) == 0;
            var next = ComputeNotchExStyle(current, interactive);
            if (next != current)
            {
                SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(next));
            }
            if (interactive && !wasInteractive)
            {
                Activate();
            }
        }
        catch { }
    }

    private void ResizeAndCenter(int width, int height)
    {
        _curW = width;
        _curH = height;
        if (_appWindow == null) return;
        try
        {
            var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var bounds = ComputeNotchWindowBounds(width, height, area, false, false, false, false, false, DpiScale);
            _appWindow.MoveAndResize(bounds);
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
            _paintTrace.Mark("webview");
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
                    if (!_paintLogged)
                    {
                        _paintLogged = true;
                        _paintTrace.Mark("notch-ready");
                        _paintTrace.Log("notch-paint");
                    }
                    PushHostState();
                    break;

                case "notch_resize":
                {
                    var isOpen = root.TryGetProperty("open", out var o) && o.GetBoolean();
                    var isExpanded = root.TryGetProperty("expanded", out var ex) && ex.GetBoolean();
                    var hasDecision = root.TryGetProperty("hasDecision", out var d) && d.GetBoolean();
                    var hasPeek = root.TryGetProperty("hasPeek", out var hp) && hp.GetBoolean();
                    var sideOpen = root.TryGetProperty("sideOpen", out var so) && so.GetBoolean();
                    int? reqW = root.TryGetProperty("width", out var wv) && wv.TryGetInt32(out var wi) ? wi : null;
                    int? reqH = root.TryGetProperty("height", out var hv) && hv.TryGetInt32(out var hi) ? hi : null;
                    var seq = ++_resizeSeq;

                    if (isOpen || hasDecision || hasPeek)
                    {
                        SetInteractiveActivation(isOpen || hasDecision);
                        if (_appWindow != null)
                        {
                            var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                            var bounds = ComputeNotchWindowBounds(reqW, reqH, area, isOpen, isExpanded, hasDecision, hasPeek, sideOpen, DpiScale);
                            _curW = bounds.Width;
                            _curH = bounds.Height;
                            _appWindow.MoveAndResize(bounds);
                        }
                    }
                    else
                    {
                        // Delay shrinking the transparent host window so the collapse spring finishes smoothly without clipping.
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(280).ConfigureAwait(false);
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                if (seq == _resizeSeq)
                                {
                                    SetInteractiveActivation(false);
                                    if (_appWindow != null)
                                    {
                                        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                                        var bounds = ComputeNotchWindowBounds(reqW, reqH, area, false, false, false, false, false, DpiScale);
                                        _curW = bounds.Width;
                                        _curH = bounds.Height;
                                        _appWindow.MoveAndResize(bounds);
                                    }
                                    else
                                    {
                                        ResizeAndCenter(340, 58);
                                    }
                                }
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
                    List<string>? attachments = null;
                    lock (_attachmentGate)
                    {
                        if (_pendingAttachments.Count > 0)
                        {
                            attachments = _pendingAttachments.ToList();
                            _pendingAttachments.Clear();
                        }
                    }
                    _ = _state.RoutePromptAsync(text, mode, attachments);
                    break;
                }

                case "attach_upload":
                {
                    var name = root.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    var data = root.TryGetProperty("dataBase64", out var ad) ? ad.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(data)) break;
                    var comma = data.IndexOf(',');
                    if (data.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0)
                        data = data[(comma + 1)..];
                    if (data.Length > 36_000_000) break;
                    try
                    {
                        var bytes = Convert.FromBase64String(data);
                        if (bytes.Length == 0 || bytes.Length > 25 * 1024 * 1024) break;
                        var safe = SanitizeFileName(Path.GetFileName(name));
                        if (string.IsNullOrWhiteSpace(safe)) safe = "attachment.bin";
                        var dir = Path.Combine(AppPaths.DataDirectory, "attachments");
                        Directory.CreateDirectory(dir);
                        var path = Path.Combine(dir, $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{safe}");
                        File.WriteAllBytes(path, bytes);
                        lock (_attachmentGate) { _pendingAttachments.Add(path); }
                        DispatchEvent(new { type = "attachment", name = safe, path });
                    }
                    catch { }
                    break;
                }

                case "attach_remove":
                {
                    var name = root.TryGetProperty("name", out var rn) ? rn.GetString() ?? "" : "";
                    var safe = SanitizeFileName(Path.GetFileName(name));
                    if (string.IsNullOrWhiteSpace(safe)) break;
                    lock (_attachmentGate)
                    {
                        var idx = _pendingAttachments.FindLastIndex(p => p.EndsWith(safe, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0)
                        {
                            try { File.Delete(_pendingAttachments[idx]); } catch { }
                            _pendingAttachments.RemoveAt(idx);
                        }
                    }
                    break;
                }

                case "attach_clear":
                {
                    lock (_attachmentGate)
                    {
                        foreach (var path in _pendingAttachments)
                        {
                            try { File.Delete(path); } catch { }
                        }
                        _pendingAttachments.Clear();
                    }
                    break;
                }

                case "job_pause":
                    _state.CancelActiveJob(pause: true);
                    break;

                case "job_stop":
                    _state.CancelActiveJob(pause: false);
                    break;

                case "job_resume":
                {
                    var id = root.TryGetProperty("id", out var jr) ? jr.GetString() ?? "" : "";
                    _state.ResumeAutonomousJob(id);
                    break;
                }

                case "play_cue":
                {
                    var cue = root.TryGetProperty("name", out var cn) ? cn.GetString() ?? "" : "";
                    if (cue is "listening" or "done" or "error" or "stopped" or "whoosh" or "tuck")
                        _state.PlayCue(cue);
                    break;
                }

                case "approval_respond":
                {
                    var id = root.TryGetProperty("id", out var ar) ? ar.GetString() ?? "" : "";
                    var decision = root.TryGetProperty("decision", out var dr) ? dr.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(id)) break;
                    var accept = !string.Equals(decision, "deny", StringComparison.OrdinalIgnoreCase);
                    var always = string.Equals(decision, "always", StringComparison.OrdinalIgnoreCase);
                    DispatcherQueue.TryEnqueue(() => _state.AnswerConfirm(id, accept, always));
                    DispatchEvent(new { type = "approval_resolved", id, decision = string.IsNullOrWhiteSpace(decision) ? (accept ? "allow" : "deny") : decision });
                    break;
                }

                case "decision_reply":
                {
                    var id = root.TryGetProperty("id", out var di) ? di.GetString() ?? "" : "";
                    var answer = root.TryGetProperty("answer", out var da) ? da.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(answer))
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!_state.SteerActiveJob(answer))
                            {
                                _state.Ask(answer);
                            }
                        });
                    }
                    if (!string.IsNullOrWhiteSpace(id))
                        DispatchEvent(new { type = "decision_resolved", id, answer });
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
                    var title = root.TryGetProperty("title", out var pt) ? pt.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
                    {
                        if (File.Exists(path))
                        {
                            _ = _bridge.ViewArtifactAsync(path, title);
                        }
                        else
                        {
                            try { Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true }); } catch { }
                        }
                    }
                    break;
                }

                case "refresh_jobs":
                    PushHostState();
                    break;

                case "ask_screen":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        try
                        {
                            _ = new AreaSnipOverlay((_, path) =>
                            {
                                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
                                var name = Path.GetFileName(path);
                                lock (_attachmentGate) { _pendingAttachments.Add(path); }
                                DispatcherQueue.TryEnqueue(() =>
                                {
                                    DispatchEvent(new { type = "attachment", name, path });
                                    SetOpen(true);
                                    SetInteractiveActivation(true);
                                });
                            });
                        }
                        catch { }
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

                default:
                    _bridge.TryHandleAction(action, root);
                    break;
            }
        }
        catch { }
    }

    private static string SanitizeFileName(string name)
    {
        var raw = (name ?? "").Trim();
        if (raw.Length == 0) return "";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Where(c => !invalid.Contains(c)).ToArray()).Trim('.', ' ');
        if (cleaned.Length == 0) return "";
        if (cleaned.Length > 80)
        {
            var ext = Path.GetExtension(cleaned);
            if (ext.Length > 12) ext = "";
            cleaned = cleaned[..(80 - ext.Length)] + ext;
        }
        return cleaned;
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

    public void PushHostState() => _bridge.PushHostState();

    public void SetOpen(bool open) =>
        DispatchEvent(new { open });

    public void PushResultCard(JsonElement data)
    {
        string answer = "";
        string status = "";
        string jobId = "";
        string title = "";
        string workspace = "";
        string report = "";
        var artifacts = new List<string>();
        var nextActions = new List<string>();
        JsonElement? waiting = null;
        try
        {
            if (data.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String)
                answer = a.GetString() ?? "";
            if (data.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String)
                status = s.GetString() ?? "";
            if (data.TryGetProperty("job_id", out var j) && j.ValueKind == JsonValueKind.String)
                jobId = j.GetString() ?? "";
            if (data.TryGetProperty("title", out var ti) && ti.ValueKind == JsonValueKind.String)
                title = ti.GetString() ?? "";
            if (data.TryGetProperty("workspace", out var w) && w.ValueKind == JsonValueKind.String)
                workspace = w.GetString() ?? "";
            if (data.TryGetProperty("report", out var rp) && rp.ValueKind == JsonValueKind.String)
                report = rp.GetString() ?? "";
            if (data.TryGetProperty("artifacts", out var art) && art.ValueKind == JsonValueKind.Array)
                foreach (var it in art.EnumerateArray())
                {
                    var str = it.ValueKind == JsonValueKind.String ? it.GetString() : it.ToString();
                    if (!string.IsNullOrWhiteSpace(str)) artifacts.Add(str!);
                }
            if (data.TryGetProperty("next_actions", out var na) && na.ValueKind == JsonValueKind.Array)
                foreach (var it in na.EnumerateArray())
                {
                    var str = it.ValueKind == JsonValueKind.String ? it.GetString() : it.ToString();
                    if (!string.IsNullOrWhiteSpace(str)) nextActions.Add(str!);
                }
            if (data.TryGetProperty("waiting", out var wt) && wt.ValueKind == JsonValueKind.Object)
                waiting = wt.Clone();
        }
        catch { }

        DispatchEvent(new
        {
            type = "result",
            answer,
            artifacts,
            nextActions,
            status,
            waiting,
            job_id = jobId,
            title,
            workspace,
            report,
        });
        PushHostState();
    }

    private async Task FetchCliAndDispatchAsync(string eventType, params string[] cliArgs)
    {
        try
        {
            var res = await BrainCli.RunAsync(cliArgs).ConfigureAwait(false);
            var text = res == null
                ? "Briefing unavailable — no local Python runner."
                : res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout)
                    ? res.Stdout.Trim()
                    : !string.IsNullOrWhiteSpace(res.Stderr)
                        ? res.Stderr.Trim()
                        : $"Briefing unavailable (exit {res.ExitCode}).";
            DispatchEvent(new { type = eventType, text });
        }
        catch (Exception ex)
        {
            DispatchEvent(new { type = eventType, text = ex.Message });
        }
    }

    public void PushPhase(string phase, bool done = false) =>
        DispatchEvent(new { type = "phase", phase, done });

    public void PushTool(string id, string name, string summary, string status) =>
        DispatchEvent(new { type = "tool", id, name, summary, status });

    public void PushMessage(string role, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            DispatchEvent(new { type = "message", role, text });
    }

    public void PushAnswer(string role, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var trimmed = text.Trim();
        DispatchEvent(new { type = "message", role, text = trimmed });
        DispatchEvent(new { type = "peek", kind = "answer", detail = trimmed });
    }

    public void DispatchRawJson(string json)
    {
        if (!_ready || string.IsNullOrWhiteSpace(json)) return;
        DispatchEventJson(json);
    }

    private void DispatchEvent(object payload) =>
        DispatchEventJson(JsonSerializer.Serialize(payload));

    private void DispatchEventJson(string json)
    {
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
