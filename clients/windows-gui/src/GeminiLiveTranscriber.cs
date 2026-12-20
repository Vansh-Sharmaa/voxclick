using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Assembles possibly incremental <c>inputTranscription</c> server chunks into
/// one cumulative final transcript without duplicating repeated snapshots.
/// </summary>
internal sealed class LiveTranscriptAccumulator
{
    private readonly object _gate = new();
    private string _current = "";
    private string _lastChunk = "";

    public string Current
    {
        get { lock (_gate) return _current; }
    }

    public string Append(string? chunk, out bool changed)
    {
        var text = (chunk ?? string.Empty).Trim();
        lock (_gate)
        {
            changed = false;
            if (text.Length == 0) return _current;
            if (text == _lastChunk || _current == text) return _current;
            if (_current.Length == 0)
            {
                _current = text;
                _lastChunk = text;
                changed = true;
                return _current;
            }
            if (text.StartsWith(_current, StringComparison.Ordinal))
            {
                // Cumulative snapshot from the server.
                if (text.Length > _current.Length)
                {
                    _current = text;
                    _lastChunk = text;
                    changed = true;
                }
                return _current;
            }
            if (_current.EndsWith(text, StringComparison.Ordinal))
            {
                _lastChunk = text;
                return _current;
            }
            _current = _current + " " + text;
            _lastChunk = text;
            changed = true;
            return _current;
        }
    }
}

/// <summary>
/// One-shot finalization signal for a live utterance: either a final transcript
/// or turn completion arrives, or the socket closes first. First signal wins.
/// </summary>
internal sealed class LiveFinalizationGate
{
    private readonly TaskCompletionSource<bool> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsCompleted => _tcs.Task.IsCompleted;

    public void SignalFinal() => _tcs.TrySetResult(true);

    public void SignalClosed() => _tcs.TrySetResult(false);

    public bool WaitForFinal(int timeoutMs)
    {
        if (!_tcs.Task.Wait(Math.Max(0, timeoutMs))) return false;
        return _tcs.Task.Result;
    }
}

/// <summary>
/// Real-time streaming speech-to-text over Gemini Live
/// (<c>BidiGenerateContent</c>) using the dedicated transcribe model. Audio is
/// pushed as raw 16 kHz mono PCM16 chunks and the server answers with
/// <c>interimInputTranscription</c> snapshots of the growing utterance (about
/// twice a second) plus a final <c>inputTranscription</c> once the audio ends.
/// No local speech model, no Windows speech service, and the microphone is
/// captured separately (see <see cref="StreamingMicCapture"/>) so any input
/// device — including a plugged-in headset — works.
/// </summary>
public sealed class GeminiLiveTranscriber : IDisposable
{
    public const string DefaultModel = "gemini-3.5-transcribe-live";

    private const string Endpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    private const int SetupTimeoutMs = 6000;

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly TaskCompletionSource<bool> _setupTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly LiveFinalizationGate _finalGate = new();

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _recvLoop;
    private volatile bool _closed;
    private volatile bool _stopping;
    private volatile bool _disposed;
    private volatile bool _closedRaised;
    private volatile bool _setupComplete;
    private string _lastError = "";
    private readonly LiveTranscriptAccumulator _finalTranscript = new();

    /// <summary>Growing cumulative transcript snapshot while the user is still talking.</summary>
    public event Action<string>? Interim;

    /// <summary>Final transcript for the utterance, emitted after the audio stream ends.</summary>
    public event Action<string>? Final;

    /// <summary>Raised once when the socket ends without an explicit local stop.</summary>
    public event Action<string>? Closed;

    public bool IsOpen => _ws != null && _ws.State == WebSocketState.Open && !_closed;

    /// <summary>True once setupComplete arrived and the socket is still open.</summary>
    public bool IsReady => _setupComplete && IsOpen;

    public string LastError => _lastError;

    /// <summary>Connects, sends the transcription setup and waits for setupComplete.</summary>
    public async Task<bool> StartAsync(string apiKey, string? model = null, CancellationToken token = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(apiKey)) return false;
        try
        {
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            var url = $"{Endpoint}?key={Uri.EscapeDataString(apiKey.Trim())}";

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connectCts.CancelAfter(SetupTimeoutMs);
                await ws.ConnectAsync(new Uri(url), connectCts.Token).ConfigureAwait(false);
            }

            _ws = ws;
            _cts = new CancellationTokenSource();
            _recvLoop = Task.Run(() => ReceiveLoopAsync(ws, _cts.Token));

            var modelName = string.IsNullOrWhiteSpace(model) ? DefaultModel : model!.Trim();
            if (!modelName.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            {
                modelName = "models/" + modelName;
            }

            // Verified minimal setup for the transcribe-live model: automatic
            // voice activity detection is on by default, which is what we want
            // for push-to-talk streaming.
            var setup =
                "{\"setup\":{\"model\":\"" + modelName + "\",\"inputAudioTranscription\":{}}}";
            await SendRawAsync(setup, token).ConfigureAwait(false);

            var completed = await Task.WhenAny(_setupTcs.Task, Task.Delay(SetupTimeoutMs, token)).ConfigureAwait(false);
            if (completed != _setupTcs.Task)
            {
                _lastError = "setup timeout";
                StartupLog.Note("live stt", "setup timeout");
                DisposeSocket();
                return false;
            }
            var ok = _setupTcs.Task.Result;
            if (!ok)
            {
                StartupLog.Note("live stt", $"setup failed: {_lastError}");
                DisposeSocket();
                return false;
            }

            StartupLog.Note("live stt", $"ready model={modelName}");
            return true;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            StartupLog.Write("live stt start", ex);
            DisposeSocket();
            return false;
        }
    }

    /// <summary>Sends one PCM16 mono 16 kHz chunk. Fire-and-forget safe: never throws.</summary>
    public async Task SendAudioAsync(byte[] pcm16, CancellationToken token = default)
    {
        if (pcm16 == null || pcm16.Length == 0 || _closed || _disposed) return;
        var ws = _ws;
        if (ws == null || ws.State != WebSocketState.Open) return;
        try
        {
            var payload =
                "{\"realtimeInput\":{\"audio\":{\"mimeType\":\"audio/pcm;rate=16000\",\"data\":\"" +
                Convert.ToBase64String(pcm16) + "\"}}}";
            await SendRawAsync(payload, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_stopping && !_disposed) StartupLog.Write("live stt send", ex);
        }
    }

    private async Task SendRawAsync(string json, CancellationToken token)
    {
        var ws = _ws;
        if (ws == null || ws.State != WebSocketState.Open) return;
        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token)
                    .ConfigureAwait(false);
            }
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
                        _setupTcs.TrySetResult(false);
                        _finalGate.SignalClosed();
                        if (!_stopping && !_disposed) RaiseClosed("server-closed");
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (ms.Length == 0) continue;
                var json = Encoding.UTF8.GetString(ms.ToArray());
                HandleMessage(json);
            }
        }
        catch (OperationCanceledException)
        {
            // Local stop.
        }
        catch (Exception ex)
        {
            if (!_stopping && !_disposed)
            {
                _lastError = ex.Message;
                StartupLog.Write("live stt recv", ex);
                RaiseClosed("error");
            }
        }
        finally
        {
            _closed = true;
            _setupTcs.TrySetResult(false);
            _finalGate.SignalClosed();
        }
    }

    internal void HandleMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("setupComplete", out _))
            {
                _setupComplete = true;
                _setupTcs.TrySetResult(true);
                return;
            }

            if (root.TryGetProperty("error", out var err))
            {
                var msg = err.TryGetProperty("message", out var m) ? m.GetString() ?? "error" : "error";
                _lastError = msg;
                StartupLog.Note("live stt", $"server error: {msg}");
                _setupTcs.TrySetResult(false);
                _finalGate.SignalClosed();
                _closed = true;
                if (!_stopping && !_disposed) RaiseClosed("server-error");
                return;
            }

            if (root.TryGetProperty("serverContent", out var sc) && sc.ValueKind == JsonValueKind.Object)
            {
                if (sc.TryGetProperty("interimInputTranscription", out var interim) &&
                    interim.ValueKind == JsonValueKind.Object &&
                    interim.TryGetProperty("text", out var it) && it.ValueKind == JsonValueKind.String)
                {
                    var text = it.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        try { Interim?.Invoke(text!); } catch { }
                    }
                }

                if (sc.TryGetProperty("inputTranscription", out var final) &&
                    final.ValueKind == JsonValueKind.Object &&
                    final.TryGetProperty("text", out var ft) && ft.ValueKind == JsonValueKind.String)
                {
                    var text = ft.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        var combined = _finalTranscript.Append(text, out var changed);
                        _finalGate.SignalFinal();
                        if (changed && combined.Length > 0)
                        {
                            try { Final?.Invoke(combined); } catch { }
                        }
                    }
                }

                if (sc.TryGetProperty("turnComplete", out var tc) && tc.ValueKind == JsonValueKind.True)
                {
                    _finalGate.SignalFinal();
                }
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write("live stt parse", ex);
        }
    }

    private void RaiseClosed(string reason)
    {
        if (_closedRaised) return;
        _closedRaised = true;
        try { Closed?.Invoke(reason); } catch { }
    }

    /// <summary>
    /// Ends the utterance: flushes buffered audio, waits briefly for the final
    /// transcript, then closes the socket. Safe to call more than once.
    /// </summary>
    public void Finish(int finalizeTimeoutMs = 550)
    {
        if (_stopping) return;
        _stopping = true;
        try
        {
            if (IsOpen)
            {
                SendRawAsync("{\"realtimeInput\":{\"audioStreamEnd\":true}}", CancellationToken.None)
                    .Wait(300);
                _finalGate.WaitForFinal(Math.Max(150, finalizeTimeoutMs));
            }
        }
        catch
        {
            // Timeout or socket gone: close anyway.
        }

        DisposeSocket();
    }

    private void DisposeSocket()
    {
        try { _cts?.Cancel(); } catch { }
        var ws = _ws;
        _ws = null;
        if (ws != null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).Wait(250);
                }
            }
            catch { }
            try { ws.Dispose(); } catch { }
        }
        try { _recvLoop?.Wait(300); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        _recvLoop = null;
        _setupComplete = false;
        _closed = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;
        DisposeSocket();
        try { _sendLock.Dispose(); } catch { }
    }
}
