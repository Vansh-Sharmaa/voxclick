using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace VoxClick.Windows;

/// <summary>On-disk shape of the saved story.</summary>
public sealed class StoryFile
{
    public int Version { get; set; } = 1;
    public List<ConversationTurn> Turns { get; set; } = new();
    public CurrentTaskState? CurrentTask { get; set; }
    public List<string> Preferences { get; set; } = new();
}

/// <summary>
/// Saves the rolling conversation story (recent turns plus the current task)
/// to one local JSON file, so follow-ups like "from there" or "open the
/// second one" still work after a restart. The file stays on this computer.
/// A broken or missing file means an empty story, never a failed task.
/// </summary>
public sealed class StoryStore
{
    private readonly string _filePath;

    public StoryStore() : this(Path.Combine(AppPaths.DataDirectory, "story.json"))
    {
    }

    /// <summary>Explicit store location. Tests use this to stay out of the real per-user file.</summary>
    public StoryStore(string filePath)
    {
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public StoryFile Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return new StoryFile();
            var json = File.ReadAllText(_filePath);
            var file = JsonSerializer.Deserialize<StoryFile>(json);
            if (file == null || file.Version != 1) return new StoryFile();
            file.Turns = (file.Turns ?? new List<ConversationTurn>())
                .Where(t => t != null)
                .TakeLast(ConversationContext.MaxStoredTurns)
                .ToList();
            file.CurrentTask = Sanitize(file.CurrentTask);
            file.Preferences = SanitizePreferences(file.Preferences);
            return file;
        }
        catch
        {
            return new StoryFile();
        }
    }

    public void Save(
        IEnumerable<ConversationTurn>? turns,
        CurrentTaskState? currentTask,
        IEnumerable<string>? preferences = null)
    {
        try
        {
            var data = new StoryFile
            {
                Version = 1,
                Turns = (turns ?? Enumerable.Empty<ConversationTurn>())
                    .Where(t => t != null)
                    .TakeLast(ConversationContext.MaxStoredTurns)
                    .ToList(),
                CurrentTask = Sanitize(currentTask),
                Preferences = SanitizePreferences(preferences),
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
            // The story is a convenience: a disk error must never break a command.
        }
    }

    /// <summary>Deletes the saved story file, so nothing stays on disk.</summary>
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

    private static List<string> SanitizePreferences(IEnumerable<string>? preferences)
    {
        return (preferences ?? Enumerable.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => ConversationContext.Redact(p.Trim()))
            .Select(p => p.Length > ConversationContext.MaxPreferenceChars
                ? p[..ConversationContext.MaxPreferenceChars]
                : p)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(ConversationContext.MaxPreferences)
            .ToList();
    }

    private static CurrentTaskState? Sanitize(CurrentTaskState? task)
    {
        if (task == null) return null;
        // Redact on the way in too: a caller that passes a raw task must not
        // put a password, key or card number into the file.
        return new CurrentTaskState
        {
            Goal = ConversationContext.Redact(task.Goal ?? ""),
            Status = task.Status ?? "",
            StepsDone = (task.StepsDone ?? new List<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => ConversationContext.Redact(s.Trim()))
                .TakeLast(12)
                .ToList(),
            FailedSteps = (task.FailedSteps ?? new List<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => ConversationContext.Redact(s.Trim()))
                .TakeLast(8)
                .ToList(),
            Window = ConversationContext.Redact(task.Window ?? ""),
            VisibleLabels = ConversationContext.Redact(task.VisibleLabels ?? ""),
            UpdatedAt = task.UpdatedAt,
        };
    }
}
