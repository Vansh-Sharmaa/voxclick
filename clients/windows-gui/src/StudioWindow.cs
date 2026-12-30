using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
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
    private const int MaxTextPreviewBytes = 600_000;
    private const int MaxInlineMediaBytes = 12 * 1024 * 1024;

    public static StudioWindow? Instance { get; private set; }

    private readonly AppState _state;
    private readonly WebView2 _webView = new();
    private readonly object _attachmentGate = new();
    private readonly List<string> _pendingAttachments = new();
    private bool _ready;
    private (string Path, string Title)? _pendingArtifact;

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

        _state.ConfirmRequested += OnConfirmRequested;

        Closed += (_, _) =>
        {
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

    public static void OpenArtifact(AppState state, string path, string? title = null)
    {
        var studio = EnsureShown(state);
        studio.DispatcherQueue.TryEnqueue(() => studio.ShowArtifact(path, title));
    }

    public void ShowArtifact(string path, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!_ready)
        {
            _pendingArtifact = (path, title ?? "");
            return;
        }
        _ = ViewArtifactAsync(path, title ?? "");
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
            var action = JsonString(root, "action");

            switch (action)
            {
                case "studio_ready":
                    _ready = true;
                    PushHostState();
                    if (_pendingArtifact is { } pending)
                    {
                        _pendingArtifact = null;
                        _ = ViewArtifactAsync(pending.Path, pending.Title);
                    }
                    break;

                case "submit_prompt":
                {
                    var text = JsonString(root, "text");
                    var mode = JsonString(root, "mode");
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
                    _ = _state.RoutePromptAsync(text, string.IsNullOrWhiteSpace(mode) ? "Command" : mode, attachments);
                    break;
                }

                case "attach_upload":
                {
                    var name = JsonString(root, "name");
                    var data = JsonString(root, "dataBase64");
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
                    var name = JsonString(root, "name");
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

                case "update_setting":
                    ApplySetting(root);
                    PushHostState();
                    break;

                case "complete_onboarding":
                    DispatcherQueue.TryEnqueue(() => _state.Onboarded = true);
                    PushHostState();
                    DispatchEvent(new { type = "action_result", ok = true, action = "complete_onboarding", message = "Onboarding complete." });
                    break;

                case "open_native_settings":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (Microsoft.UI.Xaml.Application.Current is App app)
                            app.GetOrCreateWindow("settings", () => new SettingsWindow(_state));
                    });
                    break;

                case "open_artifact":
                {
                    var path = JsonString(root, "path");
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

                case "reveal_artifact":
                {
                    var path = JsonString(root, "path");
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                        }
                        catch { }
                    }
                    break;
                }

                case "print_artifact":
                {
                    var path = JsonString(root, "path");
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo(path)
                                {
                                    UseShellExecute = true,
                                    Verb = "print",
                                    CreateNoWindow = true,
                                    WindowStyle = ProcessWindowStyle.Hidden,
                                });
                            }
                            catch { }
                        });
                    }
                    break;
                }

                case "refresh_jobs":
                    PushHostState();
                    break;

                case "fetch_data":
                {
                    var key = JsonString(root, "key");
                    if (!string.IsNullOrWhiteSpace(key)) _ = FetchDataAsync(key);
                    break;
                }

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

                case "play_cue":
                {
                    var name = JsonString(root, "name");
                    if (!string.IsNullOrWhiteSpace(name)) _state.PlayCue(name);
                    break;
                }

                case "approval_respond":
                {
                    var id = JsonString(root, "id");
                    var decision = JsonString(root, "decision");
                    if (string.IsNullOrWhiteSpace(id)) break;
                    var accept = !string.Equals(decision, "deny", StringComparison.OrdinalIgnoreCase);
                    var always = string.Equals(decision, "always", StringComparison.OrdinalIgnoreCase);
                    DispatcherQueue.TryEnqueue(() => _state.AnswerConfirm(id, accept, always));
                    DispatchEvent(new { type = "approval_resolved", id, decision = decision ?? (accept ? "allow" : "deny") });
                    break;
                }

                case "decision_reply":
                {
                    var id = JsonString(root, "id");
                    var answer = JsonString(root, "answer");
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

                case "job_pause":
                    _state.CancelActiveJob(pause: true);
                    break;

                case "job_stop":
                    _state.CancelActiveJob(pause: false);
                    break;

                case "job_resume":
                {
                    var id = JsonString(root, "id");
                    if (!string.IsNullOrWhiteSpace(id)) _state.ResumeAutonomousJob(id);
                    break;
                }

                case "view_job":
                {
                    var id = JsonString(root, "id");
                    if (!string.IsNullOrWhiteSpace(id)) _ = ViewJobAsync(id);
                    break;
                }

                case "view_artifact":
                {
                    var path = JsonString(root, "path");
                    var title = JsonString(root, "title");
                    if (!string.IsNullOrWhiteSpace(path)) _ = ViewArtifactAsync(path, title);
                    break;
                }

                case "routine_action":
                {
                    var op = JsonString(root, "op").ToLowerInvariant();
                    var cli = new List<string> { "routines" };
                    if (op == "run") cli.Add("run");
                    else if (op == "add") cli.Add("add");
                    else if (op is "update" or "edit") cli.Add("edit");
                    else if (op is "pause" or "resume" or "delete") cli.Add(op);
                    else break;
                    if (op is "pause" or "resume" or "delete" or "run")
                    {
                        var id = JsonString(root, "id");
                        if (string.IsNullOrWhiteSpace(id)) break;
                        cli.Add(id);
                        if (op == "run" && JsonBool(root, "dryRun")) cli.Add("--dry-run");
                    }
                    else if (op == "add")
                    {
                        var title = JsonString(root, "title");
                        var instruction = JsonString(root, "instruction");
                        var when = JsonString(root, "when");
                        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(instruction) || string.IsNullOrWhiteSpace(when))
                        {
                            DispatchEvent(new { type = "action_result", ok = false, action = "routine_add", message = "Title, instruction and schedule are required." });
                            break;
                        }
                        cli.Add(title);
                        cli.Add(instruction);
                        cli.Add(when);
                    }
                    else
                    {
                        var id = JsonString(root, "id");
                        if (string.IsNullOrWhiteSpace(id)) break;
                        cli.Add(id);
                        var title = JsonString(root, "title");
                        var instruction = JsonString(root, "instruction");
                        var when = JsonString(root, "when");
                        if (!string.IsNullOrWhiteSpace(title)) { cli.Add("--title"); cli.Add(title); }
                        if (!string.IsNullOrWhiteSpace(instruction)) { cli.Add("--instruction"); cli.Add(instruction); }
                        if (!string.IsNullOrWhiteSpace(when)) { cli.Add("--when"); cli.Add(when); }
                    }
                    cli.Add("--json");
                    _ = RunCliActionAsync($"routine_{op}", cli.ToArray(), "Routine updated.", new[] { "schedules", "privacy" });
                    break;
                }

                case "skill_action":
                {
                    var op = JsonString(root, "op").ToLowerInvariant();
                    var cli = new List<string> { "skills" };
                    if (op == "install_preview" || op == "install")
                    {
                        var url = JsonString(root, "url");
                        if (string.IsNullOrWhiteSpace(url)) break;
                        cli.Add("install");
                        cli.Add(url);
                        cli.Add(op == "install_preview" ? "--preview" : "--yes");
                    }
                    else if (op == "remove")
                    {
                        var name = JsonString(root, "name");
                        if (string.IsNullOrWhiteSpace(name)) break;
                        cli.Add("remove");
                        cli.Add(name);
                    }
                    else if (op == "run")
                    {
                        var name = JsonString(root, "name");
                        if (string.IsNullOrWhiteSpace(name)) break;
                        cli.Add("run");
                        cli.Add(name);
                        var arg = JsonString(root, "arg");
                        if (!string.IsNullOrWhiteSpace(arg)) { cli.Add("--arg"); cli.Add(arg); }
                        if (JsonBool(root, "dryRun")) cli.Add("--dry-run");
                    }
                    else if (op == "edit")
                    {
                        var name = JsonString(root, "name");
                        var body = JsonString(root, "body");
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(body)) break;
                        cli.Add("edit");
                        cli.Add(name);
                        cli.Add(body);
                    }
                    else break;
                    cli.Add("--json");
                    _ = RunCliActionAsync($"skill_{op}", cli.ToArray(), "Skill updated.", new[] { "skills" });
                    break;
                }

                case "memory_action":
                {
                    var op = JsonString(root, "op").ToLowerInvariant();
                    var cli = new List<string>();
                    if (op == "lessons_clear")
                    {
                        cli.AddRange(new[] { "lessons", "clear", "--json" });
                    }
                    else if (op == "add")
                    {
                        var text = JsonString(root, "text");
                        if (string.IsNullOrWhiteSpace(text)) break;
                        cli.AddRange(new[] { "memory", "add", text, "--json" });
                    }
                    else if (op == "edit")
                    {
                        var id = JsonString(root, "id");
                        var text = JsonString(root, "text");
                        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(text)) break;
                        cli.AddRange(new[] { "memory", "edit", id, text, "--json" });
                    }
                    else if (op is "delete" or "accept" or "reject")
                    {
                        var id = JsonString(root, "id");
                        if (string.IsNullOrWhiteSpace(id)) break;
                        cli.AddRange(new[] { "memory", op, id, "--json" });
                    }
                    else break;
                    _ = RunCliActionAsync($"memory_{op}", cli.ToArray(), "Memory updated.", new[] { "memory", "lessons", "privacy" });
                    break;
                }

                case "approval_action":
                {
                    var op = JsonString(root, "op").ToLowerInvariant();
                    var cli = new List<string> { "approvals" };
                    if (op == "revoke")
                    {
                        var id = JsonString(root, "id");
                        if (string.IsNullOrWhiteSpace(id)) break;
                        cli.Add("revoke");
                        cli.Add(id);
                    }
                    else if (op == "clear")
                    {
                        cli.Add("clear");
                    }
                    else break;
                    cli.Add("--json");
                    _ = RunCliActionAsync($"approval_{op}", cli.ToArray(), "Approvals updated.", new[] { "approvals", "privacy" });
                    break;
                }

                case "connection_action":
                {
                    var op = JsonString(root, "op").ToLowerInvariant();
                    if (op is not ("enable" or "disable" or "remove" or "inspect")) break;
                    var name = JsonString(root, "name");
                    if (string.IsNullOrWhiteSpace(name)) break;
                    var cli = new[] { "connections", op, name, "--json" };
                    _ = RunCliActionAsync($"connection_{op}", cli, "Connection updated.", new[] { "connections", "privacy" });
                    break;
                }

                case "connection_add":
                {
                    var kind = JsonString(root, "kind").ToLowerInvariant();
                    var name = JsonString(root, "name");
                    if (string.IsNullOrWhiteSpace(name)) break;
                    var cli = new List<string> { "connections" };
                    if (kind == "url")
                    {
                        var url = JsonString(root, "url");
                        if (string.IsNullOrWhiteSpace(url)) break;
                        cli.AddRange(new[] { "add-url", name, url });
                        var transport = JsonString(root, "transport");
                        if (!string.IsNullOrWhiteSpace(transport)) { cli.Add("--transport"); cli.Add(transport); }
                        var tokenEnv = JsonString(root, "tokenEnv");
                        if (!string.IsNullOrWhiteSpace(tokenEnv)) { cli.Add("--token-env"); cli.Add(tokenEnv); }
                    }
                    else if (kind == "stdio")
                    {
                        var command = JsonString(root, "command");
                        if (string.IsNullOrWhiteSpace(command)) break;
                        cli.AddRange(new[] { "add-stdio", name, command });
                        foreach (var arg in JsonStringArray(root, "args"))
                        {
                            if (!string.IsNullOrWhiteSpace(arg)) cli.Add(arg);
                        }
                    }
                    else break;
                    cli.Add("--json");
                    _ = RunCliActionAsync("connection_add", cli.ToArray(), "Connection added.", new[] { "connections", "privacy" });
                    break;
                }

                case "clear_run_history":
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _state.ClearRunHistory();
                        DispatchEvent(new { type = "action_result", ok = true, action = "clear_run_history", message = "Local run history cleared." });
                        _ = FetchDataAsync("runs");
                    });
                    break;
                }

                case "lesson_control":
                {
                    var control = JsonString(root, "control");
                    if (!string.IsNullOrWhiteSpace(control)) _state.LessonControl(control);
                    break;
                }

                case "plan_update":
                {
                    var steps = JsonStringArray(root, "steps");
                    DispatchEvent(new { type = "plan_updated", ok = true, steps });
                    break;
                }

                case "speak_sample":
                    DispatcherQueue.TryEnqueue(() => _state.SpeakSampleGreeting());
                    DispatchEvent(new { type = "action_result", ok = true, action = "speak_sample", message = "Playing voice preview." });
                    break;

                case "open_url":
                {
                    var url = JsonString(root, "url");
                    var opened = TryOpenExternalUrl(url);
                    DispatchEvent(new
                    {
                        type = "action_result",
                        ok = opened,
                        action = "open_url",
                        message = opened ? "Opened in browser." : "Only http/https links can be opened.",
                    });
                    break;
                }

                case "steer_prompt":
                {
                    var text = JsonString(root, "text");
                    var steered = _state.SteerActiveJob(text);
                    DispatchEvent(new
                    {
                        type = "action_result",
                        ok = steered,
                        action = "steer_prompt",
                        message = steered ? "Steering note queued for the next step." : "No active job to steer.",
                    });
                    break;
                }

                case "connection_tool_action":
                {
                    var server = JsonString(root, "server");
                    var tool = JsonString(root, "tool");
                    var enable = JsonBool(root, "enable");
                    if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(tool)) break;
                    _ = RunCliActionAsync(
                        "connection_tool_action",
                        new[] { "connections", enable ? "enable-tool" : "disable-tool", server, tool, "--json" },
                        enable ? "Tool allowed." : "Tool set to ask.",
                        new[] { "connections", "privacy" });
                    break;
                }
            }
        }
        catch { }
    }

    private void ApplySetting(JsonElement root)
    {
        var key = JsonString(root, "key");
        if (string.IsNullOrWhiteSpace(key)) return;
        if (!root.TryGetProperty("value", out var value)) return;

        bool BoolValue() => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            JsonValueKind.Number => value.TryGetDouble(out var num) && Math.Abs(num) > 0.0001,
            _ => false,
        };
        string StringValue() => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();

        switch (key)
        {
            case "blackout":
                _state.Blackout = BoolValue();
                VectorNotchWindow.SetBlackout(_state.Blackout);
                break;
            case "voiceOn":
                _state.VoiceOn = BoolValue();
                break;
            case "voiceStyle":
                _state.VoiceStyle = StringValue();
                break;
            case "cuesOn":
                _state.CuesOn = BoolValue();
                break;
            case "autoCollapse":
                _state.AutoCollapse = BoolValue();
                break;
            case "liteMode":
                _state.LiteMode = BoolValue();
                break;
            case "launchAtLogin":
                StartupRegistration.TrySetEnabled(BoolValue());
                break;
            case "systemVolume":
                if (value.TryGetDouble(out var volPct))
                    AudioEndpointControl.SetMasterVolume(Math.Clamp(volPct / 100.0, 0.0, 1.0));
                break;
            case "systemMuted":
                AudioEndpointControl.SetMute(BoolValue());
                break;
            case "learnSkillsAuto":
                _state.LearnSkillsAuto = BoolValue();
                break;
            case "fastModel":
                _state.FastModel = StringValue();
                break;
            case "fallbackProviders":
                _state.FallbackProviders = StringValue();
                break;
            case "offlineProvider":
                _state.OfflineProvider = StringValue();
                break;
            case "userName":
                _state.UserName = StringValue();
                break;
            case "approvalMode":
            {
                var raw = StringValue().Trim().ToLowerInvariant();
                _state.ApprovalMode = raw switch
                {
                    "careful" => "every",
                    "balanced" => "smart",
                    "hands-off" or "handsoff" => "never",
                    "every" or "smart" or "never" => raw,
                    _ => "smart",
                };
                break;
            }
        }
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

    private static string[]? CliArgsForData(string key) => key switch
    {
        "schedules" => new[] { "routines", "list", "--json" },
        "skills" => new[] { "skills", "list", "--json" },
        "memory" => new[] { "memory", "list", "--json" },
        "lessons" => new[] { "lessons", "list", "--json" },
        "approvals" => new[] { "approvals", "list", "--json" },
        "privacy" => new[] { "privacy", "report", "--json" },
        "usage" => new[] { "usage", "--json" },
        "connections" => new[] { "connections", "list", "--json" },
        "runs" => new[] { "turns", "-n", "40", "--json" },
        "activity" => new[] { "activity", "list", "--limit", "60", "--json" },
        _ => null,
    };

    private async Task FetchDataAsync(string key)
    {
        try
        {
            if (key == "runs")
            {
                var local = await SnapshotRunHistoryAsync().ConfigureAwait(false);
                var res = await BrainCli.RunAsync(new[] { "turns", "-n", "40", "--json" }).ConfigureAwait(false);
                object? turns = null;
                string? error = null;
                if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(res.Stdout);
                        if (doc.RootElement.TryGetProperty("turns", out var t) && t.ValueKind == JsonValueKind.Array)
                            turns = t.Clone();
                    }
                    catch { }
                }
                if (turns == null)
                    error = string.IsNullOrWhiteSpace(res.Stderr) ? "No brain turns available." : res.Stderr.Trim();
                DispatchEvent(new { type = "data", key, ok = true, payload = new { turns = turns ?? Array.Empty<object>(), local }, error });
                return;
            }

            if (key == "artifacts")
            {
                var files = await Task.Run(EnumerateArtifacts).ConfigureAwait(false);
                DispatchEvent(new { type = "data", key, ok = true, payload = new { files } });
                return;
            }

            var args = CliArgsForData(key);
            if (args == null)
            {
                DispatchEvent(new { type = "data", key, ok = false, error = "Unknown data key." });
                return;
            }
            var (ok, payload, message, _) = await RunCliAsync(args).ConfigureAwait(false);
            if (ok)
                DispatchEvent(new { type = "data", key, ok = true, payload });
            else
                DispatchEvent(new { type = "data", key, ok = false, error = message });
        }
        catch (Exception ex)
        {
            DispatchEvent(new { type = "data", key, ok = false, error = ex.Message });
        }
    }

    private static bool TryOpenExternalUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<object> EnumerateArtifacts()
    {
        var rows = new List<(long Ticks, object Row)>();
        try
        {
            var jobsDir = AppPaths.JobsDirectory;
            if (!Directory.Exists(jobsDir)) return new List<object>();
            foreach (var jobDir in Directory.EnumerateDirectories(jobsDir))
            {
                var outDir = Path.Combine(jobDir, "output");
                if (!Directory.Exists(outDir)) continue;
                var jobId = Path.GetFileName(jobDir);
                var jobTitle = jobId;
                try
                {
                    var report = Path.Combine(jobDir, "report.md");
                    if (File.Exists(report))
                    {
                        foreach (var line in File.ReadLines(report).Take(12))
                        {
                            var trimmed = line.Trim();
                            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                            {
                                jobTitle = trimmed[2..].Trim();
                                break;
                            }
                            if (trimmed.Length > 0 && !trimmed.StartsWith("<", StringComparison.Ordinal))
                            {
                                jobTitle = trimmed.Length > 90 ? trimmed[..90] : trimmed;
                                break;
                            }
                        }
                    }
                }
                catch { }
                foreach (var path in Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (info.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                        rows.Add((info.LastWriteTimeUtc.Ticks, new
                        {
                            path = info.FullName,
                            name = info.Name,
                            size = info.Length,
                            modified = info.LastWriteTimeUtc.ToString("o"),
                            ext = info.Extension.TrimStart('.').ToLowerInvariant(),
                            jobId,
                            jobTitle,
                        }));
                    }
                    catch { }
                }
            }
        }
        catch { }
        return rows.OrderByDescending(r => r.Ticks).Take(300).Select(r => r.Row).ToList();
    }

    private Task<object> SnapshotRunHistoryAsync()
    {
        var tcs = new TaskCompletionSource<object>();
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                var local = new List<object>();
                foreach (var run in _state.RunHistory.Take(50))
                {
                    local.Add(new
                    {
                        runId = run.RunId,
                        task = run.Task,
                        mode = run.Mode,
                        state = run.State,
                        started = run.Started.ToString("g"),
                        ended = run.Ended?.ToString("g") ?? "",
                        summary = run.Summary,
                        stepCount = run.Steps.Count,
                        steps = run.Steps.Take(20).Select(s => new
                        {
                            text = string.IsNullOrWhiteSpace(s.Text) ? s.Line : s.Text,
                            status = s.Status,
                            app = s.AppName,
                            via = s.Via,
                            durationMs = s.DurationMs,
                            error = s.Error,
                        }).ToList(),
                    });
                }
                tcs.TrySetResult(local);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(ex.Message);
            }
        });
        return tcs.Task;
    }

    private async Task<(bool ok, object? payload, string message, string raw)> RunCliAsync(string[] cliArgs)
    {
        try
        {
            var res = await BrainCli.RunAsync(cliArgs).ConfigureAwait(false);
            var stdout = (res.Stdout ?? "").Trim();
            var stderr = (res.Stderr ?? "").Trim();
            object? payload = null;
            if (!string.IsNullOrWhiteSpace(stdout))
            {
                try
                {
                    using var doc = JsonDocument.Parse(stdout);
                    payload = doc.RootElement.Clone();
                }
                catch
                {
                    payload = stdout.Length > 4000 ? stdout[..4000] : stdout;
                }
            }
            var ok = res.ExitCode == 0;
            var message = ok
                ? (stderr.Length > 0 ? stderr : "Done.")
                : (!string.IsNullOrWhiteSpace(stderr) ? stderr : (!string.IsNullOrWhiteSpace(stdout) ? stdout : $"Command exited with code {res.ExitCode}."));
            if (message.Length > 800) message = message[..800];
            return (ok, payload, message, stdout);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message, "");
        }
    }

    private async Task RunCliActionAsync(string actionName, string[] cliArgs, string okMessage, string[] refreshKeys)
    {
        var (ok, payload, message, _) = await RunCliAsync(cliArgs).ConfigureAwait(false);
        DispatchEvent(new
        {
            type = "action_result",
            ok,
            action = actionName,
            message = ok ? okMessage : message,
            detail = ok ? "" : message,
            payload,
        });
        foreach (var key in refreshKeys)
        {
            await FetchDataAsync(key).ConfigureAwait(false);
        }
    }

    private async Task ViewJobAsync(string id)
    {
        try
        {
            var (ok, payload, message, _) = await RunCliAsync(new[] { "job", "show", id, "--json" }).ConfigureAwait(false);
            if (!ok && id.Contains('-'))
            {
                var suffix = id[(id.LastIndexOf('-') + 1)..];
                if (!string.IsNullOrWhiteSpace(suffix) && suffix != id)
                {
                    (ok, payload, message, _) = await RunCliAsync(new[] { "job", "show", suffix, "--json" }).ConfigureAwait(false);
                }
            }
            DispatchEvent(new { type = "job_detail", id, ok, payload, error = ok ? "" : message });
        }
        catch (Exception ex)
        {
            DispatchEvent(new { type = "job_detail", id, ok = false, error = ex.Message });
        }
    }

    private static bool IsImageExt(string ext) => ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";
    private static bool IsStructuredExt(string ext) => ext is ".xlsx" or ".xlsm" or ".csv" or ".tsv" or ".pdf" or ".docx" or ".pptx";
    private static bool IsCodeExt(string ext) => ext is ".py" or ".js" or ".jsx" or ".ts" or ".tsx" or ".css" or ".scss" or ".ps1" or ".sh" or ".bat" or ".cmd" or ".c" or ".cpp" or ".h" or ".java" or ".go" or ".rs" or ".sql" or ".yaml" or ".yml" or ".toml" or ".ini" or ".xml" or ".svg";

    private async Task ViewArtifactAsync(string path, string title)
    {
        try
        {
            if (!File.Exists(path))
            {
                DispatchEvent(new { type = "viewer", path, title, kind = "error", error = "File not found." });
                return;
            }
            var displayTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(path) : title;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var size = new FileInfo(path).Length;

            if (IsImageExt(ext))
            {
                if (size > MaxInlineMediaBytes)
                {
                    DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "Image is too large to preview inline." });
                    return;
                }
                var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                var mime = ext switch
                {
                    ".png" => "image/png",
                    ".gif" => "image/gif",
                    ".webp" => "image/webp",
                    ".bmp" => "image/bmp",
                    _ => "image/jpeg",
                };
                var dataUrl = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "image", dataUrl, mime });
                return;
            }

            if (IsStructuredExt(ext))
            {
                var (ok, payload, message, _) = await RunCliAsync(new[] { "document", path, "--structured", "--json" }).ConfigureAwait(false);
                if (!ok)
                {
                    DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "error", error = message });
                    return;
                }
                string? dataUrl = null;
                string? mime = null;
                if (ext == ".pdf" && size <= MaxInlineMediaBytes)
                {
                    var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                    mime = "application/pdf";
                    dataUrl = $"data:application/pdf;base64,{Convert.ToBase64String(bytes)}";
                }
                DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "structured", payload, dataUrl, mime });
                return;
            }

            if (ext == ".diff" || ext == ".patch")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "diff", language = "diff", text });
                return;
            }
            if (ext is ".md" or ".markdown")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "markdown", language = "markdown", text });
                return;
            }
            if (ext is ".html" or ".htm")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "html", language = "html", text });
                return;
            }
            if (ext is ".json" or ".jsonl")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "json", language = "json", text });
                return;
            }
            if (IsCodeExt(ext) || size <= MaxTextPreviewBytes)
            {
                if (size > MaxTextPreviewBytes && !IsCodeExt(ext))
                {
                    DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "File is too large to preview inline." });
                    return;
                }
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                if (text.IndexOf('\0') >= 0)
                {
                    DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "Binary file — open externally to inspect." });
                    return;
                }
                var language = ext.TrimStart('.').ToLowerInvariant();
                DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "text", language, text });
                return;
            }

            DispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "Preview is not available for this file type." });
        }
        catch (Exception ex)
        {
            DispatchEvent(new { type = "viewer", path, title, kind = "error", error = ex.Message });
        }
    }

    private static async Task<string> ReadTextCappedAsync(string path)
    {
        var sb = new StringBuilder();
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[8192];
        while (sb.Length < MaxTextPreviewBytes)
        {
            var read = await reader.ReadAsync(buffer, 0, Math.Min(buffer.Length, MaxTextPreviewBytes - sb.Length)).ConfigureAwait(false);
            if (read <= 0) break;
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }

    public void PushHostState()
    {
        var jobs = LoadJobs();
        var hasAudio = AudioEndpointControl.TryGetState(out var vol01, out var muted);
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
                liteMode = _state.LiteMode,
                learnSkillsAuto = _state.LearnSkillsAuto,
                approvalMode = _state.ApprovalMode ?? "smart",
                fastModel = _state.FastModel ?? "",
                fallbackProviders = _state.FallbackProviders ?? "",
                offlineProvider = _state.OfflineProvider ?? "",
                onboarded = _state.Onboarded,
                userName = _state.UserName ?? "",
                brainUrl = _state.BrainUrl ?? "",
                launchAtLogin = StartupRegistration.IsEnabled(),
                systemVolume = hasAudio ? (int)Math.Round(vol01 * 100) : 50,
                systemMuted = hasAudio && muted,
            },
        });
    }

    public void PushPhase(string phase, bool done = false) =>
        DispatchEvent(new { type = "phase", phase, done });

    public void PushMessage(string role, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        DispatchEvent(new { type = "message", role, text });
    }

    public void PushTool(string id, string name, string summary, string status, string? error = null, double? duration = null)
    {
        DispatchEvent(new
        {
            type = "tool",
            id,
            name,
            summary,
            status,
            error = error ?? "",
            duration,
        });
    }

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
        JsonElement? verification = null;
        double? costUsd = null;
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
            if (data.TryGetProperty("verification", out var vf) && vf.ValueKind == JsonValueKind.Object)
                verification = vf.Clone();
            if (data.TryGetProperty("cost_usd", out var cu) && cu.ValueKind == JsonValueKind.Number && cu.TryGetDouble(out var cost))
                costUsd = cost;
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
            verification,
            cost_usd = costUsd,
        });
        PushHostState();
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

    private static List<object> LoadJobs()
    {
        var list = new List<object>();
        try
        {
            var jobsDir = AppPaths.JobsDirectory;
            if (!Directory.Exists(jobsDir)) return list;
            foreach (var dir in new DirectoryInfo(jobsDir).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Take(24))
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
                var routineFile = Path.Combine(dir.FullName, ".clicky", "routine.json");
                var isRoutine = File.Exists(routineFile);
                list.Add(new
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
                    routine = isRoutine,
                });
            }
        }
        catch { }
        return list;
    }

    private static string SanitizeFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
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

    private static string JsonString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool JsonBool(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.True;

    private static List<string> JsonStringArray(JsonElement element, string name)
    {
        var result = new List<string>();
        if (element.ValueKind != JsonValueKind.Object) return result;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in value.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
            if (!string.IsNullOrWhiteSpace(text)) result.Add(text!);
        }
        return result;
    }
}
