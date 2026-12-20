using System;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Pre-connected Gemini Live transcription socket kept ready between turns.
/// The WebSocket handshake plus setupComplete exchange costs several hundred
/// milliseconds; doing it ahead of time lets a new voice session stream audio
/// the instant it starts. A fresh replacement is warmed in the background
/// whenever the ready socket is taken.
/// </summary>
public static class WarmLiveRecognizer
{
    private static readonly object Gate = new();
    private static GeminiLiveTranscriber? _ready;
    private static Task<bool>? _warming;
    private static bool _shutdown;

    public static bool HasReady
    {
        get
        {
            lock (Gate) return _ready != null && _ready.IsReady;
        }
    }

    public static void Prewarm(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return;
        var key = apiKey!.Trim();
        lock (Gate)
        {
            if (_shutdown) return;
            if (_ready != null && _ready.IsReady) return;
            if (_warming != null && !_warming.IsCompleted) return;
            _warming = WarmAsync(key);
        }
    }

    private static async Task<bool> WarmAsync(string apiKey)
    {
        var live = new GeminiLiveTranscriber();
        var ok = false;
        try { ok = await live.StartAsync(apiKey).ConfigureAwait(false); }
        catch { ok = false; }
        if (!ok)
        {
            try { live.Dispose(); } catch { }
            lock (Gate) { _warming = null; }
            return false;
        }

        GeminiLiveTranscriber? stale = null;
        bool accepted;
        lock (Gate)
        {
            _warming = null;
            if (_shutdown || (_ready != null && _ready.IsReady))
            {
                accepted = false;
            }
            else
            {
                accepted = true;
                stale = _ready;
                _ready = live;
            }
        }
        if (!accepted)
        {
            try { live.Dispose(); } catch { }
            return false;
        }
        if (stale != null)
        {
            try { stale.Dispose(); } catch { }
        }
        return true;
    }

    /// <summary>
    /// Returns a ready transcriber (the pre-warmed one if alive, otherwise a
    /// fresh connection). Caller owns and disposes it.
    /// </summary>
    public static async Task<GeminiLiveTranscriber?> TakeAsync(string? apiKey)
    {
        Task<bool>? warming = null;
        GeminiLiveTranscriber? taken = null;
        GeminiLiveTranscriber? dead = null;
        lock (Gate)
        {
            if (_shutdown) return null;
            if (_ready != null)
            {
                if (_ready.IsReady)
                {
                    taken = _ready;
                    _ready = null;
                }
                else
                {
                    dead = _ready;
                    _ready = null;
                }
            }
            else if (_warming != null && !_warming.IsCompleted)
            {
                warming = _warming;
            }
        }
        if (dead != null)
        {
            var toDispose = dead;
            _ = Task.Run(() => { try { toDispose.Dispose(); } catch { } });
        }
        if (taken != null)
        {
            Prewarm(apiKey);
            return taken;
        }
        if (warming != null)
        {
            try { await Task.WhenAny(warming, Task.Delay(1500)).ConfigureAwait(false); } catch { }
            lock (Gate)
            {
                if (_ready != null && _ready.IsReady)
                {
                    taken = _ready;
                    _ready = null;
                }
            }
            if (taken != null)
            {
                Prewarm(apiKey);
                return taken;
            }
        }
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        var fresh = new GeminiLiveTranscriber();
        var ok = false;
        try { ok = await fresh.StartAsync(apiKey!).ConfigureAwait(false); }
        catch { ok = false; }
        if (ok)
        {
            Prewarm(apiKey);
            return fresh;
        }
        try { fresh.Dispose(); } catch { }
        return null;
    }

    public static void Shutdown()
    {
        GeminiLiveTranscriber? ready;
        lock (Gate)
        {
            _shutdown = true;
            ready = _ready;
            _ready = null;
        }
        if (ready != null)
        {
            try { ready.Dispose(); } catch { }
        }
    }
}
