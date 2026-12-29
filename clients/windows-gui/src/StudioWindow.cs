using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace VoxClick.Windows.UI;

/// <summary>
/// Full-featured React + Tailwind v4 (BoardUI + affectUI + Prompt-Kit) Studio
/// window hosted inside WinUI 3 WebView2 with zero external Node server.
/// </summary>
public sealed class StudioWindow : Window
{
    private const string VirtualHost = "studio.voxclick.local";

    public static StudioWindow? Instance { get; private set; }

    private readonly AppState _state;
    private readonly WebView2 _webView = new();
    private bool _ready;

    public StudioWindow(AppState state)
    {
        _state = state;
        Instance = this;

        UiKit.ConfigureWindow(
            this,
            "VoxClick Studio",
            1240,
            800,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        var root = new Grid { Background = UiKit.Brush("AppCanvasBrush") };
        root.Children.Add(_webView);
        Content = root;

        Closed += (_, _) =>
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            try { _webView.Close(); } catch { }
        };

        _ = InitializeAsync();
    }

    public static StudioWindow EnsureShown(AppState state)
    {
        if (Instance == null)
        {
            Instance = new StudioWindow(state);
        }
        try { Instance.Activate(); } catch { }
        return Instance;
    }

    public static bool HasWebBundle() => !string.IsNullOrEmpty(ResolveDistFolder());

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
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += OnWebMessageReceived;

            var distDir = ResolveDistFolder();
            if (!string.IsNullOrEmpty(distDir))
            {
                core.SetVirtualHostNameToFolderMapping(
                    VirtualHost,
                    distDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                _webView.Source = new Uri($"https://{VirtualHost}/index.html");
            }
            else
            {
                _webView.NavigateToString("<html><body style='background:#09090b;color:#fafafa;font-family:sans-serif;padding:32px'><h2>VoxClick Studio bundle not found</h2><p>Run npm run build in clients/web.</p></body></html>");
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write("studio-webview", ex);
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
                case "studio_ready":
                    _ready = true;
                    PushHostState();
                    break;

                case "submit_prompt":
                {
                    var text = root.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    var mode = root.TryGetProperty("mode", out var m) ? m.GetString() ?? "Command" : "Command";
                    if (string.IsNullOrWhiteSpace(text)) break;
                    if (string.Equals(mode, "Job", StringComparison.OrdinalIgnoreCase)
                        || text.StartsWith("/job ", StringComparison.OrdinalIgnoreCase)
                        || text.StartsWith("job:", StringComparison.OrdinalIgnoreCase))
                    {
                        var cleanGoal = text.StartsWith("/job ", StringComparison.OrdinalIgnoreCase)
                            ? text[5..].Trim()
                            : (text.StartsWith("job:", StringComparison.OrdinalIgnoreCase) ? text[4..].Trim() : text);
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
                    {
                        _state.Blackout = bv.GetBoolean();
                        VectorNotchWindow.SetBlackout(_state.Blackout);
                    }
                    else if (key == "voiceOn" && root.TryGetProperty("value", out var vv))
                    {
                        _state.VoiceOn = vv.GetBoolean();
                    }
                    else if (key == "voiceStyle" && root.TryGetProperty("value", out var sv))
                    {
                        _state.VoiceStyle = sv.GetString() ?? "";
                    }
                    PushHostState();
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
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        if (File.Exists(path))
                        {
                            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
                        }
                        else if (Directory.Exists(path))
                        {
                            try { Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true }); } catch { }
                        }
                    }
                    break;
                }

                case "refresh_jobs":
                    PushHostState();
                    break;

                case "fetch_briefing":
                    _ = FetchCliAndDispatchAsync("briefing", "briefing");
                    break;

                case "fetch_continuity":
                    _ = FetchCliAndDispatchAsync("continuity", "memory", "continuity");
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
            }
        }
        catch { }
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

    public void PushHostState()
    {
        var jobs = LoadJobs();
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

    public void PushMessage(string role, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        DispatchEvent(new { type = "message", role, text });
    }

    public void PushResultCard(JsonElement data)
    {
        string answer = "";
        var artifacts = new List<string>();
        var nextActions = new List<string>();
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
            if (data.TryGetProperty("next_actions", out var na) && na.ValueKind == JsonValueKind.Array)
                foreach (var it in na.EnumerateArray())
                {
                    var s = it.ValueKind == JsonValueKind.String ? it.GetString() : it.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) nextActions.Add(s!);
                }
        }
        catch { }

        DispatchEvent(new { type = "result", answer, artifacts, nextActions });
        PushHostState();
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

    private static List<object> LoadJobs()
    {
        var list = new List<object>();
        try
        {
            var jobsDir = Path.Combine(AppPaths.DataDirectory, "jobs");
            if (!Directory.Exists(jobsDir)) return list;
            foreach (var dir in new DirectoryInfo(jobsDir).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Take(12))
            {
                var report = Path.Combine(dir.FullName, "report.md");
                list.Add(new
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
        catch { }
        return list;
    }
}
