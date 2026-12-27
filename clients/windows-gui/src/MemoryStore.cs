using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace VoxClick.Windows;

public sealed class MemoryStore
{
    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly List<string> _tasks = new();
    private const int MaxTasks = 200;

    public MemoryStore() : this(Path.Combine(AppPaths.DataDirectory, "memory.json"))
    {
    }

    /// <summary>
    /// Explicit store location. Tests use this to keep their tasks out of the
    /// real per-user memory file, which otherwise leaks state between cases.
    /// </summary>
    public MemoryStore(string filePath)
    {
        _filePath = filePath;
        Load();
    }

    public void Record(string task)
    {
        if (string.IsNullOrWhiteSpace(task)) return;
        var clean = task.Trim();

        lock (_gate)
        {
            _tasks.Remove(clean);
            _tasks.Add(clean);

            // Keep only the most recent tasks.
            if (_tasks.Count > MaxTasks)
            {
                _tasks.RemoveRange(0, _tasks.Count - MaxTasks);
            }

            SaveLocked();
        }
    }

    public string Context()
    {
        lock (_gate)
        {
            return string.Join("\n", _tasks);
        }
    }

    public bool TryClear()
    {
        lock (_gate)
        {
            _tasks.Clear();
            SaveLocked();
        }
        return true;
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var tasks = JsonSerializer.Deserialize<string[]>(json);
                if (tasks != null)
                {
                    lock (_gate)
                    {
                        foreach (var t in tasks)
                        {
                            if (!string.IsNullOrWhiteSpace(t) && !_tasks.Contains(t))
                            {
                                _tasks.Add(t);
                            }
                        }
                    }
                }
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(_tasks.ToArray(), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_filePath, json);
        }
        catch { }
    }
}