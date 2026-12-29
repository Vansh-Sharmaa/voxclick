using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;

namespace VoxClick.Windows;

/// <summary>One stage mark on a latency trace, in milliseconds since the previous mark.</summary>
public readonly record struct LatencyStage(string Stage, double Ms);

/// <summary>
/// Lightweight per-request latency trace. <see cref="Mark"/> records the time
/// since the previous mark, so the summary reads like a stage-by-stage budget
/// ("mic-start 38ms | record 1240ms | stt 96ms | ..."). Disk logging is opt-in
/// via VOXCLICK_LATENCY=1 so the hot path stays allocation-light.
/// </summary>
public sealed class LatencyTrace
{
    private static readonly bool Verbose =
        Environment.GetEnvironmentVariable("VOXCLICK_LATENCY") is "1" or "true" or "on";

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<(string Stage, double Ms)> _marks = new(12);
    private readonly Dictionary<string, double> _metrics = new(StringComparer.Ordinal);
    private readonly HashSet<string> _once = new(StringComparer.Ordinal);
    private readonly string _label;
    private readonly LatencyTrace? _parent;
    private double _lastMs;
    private bool _hasFirstAction;
    private double? _firstActionMs;
    private static readonly AsyncLocal<LatencyTrace?> _current = new();

    private LatencyTrace(string label, LatencyTrace? parent)
    {
        _label = label;
        _parent = parent;
    }

    public static string LastSummary { get; private set; } = string.Empty;

    /// <summary>Most recently started trace, used for cross-component stage marks.</summary>
    public static LatencyTrace? Current => _current.Value;

    public static void MarkCurrent(string stage)
    {
        try { Current?.Mark(stage); } catch { }
    }

    public static void MarkCurrentOnce(string stage)
    {
        try { Current?.MarkOnce(stage); } catch { }
    }

    public static void MarkCurrentFirstAction()
    {
        try { Current?.MarkFirstAction(); } catch { }
    }

    /// <summary>Accumulates a numeric cost (ms, bytes, call count) on the active trace.</summary>
    public static void AddCurrentMetric(string key, double value)
    {
        try { Current?.AddMetric(key, value); } catch { }
    }

    /// <summary>Starts a trace that is not attached to an outer trace.</summary>
    public static LatencyTrace Begin(string label) => Begin(label, null);

    /// <summary>
    /// Starts a child trace attached to the active voice root ("voice" or
    /// "voice-stream"). Marks on the child are forwarded to that root so the
    /// end-to-end turn keeps dispatch/step/first-action timings even when a
    /// nested planner or vision trace becomes <see cref="Current"/>.
    /// </summary>
    public static LatencyTrace BeginChild(string label)
    {
        var current = _current.Value;
        LatencyTrace? parent = null;
        if (current != null)
        {
            if (IsVoiceRoot(current._label)) parent = current;
            else if (current._parent != null && IsVoiceRoot(current._parent._label)) parent = current._parent;
        }
        return Begin(label, parent);
    }

    private static bool IsVoiceRoot(string label) => label is "voice" or "voice-stream";

    private static LatencyTrace Begin(string label, LatencyTrace? parent)
    {
        var trace = new LatencyTrace(label, parent);
        _current.Value = trace;
        return trace;
    }

    public double TotalMs => _clock.Elapsed.TotalMilliseconds;

    /// <summary>Snapshot of stage marks in order, for benchmarks and tests.</summary>
    public IReadOnlyList<LatencyStage> Stages
    {
        get
        {
            lock (_marks)
            {
                return _marks.Select(m => new LatencyStage(m.Stage, m.Ms)).ToArray();
            }
        }
    }

    /// <summary>Sum of stage durations recorded so far.</summary>
    public double MarkedMs
    {
        get
        {
            lock (_marks)
            {
                double total = 0;
                foreach (var mark in _marks) total += mark.Ms;
                return total;
            }
        }
    }

    /// <summary>Time from this trace's start to the first plan step, if seen.</summary>
    public double? FirstActionMs
    {
        get { lock (_marks) return _firstActionMs; }
    }

    public void Mark(string stage)
    {
        MarkCore(stage, once: false);
        _parent?.Mark(stage);
    }

    /// <summary>Records a stage at most once on this trace (and its parent).</summary>
    public bool MarkOnce(string stage)
    {
        if (!MarkCore(stage, once: true)) return false;
        _parent?.MarkOnce(stage);
        return true;
    }

    /// <summary>Records the first action start once and keeps its elapsed time.</summary>
    public void MarkFirstAction()
    {
        var ms = _clock.Elapsed.TotalMilliseconds;
        var added = false;
        lock (_marks)
        {
            if (!_hasFirstAction)
            {
                _hasFirstAction = true;
                _firstActionMs = ms;
                _marks.Add(("first-action", ms - _lastMs));
                _lastMs = ms;
                added = true;
            }
        }
        if (added) _parent?.MarkFirstAction();
    }

    private bool MarkCore(string stage, bool once)
    {
        var ms = _clock.Elapsed.TotalMilliseconds;
        lock (_marks)
        {
            if (once && !_once.Add(stage)) return false;
            _marks.Add((stage, ms - _lastMs));
            _lastMs = ms;
            return true;
        }
    }

    /// <summary>Adds a numeric metric to this trace (summed across repeated calls).</summary>
    public void AddMetric(string key, double value)
    {
        if (string.IsNullOrEmpty(key) || double.IsNaN(value) || double.IsInfinity(value)) return;
        lock (_metrics)
        {
            _metrics[key] = _metrics.TryGetValue(key, out var prev) ? prev + value : value;
        }
    }

    public double Metric(string key)
    {
        lock (_metrics) return _metrics.TryGetValue(key, out var value) ? value : 0;
    }

    /// <summary>Compact "key=value" suffix for the startup-log budget line.</summary>
    public string MetricsSummary()
    {
        lock (_metrics)
        {
            if (_metrics.Count == 0) return string.Empty;
            var parts = new List<string>(_metrics.Count);
            foreach (var kv in _metrics.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var v = kv.Key.EndsWith("_bytes", StringComparison.Ordinal) || kv.Key.EndsWith("_count", StringComparison.Ordinal)
                    ? Math.Round(kv.Value).ToString("F0")
                    : Math.Round(kv.Value, 1).ToString("F1");
                parts.Add(kv.Key + "=" + v);
            }
            return " | " + string.Join(" ", parts);
        }
    }

    public string Summary()
    {
        var sb = new StringBuilder();
        lock (_marks)
        {
            foreach (var (stage, ms) in _marks)
            {
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append(stage).Append(' ').Append(Math.Round(ms, 1)).Append("ms");
            }
        }
        if (sb.Length > 0) sb.Append(" | ");
        sb.Append("total ").Append(Math.Round(TotalMs, 1)).Append("ms");
        return sb.ToString();
    }

    /// <summary>
    /// Writes the stage budget to the startup log on every turn. It used to be
    /// silent unless VOXCLICK_LATENCY=1, so a slow turn left no trace to read.
    /// The env flag now only adds chatty per-stage notes, never the summary.
    /// </summary>
    public void Log(string label)
    {
        var summary = Summary() + MetricsSummary();
        LastSummary = $"{label}: {summary}";
        try { StartupLog.Note("latency " + label, summary); } catch { }
        if (!Verbose) return;
        try
        {
            lock (_marks)
            {
                foreach (var (stage, ms) in _marks)
                {
                    StartupLog.Note("latency stage", $"{label} {stage} {Math.Round(ms, 1)}ms");
                }
            }
        }
        catch { }
    }
}
