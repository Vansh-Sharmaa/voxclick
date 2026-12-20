using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Freefall.Windows;

/// <summary>
/// Remembers per-target destination corrections ("open whatsapp" -&gt; app or
/// browser) so the resolver learns from the user instead of shipping a patch
/// per app name. Stored separately from memory.json.
/// </summary>
public sealed class DestinationPreferences
{
    private const int MaxEntries = 200;
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, DestinationIntent> _map = new(StringComparer.OrdinalIgnoreCase);

    public DestinationPreferences(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.DataDirectory, "destination_prefs.json");
        Load();
    }

    public DestinationIntent Get(string? target)
    {
        var key = NormalizeKey(target);
        if (key.Length == 0) return DestinationIntent.Any;
        lock (_gate)
        {
            return _map.TryGetValue(key, out var intent) ? intent : DestinationIntent.Any;
        }
    }

    public void Set(string? target, DestinationIntent intent)
    {
        if (intent == DestinationIntent.Any) return;
        var key = NormalizeKey(target);
        if (key.Length == 0) return;
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing) && existing == intent) return;
            if (_map.Count >= MaxEntries && !_map.ContainsKey(key)) return;
            _map[key] = intent;
            SaveLocked();
        }
    }

    public bool Clear(string? target)
    {
        var key = NormalizeKey(target);
        if (key.Length == 0) return false;
        lock (_gate)
        {
            if (!_map.Remove(key)) return false;
            SaveLocked();
            return true;
        }
    }

    public static string NormalizeKey(string? target)
    {
        var s = (target ?? string.Empty).Trim().Trim('"', '\'').Trim();
        if (s.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
        {
            s = s.Substring(4).Trim();
        }
        foreach (var suffix in new[] { " app", " application", " program" })
        {
            if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && s.Length > suffix.Length)
            {
                s = s.Substring(0, s.Length - suffix.Length).Trim();
                break;
            }
        }
        return string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var json = File.ReadAllText(_path);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (parsed == null) return;
            var map = new Dictionary<string, DestinationIntent>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in parsed)
            {
                var key = NormalizeKey(pair.Key);
                if (key.Length == 0) continue;
                if (Enum.TryParse<DestinationIntent>(pair.Value, ignoreCase: true, out var intent) &&
                    intent != DestinationIntent.Any)
                {
                    map[key] = intent;
                }
            }
            lock (_gate) { _map = map; }
        }
        catch
        {
            // A corrupt preferences file must never block opening things.
        }
    }

    private void SaveLocked()
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var serializable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _map)
            {
                serializable[pair.Key] = pair.Value.ToString().ToLowerInvariant();
            }
            File.WriteAllText(_path, JsonSerializer.Serialize(serializable));
        }
        catch
        {
            // Persistence is best effort; in-memory learning still applies.
        }
    }
}
