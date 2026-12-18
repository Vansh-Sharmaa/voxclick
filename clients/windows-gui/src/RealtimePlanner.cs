using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Freefall.Windows;

public sealed class LivePlannerBatch
{
    public List<PlanStep> Steps { get; } = new();
    public bool Complete { get; set; }
    public bool HasToolCalls { get; set; }
    public string Reply { get; set; } = "";
}

/// <summary>
/// Pure tool-call protocol for the Gemini Live planner: setup payload with the
/// same action IR as the SSE planner, and conversion of streamed function calls
/// into <see cref="PlanStep"/>s.
/// </summary>
public static class LivePlannerProtocol
{
    public const string DefaultModel = "gemini-4-live";

    public const string SystemInstruction =
        "You are VoxClick's realtime action planner for Windows 11. " +
        "Call exactly one tool per action step, in spoken order. Prefer direct tools " +
        "(open, navigate, search, play, focus, click, type, press, scroll, say, powershell, task, done). " +
        "Use search/play with site+query only for explicit named queries; use open for apps or full URLs. " +
        "When the request refers to earlier conversation or visible screen items " +
        "(e.g. 'play this song', 'the first song', 'click that', 'play it'), call task with the original request " +
        "instead of search/play/open so the screen agent can act on the visible target. " +
        "Use task whenever screen vision or multi-step UI interaction is genuinely needed. " +
        "Do not repeat a step that already ran.";

    public static string ResolveModel(string? configured = null)
    {
        var value = (configured ?? string.Empty).Trim();
        return value.Length == 0 ? DefaultModel : value;
    }

    public static string BuildSetupJson(string? model = null, bool includeTools = true)
    {
        var modelName = ResolveModel(model);
        if (!modelName.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
        {
            modelName = "models/" + modelName;
        }

        var setup = new Dictionary<string, object?>
        {
            ["model"] = modelName,
            ["systemInstruction"] = new
            {
                parts = new[] { new { text = SystemInstruction } },
            },
        };
        if (includeTools)
        {
            setup["tools"] = new[]
            {
                new { functionDeclarations = ToolDeclarations() },
            };
        }
        var envelope = new Dictionary<string, object?> { ["setup"] = setup };
        return JsonSerializer.Serialize(envelope);
    }

    public static IReadOnlyList<object> ToolDeclarations()
    {
        static Dictionary<string, object?> Schema(string type) => new() { ["type"] = type };
        static object Param(string type, string description) => new Dictionary<string, object?>
        {
            ["type"] = type,
            ["description"] = description,
        };
        static object Tool(string name, string description, Dictionary<string, object?> properties, string[]? required = null)
        {
            var parameters = new Dictionary<string, object?>
            {
                ["type"] = "OBJECT",
                ["properties"] = properties,
            };
            if (required is { Length: > 0 }) parameters["required"] = required;
            return new Dictionary<string, object?>
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = parameters,
            };
        }

        return new[]
        {
            Tool("open", "Open an installed app or URL.", new Dictionary<string, object?>
            {
                ["target"] = Param("STRING", "App name or URL."),
            }, new[] { "target" }),
            Tool("navigate", "Navigate the browser to a URL.", new Dictionary<string, object?>
            {
                ["url"] = Param("STRING", "Full http/https URL."),
            }, new[] { "url" }),
            Tool("search", "Search a site in the browser.", new Dictionary<string, object?>
            {
                ["site"] = Param("STRING", "youtube, google, github, amazon, maps, ..."),
                ["query"] = Param("STRING", "Search query."),
            }, new[] { "query" }),
            Tool("play", "Play/search media on a site.", new Dictionary<string, object?>
            {
                ["query"] = Param("STRING", "Song, artist, album or media query."),
                ["site"] = Param("STRING", "youtube, spotify, soundcloud, apple music."),
            }, new[] { "query" }),
            Tool("focus", "Focus an open window.", new Dictionary<string, object?>
            {
                ["target"] = Param("STRING", "Window title or process."),
            }, new[] { "target" }),
            Tool("click", "Click a visible label or selector in the browser.", new Dictionary<string, object?>
            {
                ["target"] = Param("STRING", "Visible text or CSS selector."),
            }, new[] { "target" }),
            Tool("type", "Type text into the focused field.", new Dictionary<string, object?>
            {
                ["text"] = Param("STRING", "Text to type."),
            }, new[] { "text" }),
            Tool("press", "Press a key or key combo.", new Dictionary<string, object?>
            {
                ["key"] = Param("STRING", "e.g. enter, tab, ctrl+l."),
            }, new[] { "key" }),
            Tool("scroll", "Scroll the active window or page.", new Dictionary<string, object?>
            {
                ["direction"] = Param("STRING", "up or down."),
            }, new[] { "direction" }),
            Tool("say", "Speak a short answer.", new Dictionary<string, object?>
            {
                ["text"] = Param("STRING", "Answer to speak."),
            }, new[] { "text" }),
            Tool("task", "Run the vision/UI agent for a complex UI task.", new Dictionary<string, object?>
            {
                ["text"] = Param("STRING", "Original request."),
            }, new[] { "text" }),
            Tool("powershell", "Run a PowerShell command (requires confirmation when risky).", new Dictionary<string, object?>
            {
                ["command"] = Param("STRING", "PowerShell command."),
            }, new[] { "command" }),
            Tool("done", "Finish the plan.", new Dictionary<string, object?>()),
        };
    }

    public static bool IsSetupComplete(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return TryGet(doc.RootElement, "setupComplete", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string? ErrorMessage(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (TryGet(doc.RootElement, "error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                return ReadString(err, "message") ?? "server error";
            }
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>
    /// Converts one Live server message (toolCall function calls and/or
    /// turnComplete) into newly completed plan steps.
    /// </summary>
    public static LivePlannerBatch ParseServerMessage(
        string? json,
        int startIndex,
        IReadOnlyList<PlanStep>? previous = null)
    {
        var batch = new LivePlannerBatch();
        var prior = previous?.ToList() ?? new List<PlanStep>();
        if (string.IsNullOrWhiteSpace(json)) return batch;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return batch;

            if (TryGet(root, "serverContent", out var sc) && sc.ValueKind == JsonValueKind.Object)
            {
                if (TryGet(sc, "outputTranscription", out var outT) && outT.ValueKind == JsonValueKind.Object)
                {
                    var text = ReadString(outT, "text");
                    if (!string.IsNullOrWhiteSpace(text)) batch.Reply = text!.Trim();
                }
                if (TryGet(sc, "turnComplete", out var tc) && tc.ValueKind == JsonValueKind.True)
                {
                    batch.Complete = true;
                }
            }

            if (TryGet(root, "toolCall", out var toolCall) && toolCall.ValueKind == JsonValueKind.Object &&
                TryGet(toolCall, "functionCalls", out var calls) && calls.ValueKind == JsonValueKind.Array)
            {
                var index = startIndex;
                foreach (var call in calls.EnumerateArray())
                {
                    if (call.ValueKind != JsonValueKind.Object) continue;
                    var name = ReadString(call, "name") ?? string.Empty;
                    if (name.Length == 0) continue;
                    batch.HasToolCalls = true;
                    JsonElement args = default;
                    if (TryGet(call, "args", out var argsEl))
                    {
                        if (argsEl.ValueKind == JsonValueKind.Object) args = argsEl;
                        else if (argsEl.ValueKind == JsonValueKind.String)
                        {
                            try
                            {
                                using var argsDoc = JsonDocument.Parse(argsEl.GetString() ?? "{}");
                                if (argsDoc.RootElement.ValueKind == JsonValueKind.Object)
                                {
                                    args = argsDoc.RootElement.Clone();
                                }
                            }
                            catch (JsonException) { }
                        }
                    }

                    var step = FromToolCall(name, args, index, prior);
                    if (step == null) continue;
                    prior.Add(step);
                    batch.Steps.Add(step);
                    index++;
                }
            }

            if (TryGet(root, "serverContent", out var sc2) && sc2.ValueKind == JsonValueKind.Object &&
                TryGet(sc2, "turnComplete", out _))
            {
                batch.Complete = true;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed frames; caller times out and falls back.
        }
        return batch;
    }

    private static PlanStep? FromToolCall(string rawName, JsonElement args, int index, List<PlanStep> prior)
    {
        var name = rawName.Trim().ToLowerInvariant();
        string S(string name1, string fallback = "") =>
            ReadString(args, name1) ?? (fallback.Length > 0 ? ReadString(args, fallback) ?? string.Empty : string.Empty);

        string action;
        var target = string.Empty;
        var text = string.Empty;
        var key = string.Empty;
        var direction = string.Empty;
        var command = string.Empty;

        switch (name)
        {
            case "open":
                action = "open";
                target = S("target") is { Length: > 0 } t ? t : S("app");
                if (target.Length == 0) target = S("url");
                break;
            case "navigate":
            case "goto":
            case "go_to":
                action = "open";
                target = S("url") is { Length: > 0 } u ? u : S("target");
                break;
            case "search":
            {
                var query = S("query", "text");
                if (ConversationContext.IsContextDependent("search " + query))
                {
                    action = "task";
                    target = "search " + query;
                    break;
                }
                action = "open";
                target = BrowserSiteTemplates.BuildSearchUrl(S("site", "target"), query);
                break;
            }
            case "play":
            {
                var query = S("query", "text");
                if (ConversationContext.IsContextDependent("play " + query))
                {
                    action = "task";
                    target = "play " + query;
                    break;
                }
                action = "open";
                target = BrowserSiteTemplates.BuildPlayUrl(query, S("site"));
                break;
            }
            case "focus":
                action = "focus";
                target = S("target") is { Length: > 0 } f ? f : S("window");
                break;
            case "click":
                action = "click";
                target = S("target") is { Length: > 0 } c ? c : S("text");
                break;
            case "type":
            case "type_text":
                action = "type";
                text = S("text") is { Length: > 0 } tx ? tx : S("target");
                break;
            case "press":
            case "key":
                action = "key";
                key = S("key") is { Length: > 0 } kk ? kk : S("target");
                break;
            case "scroll":
                action = "scroll";
                direction = S("direction") is { Length: > 0 } d ? d : S("target");
                break;
            case "say":
                action = "say";
                text = S("text") is { Length: > 0 } st ? st : S("target");
                break;
            case "task":
                action = "task";
                target = S("text") is { Length: > 0 } tt ? tt : S("target");
                break;
            case "powershell":
            case "shell":
                action = "powershell";
                command = S("command") is { Length: > 0 } cc ? cc : S("text");
                break;
            case "done":
                action = "done";
                break;
            default:
                action = name;
                target = S("target");
                text = S("text");
                break;
        }

        if (action.Length == 0) return null;
        var id = "s" + (index + 1);
        var deps = new List<string>();
        if (ActionPlanPolicy.IsInteraction(action) && prior.Count > 0)
        {
            foreach (var step in prior)
            {
                if (!string.IsNullOrEmpty(step.Id)) deps.Add(step.Id);
            }
        }

        return new PlanStep
        {
            Id = id,
            Action = action,
            Target = target ?? string.Empty,
            Text = text ?? string.Empty,
            Key = key ?? string.Empty,
            Direction = direction ?? string.Empty,
            Command = command ?? string.Empty,
            DependsOn = deps,
            Source = "model",
            Order = index,
            Reply = "",
            AllowModelFallback = true,
        };
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value)) return true;
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? ReadString(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}

/// <summary>
/// Experimental persistent Gemini Live planner connection using function
/// calling. Enabled through VOXCLICK_LIVE_PLANNER; any failure/timeout returns
/// null so the caller falls back to the existing streaming SSE planner.
/// </summary>
public sealed class GeminiLivePlanner : IDisposable
{
    private const string Endpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int _responseTimeoutMs;
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _recvCts;
    private Channel<string>? _incoming;
    private volatile bool _disposed;

    public GeminiLivePlanner(int responseTimeoutMs = 2500)
    {
        _responseTimeoutMs = Math.Clamp(responseTimeoutMs, 300, 15000);
    }

    public bool IsConnected => !_disposed && _ws != null && _ws.State == WebSocketState.Open;

    public async Task<ActionPlan?> PlanAsync(
        string apiKey,
        string? model,
        string text,
        string utteranceId,
        int revision,
        Action<ActionPlan>? onPartial,
        CancellationToken token,
        string? conversation = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(text)) return null;
        token.ThrowIfCancellationRequested();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedAsync(apiKey, model, token).ConfigureAwait(false)) return null;
            var incoming = _incoming;
            if (incoming == null) return null;

            // Drop any late frames from a previous timed-out turn.
            while (incoming.Reader.TryRead(out _)) { }

            var requestText = string.IsNullOrWhiteSpace(conversation)
                ? text
                : conversation + "\n\nUser request: " + text;
            var turn = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["clientContent"] = new Dictionary<string, object?>
                {
                    ["turns"] = new[]
                    {
                        new
                        {
                            role = "user",
                            parts = new[] { new { text = requestText } },
                        },
                    },
                    ["turnComplete"] = true,
                },
            });
            if (!await SendRawAsync(turn, token).ConfigureAwait(false)) return null;

            var steps = new List<PlanStep>();
            var reply = string.Empty;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(_responseTimeoutMs);
            while (true)
            {
                string message;
                try
                {
                    message = await incoming.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    break; // timeout: return partial steps if any, else fall back
                }
                catch (ChannelClosedException)
                {
                    break;
                }

                if (LivePlannerProtocol.ErrorMessage(message) != null) break;
                var batch = LivePlannerProtocol.ParseServerMessage(message, steps.Count, steps);
                if (batch.Steps.Count > 0)
                {
                    steps.AddRange(batch.Steps);
                    if (!string.IsNullOrWhiteSpace(batch.Reply)) reply = batch.Reply;
                    if (onPartial != null)
                    {
                        onPartial(new ActionPlan
                        {
                            UtteranceId = utteranceId,
                            Revision = revision,
                            Steps = steps.ToList(),
                            Speculative = true,
                            Reply = reply,
                        });
                    }
                }
                if (batch.Complete) break;
            }

            if (steps.Count == 0) return null;
            return new ActionPlan
            {
                UtteranceId = utteranceId,
                Revision = revision,
                Steps = steps,
                Reply = reply,
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            try { StartupLog.Note("live planner", ex.GetType().Name); } catch { }
            DisposeSocket();
            return null;
        }
        finally
        {
            try { _gate.Release(); } catch { }
        }
    }

    private async Task<bool> EnsureConnectedAsync(string apiKey, string? model, CancellationToken token)
    {
        if (IsConnected) return true;
        DisposeSocket();
        try
        {
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            var url = $"{Endpoint}?key={Uri.EscapeDataString(apiKey.Trim())}";
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connect.CancelAfter(2200);
                await ws.ConnectAsync(new Uri(url), connect.Token).ConfigureAwait(false);
            }

            var incoming = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
            _ws = ws;
            _incoming = incoming;
            _recvCts = new CancellationTokenSource();
            _ = Task.Run(() => ReceiveLoopAsync(ws, incoming.Writer, _recvCts.Token));

            if (!await SendRawAsync(LivePlannerProtocol.BuildSetupJson(model), token).ConfigureAwait(false))
            {
                DisposeSocket();
                return false;
            }

            using var setupTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            setupTimeout.CancelAfter(2500);
            while (true)
            {
                var message = await incoming.Reader.ReadAsync(setupTimeout.Token).ConfigureAwait(false);
                if (LivePlannerProtocol.IsSetupComplete(message)) return true;
                if (LivePlannerProtocol.ErrorMessage(message) != null)
                {
                    DisposeSocket();
                    return false;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            DisposeSocket();
            throw;
        }
        catch
        {
            DisposeSocket();
            return false;
        }
    }

    private async Task<bool> SendRawAsync(string json, CancellationToken token)
    {
        var ws = _ws;
        if (ws == null || ws.State != WebSocketState.Open) return false;
        var bytes = Encoding.UTF8.GetBytes(json);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
        return true;
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, ChannelWriter<string> writer, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                using var ms = new System.IO.MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (ms.Length == 0) continue;
                writer.TryWrite(Encoding.UTF8.GetString(ms.ToArray()));
            }
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            writer.TryComplete();
        }
    }

    private void DisposeSocket()
    {
        try { _recvCts?.Cancel(); } catch { }
        var ws = _ws;
        _ws = null;
        if (ws != null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).Wait(150);
                }
            }
            catch { }
            try { ws.Dispose(); } catch { }
        }
        try { _incoming?.Writer.TryComplete(); } catch { }
        _incoming = null;
        try { _recvCts?.Dispose(); } catch { }
        _recvCts = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeSocket();
        try { _gate.Dispose(); } catch { }
    }
}

public sealed class PlannerBenchmarkResult
{
    public int Iterations { get; init; }
    public double LiveP50Ms { get; init; }
    public double HttpP50Ms { get; init; }
    public bool LiveSucceeded { get; init; }
    public bool HttpSucceeded { get; init; }
    public string Preferred { get; init; } = "none";
}

/// <summary>A/B latency benchmark used to decide whether to keep Live planner preferred.</summary>
public static class PlannerBenchmark
{
    public static async Task<PlannerBenchmarkResult> RunAsync(
        Func<CancellationToken, Task<ActionPlan?>> live,
        Func<CancellationToken, Task<ActionPlan?>> http,
        int iterations = 3,
        CancellationToken token = default)
    {
        var count = Math.Clamp(iterations, 1, 25);
        var liveTimes = new List<double>();
        var httpTimes = new List<double>();
        var liveOk = true;
        var httpOk = true;

        async Task Measure(Func<CancellationToken, Task<ActionPlan?>> fn, List<double> times, Action<bool> setOk)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var plan = await fn(token).ConfigureAwait(false);
                sw.Stop();
                if (plan == null)
                {
                    setOk(false);
                    return;
                }
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                setOk(false);
            }
        }

        for (var i = 0; i < count; i++)
        {
            if (i % 2 == 0)
            {
                await Measure(live, liveTimes, ok => liveOk = ok).ConfigureAwait(false);
                await Measure(http, httpTimes, ok => httpOk = ok).ConfigureAwait(false);
            }
            else
            {
                await Measure(http, httpTimes, ok => httpOk = ok).ConfigureAwait(false);
                await Measure(live, liveTimes, ok => liveOk = ok).ConfigureAwait(false);
            }
        }

        if (liveTimes.Count == 0) liveOk = false;
        if (httpTimes.Count == 0) httpOk = false;
        var liveP50 = P50(liveTimes);
        var httpP50 = P50(httpTimes);
        var preferred = !liveOk && !httpOk
            ? "none"
            : liveOk && !httpOk
                ? "live"
                : httpOk && !liveOk
                    ? "http"
                    : liveP50 <= httpP50 ? "live" : "http";

        return new PlannerBenchmarkResult
        {
            Iterations = count,
            LiveP50Ms = liveP50,
            HttpP50Ms = httpP50,
            LiveSucceeded = liveOk,
            HttpSucceeded = httpOk,
            Preferred = preferred,
        };
    }

    private static double P50(List<double> samples)
    {
        if (samples.Count == 0) return double.PositiveInfinity;
        var sorted = samples.OrderBy(x => x).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
