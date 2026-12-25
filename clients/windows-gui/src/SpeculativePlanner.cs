using System;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Turns growing non-local voice remainders into speculative model plans.
/// Every new hypothesis cancels the previous debounce/request; a final signal
/// cancels any in-flight speculation so stale work can never be submitted.
/// Partial plans (as steps stream in) and the final plan go to the callback,
/// where <see cref="ActionScheduler"/> dedupes them by revision/fingerprint.
/// </summary>
public sealed class SpeculativePlanCoordinator : IDisposable
{
    private readonly Func<string, int, string, Action<ActionPlan>, CancellationToken, Task<ActionPlan?>> _planAsync;
    private readonly Action<ActionPlan> _submitPlan;
    private readonly int _debounceMs;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private long _generation;
    private string _utteranceId = "";
    private int _latestRevision = int.MinValue;
    private string _latestText = "";
    private Task _pending = Task.CompletedTask;
    private bool _disposed;
    private int _started;
    private int _submitted;

    public SpeculativePlanCoordinator(
        Func<string, int, string, Action<ActionPlan>, CancellationToken, Task<ActionPlan?>> planAsync,
        Action<ActionPlan> submitPlan,
        int debounceMs = 70)
    {
        _planAsync = planAsync ?? throw new ArgumentNullException(nameof(planAsync));
        _submitPlan = submitPlan ?? throw new ArgumentNullException(nameof(submitPlan));
        _debounceMs = Math.Max(0, debounceMs);
    }

    public int StartedCount => Volatile.Read(ref _started);
    public int SubmittedCount => Volatile.Read(ref _submitted);

    public Task CurrentTask
    {
        get { lock (_gate) return _pending; }
    }

    public void OnUpdate(VoicePlanSignal signal)
    {
        if (signal == null || signal.Kind != VoiceSignalKind.Speculative) return;
        var text = (signal.Text ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            lock (_gate)
            {
                CancelLocked();
                _latestText = "";
                if (signal.Revision > _latestRevision) _latestRevision = signal.Revision;
                _generation++;
                _pending = Task.CompletedTask;
            }
            return;
        }
        if (text.Length < StreamingCommandExtractor.MinSpeculativeChars) return;

        long generation;
        CancellationTokenSource cts;
        int revision;
        string utteranceId;
        lock (_gate)
        {
            if (_disposed) return;
            if (!string.Equals(_utteranceId, signal.UtteranceId, StringComparison.Ordinal))
            {
                CancelLocked();
                _utteranceId = signal.UtteranceId ?? string.Empty;
                _latestRevision = int.MinValue;
                _latestText = "";
            }
            if (signal.Revision < _latestRevision) return;
            if (signal.Revision == _latestRevision &&
                string.Equals(_latestText, text, StringComparison.Ordinal))
            {
                return;
            }

            CancelLocked();
            _latestRevision = signal.Revision;
            _latestText = text;
            generation = ++_generation;
            cts = new CancellationTokenSource();
            _cts = cts;
            utteranceId = _utteranceId;
            revision = signal.Revision;
            _pending = Task.Run(() => RunAsync(utteranceId, revision, text, generation, cts));
        }
    }

    /// <summary>Cancels speculative work for an utterance because the final result arrived.</summary>
    public void OnFinal(VoicePlanSignal signal)
    {
        if (signal == null) return;
        lock (_gate)
        {
            if (_utteranceId.Length > 0 &&
                !string.Equals(_utteranceId, signal.UtteranceId, StringComparison.Ordinal))
            {
                return;
            }
            CancelLocked();
            _latestText = "";
            if (signal.Revision > _latestRevision) _latestRevision = signal.Revision;
            _generation++;
            _pending = Task.CompletedTask;
        }
    }

    /// <summary>Cancels speculative work now (spoken stop, barge-in, correction).</summary>
    public void Cancel(string? utteranceId = null)
    {
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(utteranceId) &&
                _utteranceId.Length > 0 &&
                !string.Equals(_utteranceId, utteranceId, StringComparison.Ordinal))
            {
                return;
            }
            CancelLocked();
            _latestText = "";
            _generation++;
            _pending = Task.CompletedTask;
        }
    }

    private async Task RunAsync(
        string utteranceId,
        int revision,
        string text,
        long generation,
        CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            Interlocked.Increment(ref _started);
            if (_debounceMs > 0)
            {
                await Task.Delay(_debounceMs, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if (!IsCurrent(generation, token)) return;

            var result = await _planAsync(
                utteranceId,
                revision,
                text,
                partial =>
                {
                    if (!IsCurrent(generation, token)) return;
                    Interlocked.Increment(ref _submitted);
                    _submitPlan(partial);
                },
                token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            if (!IsCurrent(generation, token)) return;
            if (result != null)
            {
                Interlocked.Increment(ref _submitted);
                _submitPlan(result);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer hypothesis or final result.
        }
        catch (Exception ex)
        {
            StartupLog.Write("spec planner", ex);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                    // The pending task clears when this method returns.
                }
            }
            try { cts.Dispose(); } catch { }
        }
    }

    private bool IsCurrent(long generation, CancellationToken token)
    {
        lock (_gate)
        {
            return !_disposed && !token.IsCancellationRequested && generation == _generation;
        }
    }

    private void CancelLocked()
    {
        var old = _cts;
        _cts = null;
        if (old == null) return;
        try { old.Cancel(); } catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            CancelLocked();
            _generation++;
            _pending = Task.CompletedTask;
        }
    }
}

/// <summary>
/// Freshness rules for the frame + UIA snapshot captured while the user is
/// still speaking. A snapshot is only reused when it is recent, the foreground
/// window is unchanged, and the visible screen fingerprint matches.
/// </summary>
public static class SpeculativeContextPolicy
{
    public const int MaxAgeMs = 6000;

    public static bool IsFresh(
        long nowTick,
        long capturedTick,
        string? capturedWindow,
        long capturedFingerprint,
        string? currentWindow,
        long currentFingerprint,
        int maxAgeMs = MaxAgeMs)
    {
        if (capturedTick <= 0 || nowTick < capturedTick) return false;
        if (nowTick - capturedTick > maxAgeMs) return false;
        if (capturedFingerprint != currentFingerprint) return false;
        return string.Equals(capturedWindow ?? string.Empty, currentWindow ?? string.Empty, StringComparison.Ordinal);
    }
}
