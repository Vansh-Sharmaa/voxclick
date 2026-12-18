using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Freefall.Windows;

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
    private double _lastMs;
    private static LatencyTrace? _current;

    public static string LastSummary { get; private set; } = string.Empty;

    /// <summary>Most recently started trace, used for cross-component stage marks.</summary>
    public static LatencyTrace? Current => Volatile.Read(ref _current);

    public static void MarkCurrent(string stage)
    {
        try { Current?.Mark(stage); } catch { }
    }

    public static LatencyTrace Begin(string label)
    {
        var trace = new LatencyTrace();
        Volatile.Write(ref _current, trace);
        return trace;
    }

    public double TotalMs => _clock.Elapsed.TotalMilliseconds;

    public void Mark(string stage)
    {
        var ms = _clock.Elapsed.TotalMilliseconds;
        lock (_marks)
        {
            _marks.Add((stage, ms - _lastMs));
        }
        _lastMs = ms;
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

    public void Log(string label)
    {
        var summary = Summary();
        LastSummary = $"{label}: {summary}";
        if (!Verbose) return;
        try { StartupLog.Note("latency " + label, summary); } catch { }
    }
}
