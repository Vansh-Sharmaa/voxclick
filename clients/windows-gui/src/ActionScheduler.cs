using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Raised by a step executor to mark the step as failed to the scheduler.
/// Retryable failures may be tried again on the final plan; non-retryable
/// failures abort dependent steps without repeating the action.
/// </summary>
public sealed class PlanStepFailedException : Exception
{
    public PlanStepFailedException(string message, bool retryable = true) : base(message)
    {
        Retryable = retryable;
    }

    public bool Retryable { get; }
}

/// <summary>
/// Executes action plans without blocking the caller. Steps with no dependency
/// run concurrently; dependent steps wait for their prerequisites. Newer
/// revisions of the same utterance supersede older ones, and step fingerprints
/// already completed for that utterance are never executed twice (so a final
/// plan merged with a speculative one skips work that already ran).
/// </summary>
public sealed class ActionScheduler : IDisposable
{
    private sealed class StepExecution
    {
        public Task<bool> WorkTask = System.Threading.Tasks.Task.FromResult(false);
        public CancellationTokenSource? Cts;
        public int Attempts;
        public bool Retryable;
        public bool ReportFailure;
        public int FailureReported;
    }

    private sealed class UtteranceState
    {
        public int LatestRevision = int.MinValue;
        public bool HasCancelFloor;
        public int CancelFloor;
        public CancellationTokenSource? CurrentCts;
        public readonly Dictionary<string, StepExecution> Started = new(StringComparer.Ordinal);
        public readonly HashSet<string> Completed = new(StringComparer.Ordinal);
    }

    public const int MaxStepAttempts = 2;

    private readonly Func<PlanStep, CancellationToken, Task> _execute;
    private readonly bool _allowParallel;
    private readonly Action<PlanStep>? _onFinalFailure;
    private readonly object _gate = new();
    private readonly Dictionary<string, UtteranceState> _utterances = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _disposed = new();
    private int _executedSteps;
    private int _rejectedPlans;
    private int _skippedSteps;
    private bool _isDisposed;

    public ActionScheduler(
        Func<PlanStep, CancellationToken, Task> execute,
        bool allowParallel = true,
        Action<PlanStep>? onFinalFailure = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _allowParallel = allowParallel;
        _onFinalFailure = onFinalFailure;
    }

    public int ExecutedSteps => Volatile.Read(ref _executedSteps);
    public int RejectedPlans => Volatile.Read(ref _rejectedPlans);
    public int SkippedSteps => Volatile.Read(ref _skippedSteps);

    /// <summary>
    /// Submits a plan and returns a task that completes when every step in it
    /// has finished or been skipped/cancelled. Never throws for step failures.
    /// </summary>
    public Task SubmitAsync(ActionPlan plan, CancellationToken token = default)
    {
        if (plan == null) return Task.CompletedTask;
        if (_disposed.IsCancellationRequested) return Task.CompletedTask;

        var steps = (plan.Steps ?? Array.Empty<PlanStep>())
            .Where(s => s != null)
            .OrderBy(s => s.Order)
            .ToList();
        if (steps.Count == 0) return Task.CompletedTask;

        List<(PlanStep Step, StepExecution Execution, Task<bool> WorkTask)> tasks = new();
        lock (_gate)
        {
            if (_isDisposed) return Task.CompletedTask;

            var utteranceId = string.IsNullOrEmpty(plan.UtteranceId)
                ? "u:" + Guid.NewGuid().ToString("N")
                : plan.UtteranceId;
            if (!_utterances.TryGetValue(utteranceId, out var state))
            {
                state = new UtteranceState();
                _utterances[utteranceId] = state;
            }

            if (plan.Revision < state.LatestRevision ||
                (state.HasCancelFloor && plan.Revision <= state.CancelFloor))
            {
                Interlocked.Increment(ref _rejectedPlans);
                return Task.CompletedTask;
            }

            if (plan.Revision > state.LatestRevision)
            {
                state.LatestRevision = plan.Revision;
                var old = state.CurrentCts;
                state.CurrentCts = null;
                try { old?.Cancel(); } catch { }
                old?.Dispose();
            }

            if (state.CurrentCts == null || state.CurrentCts.IsCancellationRequested)
            {
                if (token.CanBeCanceled)
                {
                    state.CurrentCts = CancellationTokenSource.CreateLinkedTokenSource(token, _disposed.Token);
                }
                else
                {
                    state.CurrentCts = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
                }
            }
            var planCts = state.CurrentCts;

            var byId = new Dictionary<string, Task<bool>>(StringComparer.Ordinal);
            var priorIds = new List<string>();
            foreach (var step in steps)
            {
                var fingerprint = step.Fingerprint;
                Task<bool> task;
                StepExecution execution;
                state.Started.TryGetValue(fingerprint, out var existing);
                var samePlan = existing != null && ReferenceEquals(existing.Cts, planCts);
                var completedOk = existing != null &&
                                  existing.WorkTask.IsCompletedSuccessfully &&
                                  existing.WorkTask.Result;
                var runningSamePlan = samePlan && !existing!.WorkTask.IsCompleted;
                var failedSamePlan = samePlan && existing!.WorkTask.IsCompleted && !completedOk;
                var retryFinalStep = failedSamePlan && existing!.Retryable && !plan.Speculative &&
                                     existing!.Attempts < MaxStepAttempts;

                if (completedOk || runningSamePlan || (failedSamePlan && !retryFinalStep))
                {
                    task = existing!.WorkTask;
                    execution = existing!;
                    Interlocked.Increment(ref _skippedSteps);
                }
                else
                {
                    var deps = new List<Task<bool>>();
                    var dependencyIds = step.DependsOn ?? Array.Empty<string>();
                    if (!_allowParallel && priorIds.Count > 0)
                    {
                        // Kill switch: force every step to wait for all earlier steps.
                        dependencyIds = priorIds;
                    }
                    foreach (var depId in dependencyIds)
                    {
                        if (string.IsNullOrEmpty(depId)) continue;
                        if (byId.TryGetValue(depId, out var depTask))
                        {
                            deps.Add(depTask);
                        }
                        // An unknown dependency is treated as satisfied; ids from
                        // earlier streamed partials are already started in the
                        // same revision and resolved through byId.
                    }

                    execution = new StepExecution
                    {
                        Cts = planCts,
                        Attempts = retryFinalStep ? existing!.Attempts + 1 : 1,
                    };
                    task = RunStepAsync(step, deps, state, planCts, execution);
                    execution.WorkTask = task;
                    state.Started[fingerprint] = execution;
                }

                if (!string.IsNullOrEmpty(step.Id))
                {
                    byId[step.Id] = task;
                    priorIds.Add(step.Id);
                }
                tasks.Add((step, execution, task));
            }
        }

        return AwaitAllAsync(tasks, plan.Speculative);
    }

    /// <summary>
    /// Cancels in-flight work for one utterance and rejects any later plan whose
    /// revision is at or below <paramref name="throughRevision"/>. Newer
    /// revisions are still accepted, so a correction can replace stale work.
    /// </summary>
    public int CancelUtterance(string utteranceId, int throughRevision)
    {
        if (string.IsNullOrEmpty(utteranceId)) return 0;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_isDisposed) return 0;
            if (!_utterances.TryGetValue(utteranceId, out var state))
            {
                state = new UtteranceState();
                _utterances[utteranceId] = state;
            }
            if (!state.HasCancelFloor || throughRevision > state.CancelFloor)
            {
                state.HasCancelFloor = true;
                state.CancelFloor = throughRevision;
            }
            cts = state.CurrentCts;
            state.CurrentCts = null;
        }
        if (cts == null) return 0;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
        return 1;
    }

    /// <summary>
    /// Stops every running plan immediately (spoken "stop"/"cancel" or a new
    /// barge-in). Each utterance only rejects the revisions it had already seen;
    /// later revisions or a fresh utterance can still run.
    /// </summary>
    public int CancelAll()
    {
        var targets = new List<CancellationTokenSource>();
        lock (_gate)
        {
            if (_isDisposed) return 0;
            foreach (var state in _utterances.Values)
            {
                if (!state.HasCancelFloor || state.LatestRevision > state.CancelFloor)
                {
                    state.HasCancelFloor = true;
                    state.CancelFloor = state.LatestRevision;
                }
                if (state.CurrentCts == null) continue;
                targets.Add(state.CurrentCts);
                state.CurrentCts = null;
            }
        }
        foreach (var cts in targets)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        return targets.Count;
    }

    private async Task AwaitAllAsync(
        List<(PlanStep Step, StepExecution Execution, Task<bool> WorkTask)> tasks,
        bool speculative)
    {
        foreach (var item in tasks)
        {
            var ok = false;
            try { ok = await item.WorkTask.ConfigureAwait(false); }
            catch { }
            if (ok || speculative || !item.Execution.ReportFailure) continue;
            if (Interlocked.Exchange(ref item.Execution.FailureReported, 1) != 0) continue;
            try { _onFinalFailure?.Invoke(item.Step); }
            catch { }
        }
    }

    private async Task<bool> RunStepAsync(
        PlanStep step,
        List<Task<bool>> dependencies,
        UtteranceState state,
        CancellationTokenSource planCts,
        StepExecution execution)
    {
        try
        {
            if (dependencies.Count > 0)
            {
                var results = await Task.WhenAll(dependencies).ConfigureAwait(false);
                if (results.Any(ok => !ok)) return false;
            }

            if (planCts.IsCancellationRequested || !IsCurrent(state, planCts)) return false;

            Interlocked.Increment(ref _executedSteps);
            await _execute(step, planCts.Token).ConfigureAwait(false);

            lock (_gate)
            {
                if (IsCurrent(state, planCts))
                {
                    state.Completed.Add(step.Fingerprint);
                }
            }
            return true;
        }
        catch (PlanStepFailedException ex)
        {
            execution.Retryable = ex.Retryable;
            execution.ReportFailure = true;
            return false;
        }
        catch (OperationCanceledException)
        {
            execution.Retryable = false;
            execution.ReportFailure = false;
            return false;
        }
        catch
        {
            execution.Retryable = true;
            execution.ReportFailure = true;
            return false;
        }
    }

    private bool IsCurrent(UtteranceState state, CancellationTokenSource planCts)
    {
        lock (_gate)
        {
            return ReferenceEquals(state.CurrentCts, planCts) && !planCts.IsCancellationRequested;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            foreach (var state in _utterances.Values)
            {
                try { state.CurrentCts?.Cancel(); } catch { }
                try { state.CurrentCts?.Dispose(); } catch { }
                state.CurrentCts = null;
            }
            _utterances.Clear();
        }
        try { _disposed.Cancel(); } catch { }
        try { _disposed.Dispose(); } catch { }
    }
}
