using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace VoxClick.Windows.UI;

/// <summary>
/// Host action/data bridge used by <see cref="NotchWebWindow"/> so the unified
/// Notch workspace matches Studio feature-for-feature (data screens, routines,
/// skills, memory, approvals, connections, artifact/job viewer, and settings).
/// </summary>
internal sealed class WebHostBridge
{
    private const int MaxTextPreviewBytes = 600_000;
    private const int MaxInlineMediaBytes = 12 * 1024 * 1024;

    private readonly AppState _state;
    private readonly DispatcherQueue _dispatcher;
    private readonly Action<object> _dispatchEvent;

    public WebHostBridge(AppState state, DispatcherQueue dispatcher, Action<object> dispatchEvent)
    {
        _state = state;
        _dispatcher = dispatcher;
        _dispatchEvent = dispatchEvent;
    }

    public bool TryHandleAction(string action, JsonElement root)
    {
        switch (action)
        {
            case "update_setting":
                ApplySetting(root);
                NotchWebWindow.Instance?.PushHostState();
                StudioWindow.Instance?.PushHostState();
                return true;

            case "complete_onboarding":
                _dispatcher.TryEnqueue(() => _state.Onboarded = true);
                PushHostState();
                _dispatchEvent(new { type = "action_result", ok = true, action = "complete_onboarding", message = "Onboarding complete." });
                return true;

            case "reveal_artifact":
            {
                var path = JsonString(root, "path");
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); } catch { }
                }
                return true;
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
                return true;
            }

            case "fetch_data":
            {
                var key = JsonString(root, "key");
                if (!string.IsNullOrWhiteSpace(key)) _ = FetchDataAsync(key);
                return true;
            }

            case "view_job":
            {
                var id = JsonString(root, "id");
                if (!string.IsNullOrWhiteSpace(id)) _ = ViewJobAsync(id);
                return true;
            }

            case "view_artifact":
            {
                var path = JsonString(root, "path");
                var title = JsonString(root, "title");
                if (!string.IsNullOrWhiteSpace(path)) _ = ViewArtifactAsync(path, title);
                return true;
            }

            case "routine_action":
                HandleRoutineAction(root);
                return true;

            case "skill_action":
                HandleSkillAction(root);
                return true;

            case "memory_action":
                HandleMemoryAction(root);
                return true;

            case "approval_action":
                HandleApprovalAction(root);
                return true;

            case "connection_action":
                HandleConnectionAction(root);
                return true;

            case "connection_add":
                HandleConnectionAdd(root);
                return true;

            case "connection_tool_action":
            {
                var server = JsonString(root, "server");
                var tool = JsonString(root, "tool");
                var enable = JsonBool(root, "enable");
                if (!string.IsNullOrWhiteSpace(server) && !string.IsNullOrWhiteSpace(tool))
                {
                    _ = RunCliActionAsync(
                        "connection_tool_action",
                        new[] { "connections", enable ? "enable-tool" : "disable-tool", server, tool, "--json" },
                        enable ? "Tool allowed." : "Tool set to ask.",
                        new[] { "connections", "privacy" });
                }
                return true;
            }

            case "clear_run_history":
                _dispatcher.TryEnqueue(() =>
                {
                    _state.ClearRunHistory();
                    _dispatchEvent(new { type = "action_result", ok = true, action = "clear_run_history", message = "Local run history cleared." });
                    _ = FetchDataAsync("runs");
                });
                return true;

            case "lesson_control":
            {
                var control = JsonString(root, "control");
                if (!string.IsNullOrWhiteSpace(control)) _state.LessonControl(control);
                return true;
            }

            case "plan_update":
            {
                var steps = JsonStringArray(root, "steps");
                _dispatchEvent(new { type = "plan_updated", ok = true, steps });
                return true;
            }

            case "speak_sample":
                _dispatcher.TryEnqueue(() => _state.SpeakSampleGreeting());
                _dispatchEvent(new { type = "action_result", ok = true, action = "speak_sample", message = "Playing voice preview." });
                return true;

            case "open_url":
            {
                var url = JsonString(root, "url");
                var opened = TryOpenExternalUrl(url);
                _dispatchEvent(new
                {
                    type = "action_result",
                    ok = opened,
                    action = "open_url",
                    message = opened ? "Opened in browser." : "Only http/https links can be opened.",
                });
                return true;
            }

            case "steer_prompt":
            {
                var text = JsonString(root, "text");
                var steered = _state.SteerActiveJob(text);
                _dispatchEvent(new
                {
                    type = "action_result",
                    ok = steered,
                    action = "steer_prompt",
                    message = steered ? "Steering note queued for the next step." : "No active job to steer.",
                });
                return true;
            }

            default:
                return false;
        }
    }

    public void PushHostState()
    {
        var jobs = LoadJobs();
        var hasAudio = AudioEndpointControl.TryGetState(out var vol01, out var muted);
        _dispatchEvent(new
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

    public async Task ViewArtifactAsync(string path, string title)
    {
        try
        {
            if (!File.Exists(path))
            {
                _dispatchEvent(new { type = "viewer", path, title, kind = "error", error = "File not found." });
                return;
            }
            var displayTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(path) : title;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var size = new FileInfo(path).Length;

            if (ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp")
            {
                if (size > MaxInlineMediaBytes)
                {
                    _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "Image is too large to preview inline." });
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
                _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "image", dataUrl = $"data:{mime};base64,{Convert.ToBase64String(bytes)}", mime });
                return;
            }

            if (ext is ".xlsx" or ".xlsm" or ".csv" or ".tsv" or ".pdf" or ".docx" or ".pptx")
            {
                var (ok, payload, message, _) = await RunCliAsync(new[] { "document", path, "--structured", "--json" }).ConfigureAwait(false);
                if (!ok)
                {
                    _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "error", error = message });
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
                _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "structured", payload, dataUrl, mime });
                return;
            }

            if (ext is ".diff" or ".patch")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "diff", language = "diff", text });
                return;
            }
            if (ext is ".md" or ".markdown")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "markdown", language = "markdown", text });
                return;
            }
            if (ext is ".html" or ".htm")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "html", language = "html", text });
                return;
            }
            if (ext is ".json" or ".jsonl")
            {
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "json", language = "json", text });
                return;
            }
            var isCode = ext is ".py" or ".js" or ".jsx" or ".ts" or ".tsx" or ".css" or ".scss" or ".ps1" or ".sh" or ".bat" or ".cmd" or ".c" or ".cpp" or ".h" or ".java" or ".go" or ".rs" or ".sql" or ".yaml" or ".yml" or ".toml" or ".ini" or ".xml" or ".svg";
            if (isCode || size <= MaxTextPreviewBytes)
            {
                if (size > MaxTextPreviewBytes && !isCode)
                {
                    _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "File is too large to preview inline." });
                    return;
                }
                var text = await ReadTextCappedAsync(path).ConfigureAwait(false);
                if (text.IndexOf('\0') >= 0)
                {
                    _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "Binary file — open externally to inspect." });
                    return;
                }
                _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "text", language = ext.TrimStart('.').ToLowerInvariant(), text });
                return;
            }

            _dispatchEvent(new { type = "viewer", path, title = displayTitle, kind = "unsupported", error = "Preview is not available for this file type." });
        }
        catch (Exception ex)
        {
            _dispatchEvent(new { type = "viewer", path, title, kind = "error", error = ex.Message });
        }
    }

    private void ApplySetting(JsonElement root)
    {
        var key = JsonString(root, "key");
        if (string.IsNullOrWhiteSpace(key) || !root.TryGetProperty("value", out var value)) return;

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

    private void HandleRoutineAction(JsonElement root)
    {
        var op = JsonString(root, "op").ToLowerInvariant();
        var cli = new List<string> { "routines" };
        if (op == "run") cli.Add("run");
        else if (op == "add") cli.Add("add");
        else if (op is "update" or "edit") cli.Add("edit");
        else if (op is "pause" or "resume" or "delete") cli.Add(op);
        else return;

        if (op is "pause" or "resume" or "delete" or "run")
        {
            var id = JsonString(root, "id");
            if (string.IsNullOrWhiteSpace(id)) return;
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
                _dispatchEvent(new { type = "action_result", ok = false, action = "routine_add", message = "Title, instruction and schedule are required." });
                return;
            }
            cli.Add(title);
            cli.Add(instruction);
            cli.Add(when);
        }
        else
        {
            var id = JsonString(root, "id");
            if (string.IsNullOrWhiteSpace(id)) return;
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
    }

    private void HandleSkillAction(JsonElement root)
    {
        var op = JsonString(root, "op").ToLowerInvariant();
        var cli = new List<string> { "skills" };
        if (op is "install_preview" or "install")
        {
            var url = JsonString(root, "url");
            if (string.IsNullOrWhiteSpace(url)) return;
            cli.Add("install");
            cli.Add(url);
            cli.Add(op == "install_preview" ? "--preview" : "--yes");
        }
        else if (op == "remove")
        {
            var name = JsonString(root, "name");
            if (string.IsNullOrWhiteSpace(name)) return;
            cli.Add("remove");
            cli.Add(name);
        }
        else if (op == "run")
        {
            var name = JsonString(root, "name");
            if (string.IsNullOrWhiteSpace(name)) return;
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
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(body)) return;
            cli.Add("edit");
            cli.Add(name);
            cli.Add(body);
        }
        else return;
        cli.Add("--json");
        _ = RunCliActionAsync($"skill_{op}", cli.ToArray(), "Skill updated.", new[] { "skills" });
    }

    private void HandleMemoryAction(JsonElement root)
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
            if (string.IsNullOrWhiteSpace(text)) return;
            cli.AddRange(new[] { "memory", "add", text, "--json" });
        }
        else if (op == "edit")
        {
            var id = JsonString(root, "id");
            var text = JsonString(root, "text");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(text)) return;
            cli.AddRange(new[] { "memory", "edit", id, text, "--json" });
        }
        else if (op is "delete" or "accept" or "reject")
        {
            var id = JsonString(root, "id");
            if (string.IsNullOrWhiteSpace(id)) return;
            cli.AddRange(new[] { "memory", op, id, "--json" });
        }
        else return;
        _ = RunCliActionAsync($"memory_{op}", cli.ToArray(), "Memory updated.", new[] { "memory", "lessons", "privacy" });
    }

    private void HandleApprovalAction(JsonElement root)
    {
        var op = JsonString(root, "op").ToLowerInvariant();
        var cli = new List<string> { "approvals" };
        if (op == "revoke")
        {
            var id = JsonString(root, "id");
            if (string.IsNullOrWhiteSpace(id)) return;
            cli.Add("revoke");
            cli.Add(id);
        }
        else if (op == "clear")
        {
            cli.Add("clear");
        }
        else return;
        cli.Add("--json");
        _ = RunCliActionAsync($"approval_{op}", cli.ToArray(), "Approvals updated.", new[] { "approvals", "privacy" });
    }

    private void HandleConnectionAction(JsonElement root)
    {
        var op = JsonString(root, "op").ToLowerInvariant();
        if (op is not ("enable" or "disable" or "remove" or "inspect")) return;
        var name = JsonString(root, "name");
        if (string.IsNullOrWhiteSpace(name)) return;
        _ = RunCliActionAsync($"connection_{op}", new[] { "connections", op, name, "--json" }, "Connection updated.", new[] { "connections", "privacy" });
    }

    private void HandleConnectionAdd(JsonElement root)
    {
        var kind = JsonString(root, "kind").ToLowerInvariant();
        var name = JsonString(root, "name");
        if (string.IsNullOrWhiteSpace(name)) return;
        var cli = new List<string> { "connections" };
        if (kind == "url")
        {
            var url = JsonString(root, "url");
            if (string.IsNullOrWhiteSpace(url)) return;
            cli.AddRange(new[] { "add-url", name, url });
            var transport = JsonString(root, "transport");
            if (!string.IsNullOrWhiteSpace(transport)) { cli.Add("--transport"); cli.Add(transport); }
            var tokenEnv = JsonString(root, "tokenEnv");
            if (!string.IsNullOrWhiteSpace(tokenEnv)) { cli.Add("--token-env"); cli.Add(tokenEnv); }
        }
        else if (kind == "stdio")
        {
            var command = JsonString(root, "command");
            if (string.IsNullOrWhiteSpace(command)) return;
            cli.AddRange(new[] { "add-stdio", name, command });
            foreach (var arg in JsonStringArray(root, "args"))
            {
                if (!string.IsNullOrWhiteSpace(arg)) cli.Add(arg);
            }
        }
        else return;
        cli.Add("--json");
        _ = RunCliActionAsync("connection_add", cli.ToArray(), "Connection added.", new[] { "connections", "privacy" });
    }

    public async Task FetchDataAsync(string key)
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
                _dispatchEvent(new { type = "data", key, ok = true, payload = new { turns = turns ?? Array.Empty<object>(), local }, error });
                return;
            }

            if (key == "artifacts")
            {
                var files = await Task.Run(EnumerateArtifacts).ConfigureAwait(false);
                _dispatchEvent(new { type = "data", key, ok = true, payload = new { files } });
                return;
            }

            var args = key switch
            {
                "schedules" => new[] { "routines", "list", "--json" },
                "skills" => new[] { "skills", "list", "--json" },
                "memory" => new[] { "memory", "list", "--json" },
                "lessons" => new[] { "lessons", "list", "--json" },
                "approvals" => new[] { "approvals", "list", "--json" },
                "privacy" => new[] { "privacy", "report", "--json" },
                "usage" => new[] { "usage", "--json" },
                "connections" => new[] { "connections", "list", "--json" },
                "activity" => new[] { "activity", "list", "--limit", "60", "--json" },
                _ => null,
            };
            if (args == null)
            {
                _dispatchEvent(new { type = "data", key, ok = false, error = "Unknown data key." });
                return;
            }
            var (ok, payload, message, _) = await RunCliAsync(args).ConfigureAwait(false);
            _dispatchEvent(ok ? new { type = "data", key, ok = true, payload } : new { type = "data", key, ok = false, error = message });
        }
        catch (Exception ex)
        {
            _dispatchEvent(new { type = "data", key, ok = false, error = ex.Message });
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
                    (ok, payload, message, _) = await RunCliAsync(new[] { "job", "show", suffix, "--json" }).ConfigureAwait(false);
            }
            _dispatchEvent(new { type = "job_detail", id, ok, payload, error = ok ? "" : message });
        }
        catch (Exception ex)
        {
            _dispatchEvent(new { type = "job_detail", id, ok = false, error = ex.Message });
        }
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
        _dispatchEvent(new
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

    private Task<object> SnapshotRunHistoryAsync()
    {
        var tcs = new TaskCompletionSource<object>();
        _dispatcher.TryEnqueue(() =>
        {
            try
            {
                var local = _state.RunHistory.Take(50).Select(run => new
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
                }).ToList();
                tcs.TrySetResult(local);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(ex.Message);
            }
        });
        return tcs.Task;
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
                            if (trimmed.StartsWith("# ", StringComparison.Ordinal)) { jobTitle = trimmed[2..].Trim(); break; }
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
                            if (rtext.Contains("## Finalized · completed") || rtext.Contains("**Status**: `completed`")) status = "done";
                            else if (rtext.Contains("## Finalized · failed")) status = "failed";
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
                var isRoutine = File.Exists(Path.Combine(dir.FullName, ".clicky", "routine.json"));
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

    private static bool TryOpenExternalUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); return true; } catch { return false; }
    }

    private static string JsonString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool JsonBool(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string[] JsonStringArray(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                list.Add(item.GetString()!);
        return list.ToArray();
    }
}
