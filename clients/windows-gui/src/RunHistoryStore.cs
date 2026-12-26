using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VoxClick.Windows;

/// <summary>One persisted run and the steps it executed, for the trace view.</summary>
public sealed class RunTrace
{
    public string RunId { get; set; } = "";
    public string Task { get; set; } = "";
    public string Mode { get; set; } = "";
    public string State { get; set; } = "done";
    public DateTime Started { get; set; } = DateTime.Now;
    public DateTime? Ended { get; set; }
    public string Summary { get; set; } = "";
    public List<StepRecord> Steps { get; set; } = new();

    [JsonIgnore]
    public double DurationMs => Steps.Where(s => s.DurationMs.HasValue).Sum(s => s.DurationMs!.Value);

    [JsonIgnore]
    public double DurationSeconds => Math.Max(0, (Ended ?? DateTime.Now).Subtract(Started).TotalSeconds);

    [JsonIgnore]
    public string When => Started.ToString("MMM d, HH:mm");

    public string Title => string.IsNullOrWhiteSpace(Task) ? RunId : Task;
}

public sealed class RunHistoryFile
{
    public int Version { get; set; } = 1;
    public List<RunTrace> Runs { get; set; } = new();
}

/// <summary>Saves recent runs and their step traces to one local JSON file.</summary>
public sealed class RunHistoryStore
{
    public const int MaxRuns = 50;
    private readonly string _filePath;

    public RunHistoryStore() : this(Path.Combine(AppPaths.DataDirectory, "run-history.json"))
    {
    }

    public RunHistoryStore(string filePath)
    {
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public RunHistoryFile Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return new RunHistoryFile();
            var file = JsonSerializer.Deserialize<RunHistoryFile>(File.ReadAllText(_filePath));
            if (file == null || file.Version != 1) return new RunHistoryFile();
            file.Runs = (file.Runs ?? new List<RunTrace>())
                .Where(r => r != null)
                .Select(Sanitize)
                .Where(r => r.RunId.Length > 0)
                .OrderByDescending(r => r.Started)
                .Take(MaxRuns)
                .ToList();
            return file;
        }
        catch
        {
            return new RunHistoryFile();
        }
    }

    public void Save(IEnumerable<RunTrace>? runs)
    {
        try
        {
            var data = new RunHistoryFile
            {
                Version = 1,
                Runs = (runs ?? Enumerable.Empty<RunTrace>())
                    .Where(r => r != null)
                    .Select(Sanitize)
                    .Where(r => r.RunId.Length > 0)
                    .OrderByDescending(r => r.Started)
                    .Take(MaxRuns)
                    .ToList(),
            };
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(data);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // History is a convenience: a disk error must never break a run.
        }
    }

    public void Upsert(RunTrace trace)
    {
        if (trace == null || string.IsNullOrWhiteSpace(trace.RunId)) return;
        var runs = Load().Runs;
        runs.RemoveAll(r => r.RunId == trace.RunId);
        runs.Insert(0, trace);
        Save(runs);
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(_filePath)) File.Delete(_filePath);
            var tmp = _filePath + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
        }
        catch
        {
            // A file lock must never break a command.
        }
    }

    private static RunTrace Sanitize(RunTrace trace)
    {
        return new RunTrace
        {
            RunId = Clip(trace.RunId, 80),
            Task = ConversationContext.Redact(Clip(trace.Task, 200)),
            Mode = Clip(trace.Mode, 32),
            State = Clip(string.IsNullOrWhiteSpace(trace.State) ? "done" : trace.State, 32),
            Started = trace.Started,
            Ended = trace.Ended,
            Summary = ConversationContext.Redact(Clip(trace.Summary, 400)),
            Steps = (trace.Steps ?? new List<StepRecord>())
                .Where(s => s != null)
                .Take(40)
                .Select(SanitizeStep)
                .ToList(),
        };
    }

    public static StepRecord SanitizeStep(StepRecord step)
    {
        return new StepRecord
        {
            Id = step.Id,
            CmdId = step.CmdId,
            StepId = step.StepId,
            RunId = step.RunId,
            Line = ConversationContext.Redact(Clip(step.Line, 400)),
            Text = ConversationContext.Redact(Clip(step.Text, 200)),
            Status = step.Status,
            Ok = step.Ok,
            Via = step.Via,
            Worker = step.Worker,
            AppName = step.AppName,
            Lane = step.Lane,
            Parallel = step.Parallel,
            DurationMs = step.DurationMs,
            Error = ConversationContext.Redact(Clip(step.Error, 300)),
            Saw = ConversationContext.Redact(Clip(step.Saw, 300)),
            Did = ConversationContext.Redact(Clip(step.Did, 300)),
            StartedAt = step.StartedAt,
            See = step.See,
            Send = step.Send,
            Think = step.Think,
            Act = step.Act,
            App = step.App,
            Check = step.Check,
            WaitedMs = step.WaitedMs,
        };
    }

    private static string Clip(string? value, int limit)
    {
        var text = (value ?? "").Trim();
        return text.Length <= limit ? text : text[..limit];
    }
}
