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

        Title = "VoxClick Notch";
        _webView.DefaultBackgroundColor = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);

        var root = new Grid
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0)),
        };
        root.Children.Add(_webView);
        Content = root;

        _paintTrace = LatencyTrace.Begin("notch-paint");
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
                        ResizeAndCenter(450, 260);
                    }
                    else if (hasPeek)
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
                    if (!string.IsNullOrWhiteSpace(id))
                        DispatchEvent(new { type = "approval_resolved", id, decision });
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
                    else if (key == "cuesOn" && root.TryGetProperty("value", out var cv))
                        _state.CuesOn = cv.GetBoolean();
                    else if (key == "autoCollapse" && root.TryGetProperty("value", out var acv))
                        _state.AutoCollapse = acv.GetBoolean();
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
                    var title = root.TryGetProperty("title", out var pt) ? pt.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
                    {
                        if (File.Exists(path) && StudioWindow.HasWebBundle())
                        {
                            StudioWindow.OpenArtifact(_state, path, string.IsNullOrWhiteSpace(title) ? null : title);
                        }
                        else
                        {
                            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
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

    public void PushHostState()
    {
        var jobs = new List<object>();
        try
        {
            var jobsDir = AppPaths.JobsDirectory;
            if (Directory.Exists(jobsDir))
            {
                foreach (var dir in new DirectoryInfo(jobsDir).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Take(8))
                {
                    var report = Path.Combine(dir.FullName, "report.md");
                    var waitingPath = Path.Combine(dir.FullName, "waiting.json");
                    var reportExists = File.Exists(report);
                    var waiting = File.Exists(waitingPath);
                    var status = waiting ? "waiting" : "active";
                    if (!waiting)
                    {
                        try
                        {
                            var eventsPath = Path.Combine(dir.FullName, "events.jsonl");
                            if (File.Exists(eventsPath))
                            {
                                var lastLine = File.ReadLines(eventsPath).LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
                                if (!string.IsNullOrWhiteSpace(lastLine))
                                {
                                    using var edoc = JsonDocument.Parse(lastLine);
                                    var er = edoc.RootElement;
                                    var etype = er.TryGetProperty("type", out var et) && et.ValueKind == JsonValueKind.String ? et.GetString() ?? "" : "";
                                    if (etype is "finalized" or "job_finished" or "job_failed" or "status")
                                    {
                                        var raw = er.TryGetProperty("status", out var es) && es.ValueKind == JsonValueKind.String ? es.GetString() ?? "" : "";
                                        status = raw switch
                                        {
                                            "completed" or "done" => "done",
                                            "waiting" => "waiting",
                                            "failed" or "error" => "failed",
                                            "cancelled" => "cancelled",
                                            "paused" => "paused",
                                            _ => etype == "job_failed" ? "failed" : "active",
                                        };
                                    }
                                }
                            }
                            if (status == "active" && reportExists)
                            {
                                var rtext = File.ReadAllText(report);
                                if (rtext.Contains("## Finalized · completed") || rtext.Contains("**Status**: `completed`"))
                                    status = "done";
                                else if (rtext.Contains("## Finalized · failed"))
                                    status = "failed";
                            }
                        }
                        catch { }
                    }
                    var jobId = dir.Name.Contains('-') ? dir.Name[(dir.Name.LastIndexOf('-') + 1)..] : dir.Name;
                    var title = dir.Name;
                    if (reportExists)
                    {
                        try
                        {
                            var first = File.ReadLines(report).FirstOrDefault() ?? "";
                            var cleaned = first.TrimStart('#').Trim();
                            if (!string.IsNullOrWhiteSpace(cleaned)) title = cleaned;
                        }
                        catch { }
                    }
                    var waitingStep = "";
                    if (waiting)
                    {
                        try
                        {
                            using var wdoc = JsonDocument.Parse(File.ReadAllText(waitingPath));
                            if (wdoc.RootElement.TryGetProperty("step", out var ws) && ws.ValueKind == JsonValueKind.String)
                                waitingStep = ws.GetString() ?? "";
                        }
                        catch { }
                    }
                    var stepCount = 0;
                    try
                    {
                        var stepsPath = Path.Combine(dir.FullName, "steps.jsonl");
                        if (File.Exists(stepsPath))
                            stepCount = File.ReadLines(stepsPath).Count(l => !string.IsNullOrWhiteSpace(l));
                    }
                    catch { }
                    jobs.Add(new
                    {
                        id = jobId,
                        title,
                        status,
                        updatedAt = dir.LastWriteTime.ToString("g"),
                        reportPath = reportExists ? report : "",
                        folderPath = dir.FullName,
                        step = stepCount,
                        waiting,
                        waitingStep,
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
                cuesOn = _state.CuesOn,
                autoCollapse = _state.AutoCollapse,
            },
        });
    }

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

    public void PushPhase(string phase, bool done = false) =>
        DispatchEvent(new { type = "phase", phase, done });

    public void PushTool(string id, string name, string summary, string status) =>
        DispatchEvent(new { type = "tool", id, name, summary, status });

    public void PushMessage(string role, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            DispatchEvent(new { type = "message", role, text });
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
