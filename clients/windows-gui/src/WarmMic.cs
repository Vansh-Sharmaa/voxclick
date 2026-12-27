using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Long-lived microphone capture shared by every push-to-talk turn. Keeping
/// the AudioGraph open between turns removes the device-open cost from each
/// key press, and a small pre-roll ring lets a new session start streaming
/// immediately so the first word is never clipped.
/// </summary>
public static class WarmMic
{
    private const int PreRollChunks = 4;

    private static readonly object Gate = new();
    private static readonly List<byte[]> Ring = new();
    private static readonly List<Action<byte[]>> Listeners = new();
    private static StreamingMicCapture? _capture;
    private static Action<byte[]>? _hook;
    private static Task<bool>? _starting;
    private static Task? _watchdog;
    private static long _lastChunkTick;
    private static readonly WarmMicEpoch Epoch = new();
    private static bool _releaseWhenIdle;

    public static bool IsActive => _capture?.IsActive == true;
    public static double Level => _capture?.Level ?? 0;
    public static string DeviceName => _capture?.DeviceName ?? "";

    /// <summary>Raised once when the shared capture dies or the device disappears.</summary>
    public static event Action? CaptureLost;

    public static async Task<bool> EnsureStartedAsync()
    {
        Task<bool> task;
        lock (Gate)
        {
            _releaseWhenIdle = false;
            if (_capture != null && _capture.IsActive) return true;
            if (_starting != null && !_starting.IsCompleted)
            {
                task = _starting;
            }
            else
            {
                Ring.Clear();
                var epoch = Epoch.Begin();
                _starting = StartCoreAsync(epoch);
                task = _starting;
            }
        }
        return await task.ConfigureAwait(false);
    }

    private static async Task<bool> StartCoreAsync(long generation)
    {
        var capture = new StreamingMicCapture();
        Action<byte[]> hook = chunk => OnChunk(capture, chunk);
        capture.ChunkReady += hook;
        bool ok;
        try { ok = await capture.StartAsync().ConfigureAwait(false); }
        catch { ok = false; }
        if (!ok)
        {
            capture.ChunkReady -= hook;
            try { capture.Dispose(); } catch { }
            lock (Gate)
            {
                if (Epoch.IsCurrent(generation)) _starting = null;
            }
            return false;
        }

        StreamingMicCapture? old = null;
        Action<byte[]>? oldHook = null;
        lock (Gate)
        {
            if (WarmMicEpoch.ShouldDisposeStale(generation, Epoch.Current))
            {
                // Stop() or a newer start superseded us while the device opened.
                capture.ChunkReady -= hook;
                try { capture.Dispose(); } catch { }
                return false;
            }
            old = _capture;
            oldHook = _hook;
            _capture = capture;
            _hook = hook;
            _starting = null;
            Ring.Clear();
            _lastChunkTick = Environment.TickCount64;
            StartWatchdogLocked();
        }
        if (old != null)
        {
            if (oldHook != null) { try { old.ChunkReady -= oldHook; } catch { } }
            try { old.Dispose(); } catch { }
        }
        StartupLog.Note("warm mic", $"hot device='{capture.DeviceName}' format={capture.SourceFormat}");
        return true;
    }

    private static void OnChunk(StreamingMicCapture source, byte[] chunk)
    {
        if (chunk == null || chunk.Length == 0) return;
        Action<byte[]>[]? snapshot = null;
        lock (Gate)
        {
            if (!ReferenceEquals(_capture, source)) return;
            _lastChunkTick = Environment.TickCount64;
            Ring.Add(chunk);
            while (Ring.Count > PreRollChunks) Ring.RemoveAt(0);
            if (Listeners.Count > 0) snapshot = Listeners.ToArray();
        }
        if (snapshot == null) return;
        for (var i = 0; i < snapshot.Length; i++)
        {
            try { snapshot[i](chunk); } catch { }
        }
    }

    /// <summary>
    /// Starts delivering 80 ms PCM16 chunks to <paramref name="handler"/>.
    /// With <paramref name="replay"/> the recent pre-roll is delivered first so
    /// speech that started just before the key press is included.
    /// </summary>
    public static IDisposable Subscribe(Action<byte[]> handler, bool replay = true)
    {
        if (handler == null) throw new ArgumentNullException(nameof(handler));
        List<byte[]>? replayChunks = null;
        lock (Gate)
        {
            if (replay && _capture != null && _capture.IsActive && Ring.Count > 0)
            {
                replayChunks = new List<byte[]>(Ring);
            }
            Listeners.Add(handler);
        }
        if (replayChunks != null)
        {
            for (var i = 0; i < replayChunks.Count; i++)
            {
                try { handler(replayChunks[i]); } catch { }
            }
        }
        return new Subscription(handler);
    }

    public static void Unsubscribe(Action<byte[]> handler)
    {
        StreamingMicCapture? release = null;
        Action<byte[]>? hook = null;
        lock (Gate)
        {
            Listeners.Remove(handler);
            if (_releaseWhenIdle && Listeners.Count == 0)
            {
                release = DetachLocked(out hook);
            }
        }
        if (release != null) DisposeCapture(release, hook, "released");
    }

    private static void StartWatchdogLocked()
    {
        if (_watchdog != null && !_watchdog.IsCompleted) return;
        _watchdog = Task.Run(WatchdogLoopAsync);
    }

    /// <summary>
    /// Releases the hot microphone when the capture dies or the input device
    /// disappears (no chunks for <see cref="WarmMicWatchdog.StaleChunkMs"/>),
    /// so the OS microphone indicator never stays lit for a dead device.
    /// </summary>
    private static async Task WatchdogLoopAsync()
    {
        while (true)
        {
            await Task.Delay(WarmMicWatchdog.PollMs).ConfigureAwait(false);
            StreamingMicCapture? capture;
            long lastChunk;
            bool shouldExit;
            lock (Gate)
            {
                capture = _capture;
                lastChunk = _lastChunkTick;
                shouldExit = capture == null && (_starting == null || _starting.IsCompleted);
            }
            if (shouldExit) break;
            if (capture == null) continue;
            var age = Environment.TickCount64 - lastChunk;
            if (!WarmMicWatchdog.ShouldRelease(capture.IsActive, capture.ConversionFailed, age)) continue;
            StartupLog.Note("warm mic",
                $"device lost device='{capture.DeviceName}' active={capture.IsActive} staleMs={age}");
            ReleaseCapture(capture);
        }
    }

    private static void ReleaseCapture(StreamingMicCapture capture)
    {
        Action<byte[]>? hook;
        lock (Gate)
        {
            if (!ReferenceEquals(_capture, capture)) return;
            DetachLocked(out hook);
        }
        DisposeCapture(capture, hook, "released after loss");
        try { CaptureLost?.Invoke(); } catch { }
    }

    private static StreamingMicCapture? DetachLocked(out Action<byte[]>? hook)
    {
        Epoch.Invalidate();
        hook = _hook;
        _hook = null;
        var capture = _capture;
        _capture = null;
        _starting = null;
        _releaseWhenIdle = false;
        Ring.Clear();
        return capture;
    }

    private static void DisposeCapture(StreamingMicCapture? capture, Action<byte[]>? hook, string note)
    {
        if (capture == null) return;
        if (hook != null) { try { capture.ChunkReady -= hook; } catch { } }
        try { capture.Stop(); } catch { }
        try { capture.Dispose(); } catch { }
        StartupLog.Note("warm mic", note);
    }

    /// <summary>Releases the hot microphone unless an active turn is listening to it.</summary>
    public static void StopIfIdle()
    {
        StreamingMicCapture? capture;
        Action<byte[]>? hook;
        lock (Gate)
        {
            if (Listeners.Count > 0)
            {
                _releaseWhenIdle = true;
                return;
            }
            capture = DetachLocked(out hook);
        }
        DisposeCapture(capture, hook, "released");
    }

    public static void Stop()
    {
        StreamingMicCapture? capture;
        Action<byte[]>? hook;
        lock (Gate)
        {
            capture = DetachLocked(out hook);
        }
        DisposeCapture(capture, hook, "released");
    }

    private sealed class Subscription : IDisposable
    {
        private Action<byte[]>? _handler;

        public Subscription(Action<byte[]> handler)
        {
            _handler = handler;
        }

        public void Dispose()
        {
            var handler = _handler;
            _handler = null;
            if (handler != null) Unsubscribe(handler);
        }
    }
}

/// <summary>Monotonic epoch used to discard stale microphone starts after stop/start races.</summary>
internal sealed class WarmMicEpoch
{
    private long _current;

    public long Current => Interlocked.Read(ref _current);

    public long Begin() => Interlocked.Increment(ref _current);

    public long Invalidate() => Interlocked.Increment(ref _current);

    public bool IsCurrent(long generation) => Interlocked.Read(ref _current) == generation;

    public static bool ShouldDisposeStale(long startedGeneration, long currentGeneration) =>
        startedGeneration != currentGeneration;
}

/// <summary>Pure health rule for the hot microphone watchdog.</summary>
public static class WarmMicWatchdog
{
    public const int PollMs = 500;
    public const int StaleChunkMs = 2500;

    public static bool ShouldRelease(
        bool isActive,
        bool conversionFailed,
        long msSinceLastChunk,
        int staleMs = StaleChunkMs)
    {
        if (!isActive || conversionFailed) return true;
        return msSinceLastChunk >= staleMs;
    }
}
