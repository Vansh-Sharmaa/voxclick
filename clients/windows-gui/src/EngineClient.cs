using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace VoxClick.Windows;

/// <summary>Where the engine listens and the token its first message must carry.</summary>
public sealed record EngineEndpoint(int Port, string Token, int Pid);

public sealed record EngineHello(string Engine, int Protocol, string[] Capabilities);

public sealed record EngineSessionCreated(
    string Session,
    string Brain,
    string? Provider,
    string? Decider,
    bool VoiceLocal,
    string[] Routines);

public sealed record EngineBuddy(string State, string? Detail);

public sealed record EngineError(string Code, string Message);

public sealed record EngineDisclosure(string Scope, string? Target, string[] Recipients);

public sealed record EngineLog(string Level, string Message);

/// <summary>
/// Newline-delimited JSON over a loopback TCP socket to VoxClick-windows.exe --serve.
/// Every engine message becomes a C# event, raised on the UI dispatcher.
/// </summary>
public sealed class EngineClient : IDisposable
{
    private static readonly TimeSpan FirstBackoff = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(15);

    private readonly DispatcherQueue _dispatcher;
    private readonly Func<Task<EngineEndpoint?>>? _endpointResolver;
    private readonly Channel<string> _outbound = Channel.CreateUnbounded<string>();

    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private TcpClient? _tcp;
    private EngineEndpoint? _endpoint;
    private int _attempt;
    private volatile bool _closing;
    private bool _disposed;

    public EngineClient(DispatcherQueue dispatcher, Func<Task<EngineEndpoint?>>? endpointResolver = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _endpointResolver = endpointResolver;
    }

    public ConnectionStatus Status { get; private set; } = ConnectionStatus.Off;

    public bool IsConnected => Status == ConnectionStatus.Connected;

    public event Action<ConnectionStatus>? StatusChanged;
    public event Action<EngineHello>? HelloOk;
    public event Action<EngineSessionCreated>? SessionCreated;
    public event Action<EngineBuddy>? Buddy;
    public event Action<JsonElement>? TaskUpdated;
    /// <summary>A labelled step the brain just posted, for the live activity feed.</summary>
    public event Action<JsonElement>? Step;
    /// <summary>A recovery card emitted once on boot when a run was unfinished.</summary>
    public event Action<JsonElement>? Recovery;
    public event Action<JsonElement>? Ink;
    /// <summary>The brain is about to act on a target (click ring placement).</summary>
    public event Action<JsonElement>? Safety;
    public event Action<string>? Say;
    public event Action<JsonElement>? Confirm;
    public event Action<EngineError>? Error;
    public event Action<byte[]>? AudioOut;
    public event Action<string, JsonElement>? Live;
    public event Action<string>? Label;
    public event Action<JsonElement>? Clock;
    public event Action<string>? Stopped;
    public event Action<EngineDisclosure>? Disclosure;
    public event Action<EngineLog>? Log;
    public event Action<JsonElement>? Explain3DOpen;
    public event Action<JsonElement>? Explain3DBeat;
    public event Action<JsonElement>? ResultCard;

    /// <summary>Malformed lines and message types this build does not know.</summary>
    public event Action<string>? Unhandled;

    /// <summary>
    /// Starts the connect/hello/read loop and reconnects with backoff until
    /// <see cref="Disconnect"/>. Returns once any previous loop has stopped;
    /// connection state arrives through the events.
    /// </summary>
    public async Task ConnectAsync(EngineEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        _endpoint = endpoint;
        _closing = false;

        var previousCts = _cts;
        var previousRun = _runTask;
        previousCts?.Cancel();
        if (previousRun != null)
        {
            try
            {
                await previousRun;
            }
            catch
            {
            }
        }

        previousCts?.Dispose();
        _attempt = 0;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _runTask = Task.Run(() => RunAsync(_cts.Token), CancellationToken.None);
    }

    public void Disconnect()
    {
        _closing = true;
        _cts?.Cancel();
        CloseSocket();
        SetStatus(ConnectionStatus.Off);
    }

    // ---- GUI -> engine -------------------------------------------------

    public bool SendSessionStart(
        string brain,
        string mode,
        string? @private,
        bool driveConsent,
        string? approvalMode = null,
        string? language = null)
        => Send(new
        {
            type = "session.start",
            brain,
            mode,
            @private,
            drive_consent = driveConsent,
            strict_action_policy = true,
            approval_mode = string.IsNullOrWhiteSpace(approvalMode) ? null : approvalMode,
            language = string.IsNullOrWhiteSpace(language) ? null : language
        });

    public bool SendSessionStop() => Send(new { type = "session.stop" });

    public bool SendApprovalMode(string mode)
        => Send(new { type = "approval.set", approval_mode = mode });

    public bool SendInputText(string text, double[]? region = null, string? referenceImage = null)
        => Send(new
        {
            type = "input.text",
            text,
            region = region is { Length: 4 } ? region : null,
            reference_image = string.IsNullOrEmpty(referenceImage) ? null : referenceImage
        });

    public bool SendAudioStart() => Send(new { type = "audio.start" });

    public bool SendAudioChunk(byte[] pcm)
        => Send(new { type = "audio.chunk", pcm = Convert.ToBase64String(pcm) });

    public bool SendAudioEnd() => Send(new { type = "audio.end" });

    public bool SendConfirmReply(string id, bool accept, bool alwaysAllow = false)
        => Send(new { type = "confirm.reply", id, accept, always_allow = alwaysAllow ? true : (bool?)null });

    public bool SendLiveStart(string provider, bool speak)
        => Send(new { type = "live.start", provider, speak });

    /// <summary>Prefix-locked readAhead: prime the planner with its canonical
    /// system prompt and the speculative screen frame while the user is still
    /// speaking, so the real turn reuses the provider's cached prefix.</summary>
    public bool SendReadaheadPrime(string? frameB64 = null, string? hint = null)
    {
        var data = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(frameB64)) data["frame"] = frameB64;
        if (!string.IsNullOrEmpty(hint)) data["hint"] = hint;
        return SendData("readahead.prime", data);
    }

    /// <summary>Open (or switch the model in) the local 3D explainer stage.</summary>
    public bool SendExplain3DShow(string text, string model = "", string title = "", string note = "")
        => SendData("explain3d.show", new { text, model, title, note });

    /// <summary>Control a running live 3D lesson (pause, back, slower, ...).</summary>
    public bool SendExplain3DControl(string action)
        => SendData("explain3d.control", new { action });

    public bool SendLiveStop() => Send(new { type = "live.stop" });

    public bool SendState(string[] held, string? frontmostApp, int[] pointer, string? axFocus, bool driveConsent,
        string? frontmostWindowTitle = null)
        => Send(new
        {
            type = "state",
            held,
            frontmost_app = frontmostApp,
            frontmost_window_title = string.IsNullOrEmpty(frontmostWindowTitle) ? null : frontmostWindowTitle,
            pointer,
            // The brain's ax_focus is an element object; an empty string would
            // fail its schema, so "nothing known" is left out entirely.
            ax_focus = string.IsNullOrEmpty(axFocus) ? null : axFocus,
            drive_consent = driveConsent
        });

    public bool SendTaskAction(string type, string taskId) => Send(new { type, task_id = taskId });

    public bool SendTaskActivate(string taskId) => SendTaskAction("task.activate", taskId);

    public bool SendTaskDismiss(string taskId) => SendTaskAction("task.dismiss", taskId);

    public bool SendTaskFinish(string taskId) => SendTaskAction("task.finish", taskId);

    public bool SendTaskCancel(string taskId) => SendTaskAction("task.cancel", taskId);

    public bool SendDrawEvent(JsonElement data) => SendData("draw.event", data);

    public bool SendMemorySet(JsonElement data) => SendData("memory.set", data);

    public bool SendRoutinesSet(JsonElement data) => SendData("routines.set", data);

    public bool SendAnswerInsert(string text) => Send(new { type = "answer.insert", text });

    public bool SendShutdown() => Send(new { type = "shutdown" });

    /// <summary>Sends a message whose payload is forwarded verbatim under "data".</summary>
    public bool SendData(string type, JsonElement data)
        => Send(new { type, data });

    public bool SendData(string type, object data)
        => Send(new { type, data });

    private bool Send(object message)
    {
        if (_disposed || Status != ConnectionStatus.Connected)
        {
            return false;
        }

        string line;
        try
        {
            line = JsonSerializer.Serialize(message, message.GetType());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[engine] cannot serialize {message.GetType().Name}: {ex.Message}");
            return false;
        }

        return _outbound.Writer.TryWrite(line);
    }

    // ---- connection loop -----------------------------------------------

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient? tcp = null;
            try
            {
                SetStatus(ConnectionStatus.Connecting);

                var endpoint = await ResolveEndpointAsync(token);
                if (endpoint == null)
                {
                    throw new InvalidOperationException("no engine endpoint available");
                }

                _endpoint = endpoint;
                tcp = new TcpClient { NoDelay = true };
                _tcp = tcp;
                await tcp.ConnectAsync(IPAddress.Loopback, endpoint.Port, token);
                var stream = tcp.GetStream();

                // The hello must be the first line on the wire, so it is written
                // directly instead of going through the outbound queue.
                await WriteLineAsync(stream, JsonSerializer.Serialize(new { type = "hello", token = endpoint.Token }), token);

                // Anything queued while the socket was down belongs to a session
                // that no longer exists.
                while (_outbound.Reader.TryRead(out _)) { }

                SetStatus(ConnectionStatus.Connected);
                _attempt = 0;

                using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                var reader = ReadLoopAsync(stream, connectionCts.Token);
                var writer = WriteLoopAsync(stream, connectionCts.Token);
                await Task.WhenAny(reader, writer);
                connectionCts.Cancel();
                try { await Task.WhenAll(reader, writer); } catch { }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[engine] connection failed: {ex.Message}");
                Raise(Unhandled, $"engine connection failed: {ex.Message}");
            }
            finally
            {
                // A newer loop may already own the field; only close our own.
                if (tcp != null)
                {
                    if (ReferenceEquals(_tcp, tcp))
                    {
                        CloseSocket();
                    }
                    else
                    {
                        try { tcp.Close(); } catch { }
                    }
                }
            }

            if (token.IsCancellationRequested || _closing)
            {
                break;
            }

            SetStatus(ConnectionStatus.Unreachable);
            _attempt++;
            try
            {
                await Task.Delay(BackoffFor(_attempt), token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        SetStatus(ConnectionStatus.Off);
    }

    private static TimeSpan BackoffFor(int attempt)
    {
        var shift = Math.Clamp(attempt - 1, 0, 6);
        var ms = FirstBackoff.TotalMilliseconds * (1 << shift);
        return TimeSpan.FromMilliseconds(Math.Min(ms, MaxBackoff.TotalMilliseconds));
    }

    private async Task<EngineEndpoint?> ResolveEndpointAsync(CancellationToken token)
    {
        // A resolver owns the endpoint: a stale port must never be retried.
        if (_endpointResolver != null)
        {
            return await _endpointResolver();
        }

        token.ThrowIfCancellationRequested();
        return _endpoint;
    }

    private async Task ReadLoopAsync(NetworkStream stream, CancellationToken token)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
        while (!token.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(token);
            if (line == null)
            {
                break;
            }

            if (line.Length == 0)
            {
                continue;
            }

            Dispatch(line);
        }
    }

    private async Task WriteLoopAsync(NetworkStream stream, CancellationToken token)
    {
        await foreach (var line in _outbound.Reader.ReadAllAsync(token))
        {
            await WriteLineAsync(stream, line, token);
        }
    }

    private static async Task WriteLineAsync(NetworkStream stream, string line, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(line);
        await stream.WriteAsync(bytes, token);
        await stream.WriteAsync(new byte[] { (byte)'\n' }, token);
        await stream.FlushAsync(token);
    }

    private void CloseSocket()
    {
        try { _tcp?.Close(); } catch { }
        _tcp = null;
    }

    private void SetStatus(ConnectionStatus status)
    {
        if (Status == status)
        {
            return;
        }

        Status = status;
        Raise(StatusChanged, status);
    }

    // ---- engine -> GUI -------------------------------------------------

    private void Dispatch(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            Raise(Unhandled, $"engine sent a line that is not JSON: {ex.Message}");
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                Raise(Unhandled, "engine sent a JSON value that is not an object");
                return;
            }

            var type = Str(root, "type");
            if (type == null)
            {
                Raise(Unhandled, "engine message without a type");
                return;
            }

            switch (type)
            {
                case "hello.ok":
                    Raise(HelloOk, new EngineHello(
                        Str(root, "engine") ?? "",
                        Int(root, "protocol"),
                        StrArray(root, "capabilities")));
                    break;
                case "session.created":
                    Raise(SessionCreated, new EngineSessionCreated(
                        Str(root, "session") ?? "",
                        Str(root, "brain") ?? "",
                        Str(root, "provider"),
                        Str(root, "decider"),
                        Bool(root, "voice_local"),
                        StrArray(root, "routines")));
                    break;
                case "buddy":
                    Raise(Buddy, new EngineBuddy(Str(root, "state") ?? "", Str(root, "detail")));
                    break;
                case "task":
                    Raise(TaskUpdated, DataOf(root));
                    break;
                case "step":
                    Raise(Step, DataOf(root));
                    break;
                case "recovery":
                    Raise(Recovery, DataOf(root));
                    break;
                case "ink":
                    Raise(Ink, DataOf(root));
                    break;
                case "safety":
                    Raise(Safety, DataOf(root));
                    break;
                case "say":
                    Raise(Say, Str(root, "text") ?? "");
                    break;
                case "confirm":
                    Raise(Confirm, DataOf(root));
                    break;
                case "error":
                    Raise(Error, new EngineError(Str(root, "code") ?? "", Str(root, "message") ?? ""));
                    break;
                case "audio.out":
                    Raise(AudioOut, DecodePcm(Str(root, "pcm")));
                    break;
                case "live":
                    RaiseLive(root);
                    break;
                case "label":
                    Raise(Label, Str(root, "text") ?? "");
                    break;
                case "clock":
                    Raise(Clock, DataOf(root));
                    break;
                case "stopped":
                    Raise(Stopped, Str(root, "reason") ?? "");
                    break;
                case "disclosure":
                    Raise(Disclosure, new EngineDisclosure(
                        Str(root, "scope") ?? "",
                        Str(root, "target"),
                        StrArray(root, "recipients")));
                    break;
                case "log":
                    Raise(Log, new EngineLog(Str(root, "level") ?? "info", Str(root, "message") ?? ""));
                    break;
                case "explain3d.open":
                    Raise(Explain3DOpen, DataOf(root));
                    break;
                case "explain3d.beat":
                    Raise(Explain3DBeat, DataOf(root));
                    break;
                case "result.card":
                    Raise(ResultCard, DataOf(root));
                    break;
                default:
                    Raise(Unhandled, $"engine message type not handled: {type}");
                    break;
            }
        }
    }

    private void RaiseLive(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            Raise(Unhandled, "live message without a data object");
            return;
        }

        var kind = Str(data, "kind") ?? Str(root, "kind") ?? "";
        var payload = data.Clone();
        _dispatcher.TryEnqueue(() => Live?.Invoke(kind, payload));
    }

    private static JsonElement DataOf(JsonElement root)
    {
        // Clone so the payload outlives the JsonDocument it was parsed from.
        return root.TryGetProperty("data", out var data) ? data.Clone() : default;
    }

    private static byte[] DecodePcm(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
        {
            return Array.Empty<byte>();
        }

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return Array.Empty<byte>();
        }
    }

    private static string? Str(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool Bool(JsonElement root, string name, bool fallback = false)
        => root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;

    private static int Int(JsonElement root, string name, int fallback = 0)
        => root.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : fallback;

    private static string[] StrArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                list.Add(item.GetString() ?? "");
            }
        }

        return list.ToArray();
    }

    private void Raise<T>(Action<T>? handler, T value)
    {
        if (handler == null)
        {
            return;
        }

        _dispatcher.TryEnqueue(() => handler(value));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // The token source is left for the loop to unwind on: disposing it here
        // would make the loop's own cancellation checks throw.
        Disconnect();
    }
}
