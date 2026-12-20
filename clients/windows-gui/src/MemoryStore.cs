using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace VoxClick.Windows;

public sealed class MemoryStore
{
    private readonly string _filePath;
    private readonly HashSet<string> _tasks = new();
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
        
        _tasks.Add(task.Trim());
        
        // Keep only the most recent
        if (_tasks.Count > MaxTasks)
        {
            var toRemove = _tasks.Count - MaxTasks;
            var removed = 0;
            var iterator = _tasks.GetEnumerator();
            while (iterator.MoveNext() && removed < toRemove)
            {
                _tasks.Remove(iterator.Current);
                removed++;
            }
        }
        
        Save();
    }

    public string Context()
    {
        return string.Join("\n", _tasks);
    }

    public bool TryClear()
    {
        _tasks.Clear();
        Save();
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
                    foreach (var t in tasks)
                    {
                        _tasks.Add(t);
                    }
                }
            }
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(_tasks.ToArray(), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_filePath, json);
        }
        catch { }
    }
}