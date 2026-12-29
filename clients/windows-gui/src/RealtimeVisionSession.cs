using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>Why a live vision session is asking the caller to fall back to GeminiClient.</summary>
public enum RealtimeVisionFallbackReason
{
    None,
    Disabled,
    MissingApiKey,
    ConnectFailed,
    Disconnected,
    ServerError,
}

/// <summary>
/// Persistent Gemini Live WebSocket (<c>BidiGenerateContent</c>) screen-vision
/// session for Path A. Streams change-gated JPEG screen frames via
/// <see cref="SendFrameIfChangedAsync"/> and emits complete action lines via
/// <see cref="ActionLineReceived"/> as model tokens arrive.
/// </summary>
public sealed class RealtimeVisionSession : IAsyncDisposable
{
    public const string DefaultModel = "gemini-2.5-flash";

    private const string Endpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    private const int DefaultMaxWidth = 1024;
    private const int DefaultMaxHeight = 576;
    private const int DefaultJpegQuality = 60;
    private const int ConnectTimeoutMs = 4000;
    private const int SetupTimeoutMs = 6000;

    private static readonly ImageCodecInfo? JpegCodec =
        Array.Find(ImageCodecInfo.GetImageEncoders(), static c => c.MimeType == "image/jpeg");

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly object _lineGate = new();
    private readonly StringBuilder _lineBuffer = new();

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _recvCts;
    private Task? _recvLoop;
    private TaskCompletionSource<bool>? _setupTcs;
    private TaskCompletionSource<bool>? _turnTcs;

    private long _lastFrameHash;
    private volatile bool _setupComplete;
    private volatile bool _closed;
    private volatile bool _disposed;
    private string _lastError = string.Empty;
    private int _fallbackSignaled;

    /// <summary>Raised for each complete non-empty line streamed by the model (and any trailing text on turn completion).</summary>
    public event Action<string>? ActionLineReceived;

    /// <summary>Raised for raw text deltas streamed by the model before line splitting.</summary>
    public event Action<string>? TextDeltaReceived;

    /// <summary>Raised when the server signals <c>turnComplete</c>.</summary>
    public event Action? TurnCompleted;

    /// <summary>Raised when the WebSocket closes unexpectedly or encounters an error.</summary>
    public event Action<string>? Closed;

    /// <summary>
    /// Raised once per failed connection/attempt so the caller can safely fall
    /// back to <see cref="GeminiClient"/>: <c>ConnectAsync</c> returned false
    /// or an established socket disconnected or reported a server error.
    /// </summary>
    public event Action<RealtimeVisionFallbackReason, string>? FallbackRequested;

    /// <summary>Last reason the session asked the caller to fall back; <see cref="RealtimeVisionFallbackReason.None"/> when healthy.</summary>
    public RealtimeVisionFallbackReason FallbackReasonKind { get; private set; } = RealtimeVisionFallbackReason.None;

    /// <summary>Human-readable detail for <see cref="FallbackReasonKind"/>.</summary>
    public string FallbackReason { get; private set; } = string.Empty;

    /// <summary>True when the caller should stop using this session and use GeminiClient.</summary>
    public bool NeedsFallback => FallbackReasonKind != RealtimeVisionFallbackReason.None;

    public bool IsConnected => !_disposed && !_closed && _ws != null && _ws.State == WebSocketState.Open;

    public bool IsReady => _setupComplete && IsConnected;

    public string LastError => _lastError;

    public long LastFrameHash => Volatile.Read(ref _lastFrameHash);

    /// <summary>
    /// Opens the <c>BidiGenerateContent</c> WebSocket, sends the session setup
    /// payload, and waits for <c>setupComplete</c>. Safe to call if already ready.
    /// </summary>
    public async Task<bool> ConnectAsync(
        string apiKey,
        string? model = null,
        string? systemInstruction = null,
        CancellationToken token = default)
    {
        if (_disposed) return false;
        ResetFallbackSignal();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _lastError = "missing Gemini API key";
            RaiseFallback(RealtimeVisionFallbackReason.MissingApiKey, _lastError);
            return false;
        }

        await _lifecycleLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_disposed) return false;
            if (IsReady) return true;

            await CloseSocketCoreAsync().ConfigureAwait(false);

            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            var url = $"{Endpoint}?key={Uri.EscapeDataString(apiKey.Trim())}";

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connectCts.CancelAfter(ConnectTimeoutMs);
                await ws.ConnectAsync(new Uri(url), connectCts.Token).ConfigureAwait(false);
            }

            var setupTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ws = ws;
            _closed = false;
            _setupComplete = false;
            _lastError = string.Empty;
            _setupTcs = setupTcs;
            _recvCts = new CancellationTokenSource();
            _recvLoop = Task.Run(() => ReceiveLoopAsync(ws, _recvCts.Token));

            var setupJson = BuildSetupJson(model, systemInstruction);
            if (!await SendRawAsync(setupJson, token).ConfigureAwait(false))
            {
                _lastError = "failed to send setup";
                RaiseFallback(RealtimeVisionFallbackReason.ConnectFailed, _lastError);
                await CloseSocketCoreAsync().ConfigureAwait(false);
                return false;
            }

            using var setupTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            setupTimeout.CancelAfter(SetupTimeoutMs);
            try
            {
                var ok = await setupTcs.Task.WaitAsync(setupTimeout.Token).ConfigureAwait(false);
                if (!ok)
                {
                    RaiseFallback(
                        RealtimeVisionFallbackReason.ConnectFailed,
                        string.IsNullOrWhiteSpace(_lastError) ? "setup failed" : _lastError);
                    await CloseSocketCoreAsync().ConfigureAwait(false);
                    return false;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                _lastError = "setup timeout";
                RaiseFallback(RealtimeVisionFallbackReason.ConnectFailed, _lastError);
                StartupLog.Note("live vision", "setup timeout");
                await CloseSocketCoreAsync().ConfigureAwait(false);
                return false;
            }

            StartupLog.Note("live vision", $"ready model={NormalizeModel(model)}");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await CloseSocketCoreAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            RaiseFallback(RealtimeVisionFallbackReason.ConnectFailed, ex.Message);
            StartupLog.Write("live vision connect", ex);
            await CloseSocketCoreAsync().ConfigureAwait(false);
            return false;
        }
        finally
        {
            try { _lifecycleLock.Release(); } catch { }
        }
    }

    /// <summary>
    /// Checks <see cref="ScreenDiff.CaptureHash"/> for <paramref name="bounds"/>
    /// and skips JPEG encoding and sending when the screen is unchanged.
    /// Returns <c>true</c> if a new frame was encoded and sent.
    /// </summary>
    public async Task<bool> SendFrameIfChangedAsync(
        global::Windows.Graphics.RectInt32 bounds,
        int maxWidth = DefaultMaxWidth,
        int maxHeight = DefaultMaxHeight,
        int quality = DefaultJpegQuality,
        bool force = false,
        CancellationToken token = default)
    {
        if (_disposed || !IsReady) return false;
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;

        var hash = ScreenDiff.CaptureHash(bounds);
        if (!force && hash != 0 && hash == Volatile.Read(ref _lastFrameHash))
        {
            return false;
        }

        byte[] jpegBytes;
        try
        {
            jpegBytes = CaptureJpegBytes(bounds, maxWidth, maxHeight, quality);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            StartupLog.Write("live vision capture", ex);
            return false;
        }

        if (jpegBytes.Length == 0) return false;

        var payload = BuildRealtimeImageJson(Convert.ToBase64String(jpegBytes));
        if (!await SendRawAsync(payload, token).ConfigureAwait(false))
        {
            return false;
        }

        if (hash != 0)
        {
            Volatile.Write(ref _lastFrameHash, hash);
        }
        return true;
    }

    /// <summary>
    /// Sends a pre-encoded JPEG frame (e.g. from a caller-managed capture) if
    /// its <paramref name="frameHash"/> differs from the last sent frame.
    /// </summary>
    public async Task<bool> SendEncodedFrameIfChangedAsync(
        string jpegBase64,
        long frameHash,
        bool force = false,
        CancellationToken token = default)
    {
        if (_disposed || !IsReady || string.IsNullOrEmpty(jpegBase64)) return false;
        if (!force && frameHash != 0 && frameHash == Volatile.Read(ref _lastFrameHash))
        {
            return false;
        }

        var payload = BuildRealtimeImageJson(jpegBase64);
        if (!await SendRawAsync(payload, token).ConfigureAwait(false))
        {
            return false;
        }

        if (frameHash != 0)
        {
            Volatile.Write(ref _lastFrameHash, frameHash);
        }
        return true;
    }

    /// <summary>Resets the change-detection hash so the next frame is always sent.</summary>
    public void ResetFrameGate() => Volatile.Write(ref _lastFrameHash, 0);

    /// <summary>
    /// Sends a user text turn (<c>clientContent</c>) to start or continue a
    /// vision turn. Optionally resets the line buffer for the new turn.
    /// </summary>
    public async Task<bool> SendPromptAsync(
        string prompt,
        bool turnComplete = true,
        CancellationToken token = default)
    {
        if (_disposed || !IsReady || string.IsNullOrWhiteSpace(prompt)) return false;

        lock (_lineGate)
        {
            _lineBuffer.Clear();
        }
        _turnTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["clientContent"] = new Dictionary<string, object?>
            {
                ["turns"] = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = prompt } },
                    },
                },
                ["turnComplete"] = turnComplete,
            },
        });

        return await SendRawAsync(payload, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for the current turn's <c>turnComplete</c> signal (or timeout/close).
    /// </summary>
    public async Task<bool> WaitForTurnCompleteAsync(int timeoutMs = 15000, CancellationToken token = default)
    {
        var tcs = _turnTcs;
        if (tcs == null) return false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(Math.Max(100, timeoutMs));
        try
        {
            return await tcs.Task.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }

    internal static string BuildSetupJson(string? model = null, string? systemInstruction = null)
    {
        var setup = new Dictionary<string, object?>
        {
            ["model"] = NormalizeModel(model),
            ["generationConfig"] = new Dictionary<string, object?>
            {
                ["responseModalities"] = new[] { "TEXT" },
            },
        };

        if (!string.IsNullOrWhiteSpace(systemInstruction))
        {
            setup["systemInstruction"] = new Dictionary<string, object?>
            {
                ["parts"] = new[] { new { text = systemInstruction } },
            };
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["setup"] = setup });
    }

    internal static string BuildRealtimeImageJson(string jpegBase64)
    {
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["realtimeInput"] = new Dictionary<string, object?>
            {
                ["mediaChunks"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["mimeType"] = "image/jpeg",
                        ["data"] = jpegBase64,
                    },
                },
            },
        });
    }

    private static string NormalizeModel(string? model)
    {
        var value = string.IsNullOrWhiteSpace(model) ? DefaultModel : model!.Trim();
        return value.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? value
            : "models/" + value;
    }

    private static byte[] CaptureJpegBytes(
        global::Windows.Graphics.RectInt32 bounds,
        int maxWidth,
        int maxHeight,
        int quality)
    {
        maxWidth = Math.Max(1, maxWidth);
        maxHeight = Math.Max(1, maxHeight);
        quality = Math.Clamp(quality, 1, 100);

        var scale = Math.Min(1.0, Math.Min((double)maxWidth / bounds.Width, (double)maxHeight / bounds.Height));
        var w = Math.Max(1, (int)Math.Round(bounds.Width * scale));
        var h = Math.Max(1, (int)Math.Round(bounds.Height * scale));

        using var src = new Bitmap(bounds.Width, bounds.Height);
        using (var g = Graphics.FromImage(src))
        {
            g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, new Size(bounds.Width, bounds.Height));
        }

        using var dst = new Bitmap(w, h);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
            g.SmoothingMode = SmoothingMode.None;
            g.DrawImage(src, 0, 0, w, h);
        }

        using var ms = new MemoryStream();
        if (JpegCodec != null)
        {
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
            dst.Save(ms, JpegCodec, ep);
        }
        else
        {
            dst.Save(ms, ImageFormat.Jpeg);
        }

        return ms.ToArray();
    }

    private async Task<bool> SendRawAsync(string json, CancellationToken token)
    {
        var ws = _ws;
        if (_disposed || _closed || ws == null || ws.State != WebSocketState.Open) return false;

        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_disposed || _closed || ws.State != WebSocketState.Open) return false;
            await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token)
                .ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            if (!_disposed)
            {
                _closed = true;
                RaiseFallback(
                    _setupComplete ? RealtimeVisionFallbackReason.Disconnected : RealtimeVisionFallbackReason.ConnectFailed,
                    ex.Message);
                StartupLog.Write("live vision send", ex);
            }
            return false;
        }
        finally
        {
            try { _sendLock.Release(); } catch { }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _closed = true;
                        _setupTcs?.TrySetResult(false);
                        _turnTcs?.TrySetResult(false);
                        if (!_disposed)
                        {
                            RaiseFallback(
                                _setupComplete ? RealtimeVisionFallbackReason.Disconnected : RealtimeVisionFallbackReason.ConnectFailed,
                                "server-closed");
                            RaiseClosed("server-closed");
                        }
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (ms.Length == 0) continue;
                HandleMessage(Encoding.UTF8.GetString(ms.ToArray()));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                _lastError = ex.Message;
                RaiseFallback(
                    _setupComplete ? RealtimeVisionFallbackReason.Disconnected : RealtimeVisionFallbackReason.ConnectFailed,
                    ex.Message);
                StartupLog.Write("live vision recv", ex);
                RaiseClosed("error");
            }
        }
        finally
        {
            _closed = true;
            _setupTcs?.TrySetResult(false);
            _turnTcs?.TrySetResult(false);
        }
    }

    internal void HandleMessage(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (TryGet(root, "setupComplete", out _))
            {
                _setupComplete = true;
                _setupTcs?.TrySetResult(true);
                return;
            }

            if (TryGet(root, "error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                var msg = ReadString(err, "message") ?? "server error";
                _lastError = msg;
                StartupLog.Note("live vision", $"server error: {msg}");
                _closed = true;
                _setupTcs?.TrySetResult(false);
                _turnTcs?.TrySetResult(false);
                if (!_disposed)
                {
                    RaiseFallback(RealtimeVisionFallbackReason.ServerError, msg);
                    RaiseClosed("server-error");
                }
                return;
            }

            if (!TryGet(root, "serverContent", out var sc) || sc.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (TryGet(sc, "modelTurn", out var modelTurn) &&
                modelTurn.ValueKind == JsonValueKind.Object &&
                TryGet(modelTurn, "parts", out var parts) &&
                parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.ValueKind != JsonValueKind.Object) continue;
                    if (TryGet(part, "thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                    {
                        continue;
                    }
                    var delta = ReadString(part, "text");
                    if (!string.IsNullOrEmpty(delta))
                    {
                        AppendTextDelta(delta!);
                    }
                }
            }

            if (TryGet(sc, "outputTranscription", out var outT) && outT.ValueKind == JsonValueKind.Object)
            {
                var text = ReadString(outT, "text");
                if (!string.IsNullOrEmpty(text))
                {
                    AppendTextDelta(text!);
                }
            }

            if ((TryGet(sc, "turnComplete", out var tc) && tc.ValueKind == JsonValueKind.True) ||
                (TryGet(sc, "generationComplete", out var gc) && gc.ValueKind == JsonValueKind.True))
            {
                FlushRemainingLine();
                _turnTcs?.TrySetResult(true);
                try { TurnCompleted?.Invoke(); } catch { }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed frames.
        }
        catch (Exception ex)
        {
            StartupLog.Write("live vision parse", ex);
        }
    }

    private void AppendTextDelta(string delta)
    {
        try { TextDeltaReceived?.Invoke(delta); } catch { }

        List<string>? completedLines = null;
        lock (_lineGate)
        {
            _lineBuffer.Append(delta);
            while (true)
            {
                var current = _lineBuffer.ToString();
                var nl = current.IndexOf('\n');
                if (nl < 0) break;

                var line = current[..nl].TrimEnd('\r').Trim();
                _lineBuffer.Remove(0, nl + 1);
                if (line.Length > 0)
                {
                    completedLines ??= new List<string>();
                    completedLines.Add(line);
                }
            }
        }

        if (completedLines == null) return;
        foreach (var line in completedLines)
        {
            try { ActionLineReceived?.Invoke(line); } catch { }
        }
    }

    private void FlushRemainingLine()
    {
        string remaining;
        lock (_lineGate)
        {
            remaining = _lineBuffer.ToString().TrimEnd('\r').Trim();
            _lineBuffer.Clear();
        }
        if (remaining.Length > 0)
        {
            try { ActionLineReceived?.Invoke(remaining); } catch { }
        }
    }

    private void RaiseClosed(string reason)
    {
        try { Closed?.Invoke(reason); } catch { }
    }

    private void ResetFallbackSignal()
    {
        FallbackReasonKind = RealtimeVisionFallbackReason.None;
        FallbackReason = string.Empty;
        Interlocked.Exchange(ref _fallbackSignaled, 0);
    }

    private void RaiseFallback(RealtimeVisionFallbackReason reason, string? detail)
    {
        FallbackReasonKind = reason;
        FallbackReason = string.IsNullOrWhiteSpace(detail) ? reason.ToString() : detail.Trim();
        if (Interlocked.Exchange(ref _fallbackSignaled, 1) == 1) return;
        try { FallbackRequested?.Invoke(reason, FallbackReason); } catch { }
    }

    private async Task CloseSocketCoreAsync()
    {
        try { _recvCts?.Cancel(); } catch { }

        var ws = _ws;
        _ws = null;
        _closed = true;
        _setupComplete = false;
        _setupTcs?.TrySetResult(false);
        _turnTcs?.TrySetResult(false);

        if (ws != null)
        {
            try
            {
                if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", closeCts.Token)
                        .ConfigureAwait(false);
                }
            }
            catch
            {
                // Best-effort close.
            }
            try { ws.Dispose(); } catch { }
        }

        var recvLoop = _recvLoop;
        _recvLoop = null;
        if (recvLoop != null)
        {
            try
            {
                await recvLoop.WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort wait.
            }
        }

        try { _recvCts?.Dispose(); } catch { }
        _recvCts = null;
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

    /// <summary>True when the caller explicitly opted into the live vision session.</summary>
    public static bool IsOptedIn(SettingsManager? settings = null) => RealtimeVisionCapability.IsEnabled(settings);

    /// <summary>Factory: returns a session only when the capability is enabled.</summary>
    public static RealtimeVisionSession? TryCreate(bool? enabled = null, SettingsManager? settings = null)
        => RealtimeVisionCapability.TryCreate(enabled, settings);

    /// <summary>
    /// Opt-in connect helper. Returns null when disabled, unconfigured, or
    /// <see cref="ConnectAsync"/> fails so the caller can use GeminiClient.
    /// </summary>
    public static Task<RealtimeVisionSession?> TryConnectAsync(
        string? apiKey,
        string? model = null,
        string? systemInstruction = null,
        bool? enabled = null,
        SettingsManager? settings = null,
        CancellationToken token = default)
        => RealtimeVisionCapability.TryConnectAsync(apiKey, model, systemInstruction, enabled, settings, token);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _fallbackSignaled = 1;

        await CloseSocketCoreAsync().ConfigureAwait(false);

        try { _sendLock.Dispose(); } catch { }
        try { _lifecycleLock.Dispose(); } catch { }
    }
}

/// <summary>
/// Opt-in capability gate and factory for <see cref="RealtimeVisionSession"/>.
/// Disabled by default; enable with <c>VOXCLICK_REALTIME_VISION=1</c> or the
/// <c>featureRealtimeVision</c> setting. Callers that get a null session, or
/// whose session raises <see cref="RealtimeVisionSession.FallbackRequested"/> / sets
/// <see cref="RealtimeVisionSession.NeedsFallback"/>, should fall back to GeminiClient.
/// </summary>
public static class RealtimeVisionCapability
{
    public const string EnabledEnvVar = "VOXCLICK_REALTIME_VISION";
    public const string EnabledSettingKey = "featureRealtimeVision";

    public static bool IsEnabled(SettingsManager? settings = null)
    {
        var raw = Environment.GetEnvironmentVariable(EnabledEnvVar);
        if (!string.IsNullOrWhiteSpace(raw)) return SpeedFlags.ParseBool(raw, false);
        return settings?.GetBool(EnabledSettingKey, false) ?? false;
    }

    public static RealtimeVisionSession? TryCreate(bool? enabled = null, SettingsManager? settings = null)
        => (enabled ?? IsEnabled(settings)) ? new RealtimeVisionSession() : null;

    public static async Task<RealtimeVisionSession?> TryConnectAsync(
        string? apiKey,
        string? model = null,
        string? systemInstruction = null,
        bool? enabled = null,
        SettingsManager? settings = null,
        CancellationToken token = default)
    {
        if (!(enabled ?? IsEnabled(settings))) return null;
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        var session = new RealtimeVisionSession();
        try
        {
            if (await session.ConnectAsync(apiKey, model, systemInstruction, token).ConfigureAwait(false))
                return session;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch
        {
            // ConnectAsync already reports its own failure via FallbackRequested.
        }
        await session.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    /// <summary>True when a caller holding this session should use GeminiClient instead.</summary>
    public static bool ShouldFallBack(RealtimeVisionSession? session)
        => session == null || session.NeedsFallback || !session.IsReady;
}
