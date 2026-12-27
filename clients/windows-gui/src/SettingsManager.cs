using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace VoxClick.Windows;

public sealed class SettingsManager
{
    private const string RegistryPath = @"Software\VoxClick";
    private readonly RegistryKey? _key;
    private readonly string? _file;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _values = new();

    public SettingsManager()
    {
        try
        {
            _key = Registry.CurrentUser.CreateSubKey(RegistryPath);
        }
        catch
        {
            // A locked-down machine can refuse the registry outright; settings
            // then live in a file so the app still starts.
            _key = null;
        }

        if (_key is null)
        {
            _file = Path.Combine(AppPaths.DataDirectory, "settings.json");
            Load();
        }
    }

    internal SettingsManager(string filePath)
    {
        _key = null;
        _file = filePath;
        Load();
    }

    private void Load()
    {
        if (_file is null || !File.Exists(_file)) return;
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_file));
            if (loaded is null) return;
            foreach (var pair in loaded) _values[pair.Key] = pair.Value;
        }
        catch
        {
            // A corrupt file starts over rather than blocking startup.
        }
    }

    private void Save()
    {
        if (_file is null) return;
        try
        {
            File.WriteAllText(_file, JsonSerializer.Serialize(_values));
        }
        catch
        {
            // Nothing to do; the value stays in memory for this run.
        }
    }

    private object? Read(string name)
    {
        if (_key is not null)
        {
            try { return _key.GetValue(name); } catch { return null; }
        }
        lock (_gate)
        {
            return _values.TryGetValue(name, out var value) ? value : null;
        }
    }

    private void Write(string name, object value, RegistryValueKind kind)
    {
        if (_key is not null)
        {
            try { _key.SetValue(name, value, kind); } catch { }
            return;
        }
        lock (_gate)
        {
            _values[name] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            Save();
        }
    }

    public string Get(string name, string defaultValue = "")
    {
        return Read(name) as string ?? defaultValue;
    }

    public bool TryGet(string name, out string? value)
    {
        value = Read(name) as string;
        return value != null;
    }

    public bool GetBool(string name, bool defaultValue = false)
    {
        var value = Read(name);
        if (value is int i) return i != 0;
        if (value is string s)
        {
            if (bool.TryParse(s, out var b)) return b;
            if (int.TryParse(s, out var n)) return n != 0;
        }
        return defaultValue;
    }

    public int GetInt(string name, int defaultValue = 0)
    {
        var value = Read(name);
        if (value is int i) return i;
        if (value is string s) return int.TryParse(s, out var v) ? v : defaultValue;
        return defaultValue;
    }

    public double GetDouble(string name, double defaultValue = 0)
    {
        var value = Read(name);
        if (value is double d) return d;
        if (value is string s) return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : defaultValue;
        return defaultValue;
    }

    public void Set(string name, string value) => Write(name, value, RegistryValueKind.String);

    public void Set(string name, bool value) => Write(name, value ? 1 : 0, RegistryValueKind.DWord);

    public void Set(string name, int value) => Write(name, value, RegistryValueKind.DWord);

    public void Set(string name, double value) =>
        Write(name, value.ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);

    public void Delete(string name)
    {
        if (_key is not null)
        {
            try { _key.DeleteValue(name, false); } catch { }
            return;
        }
        lock (_gate)
        {
            if (_values.Remove(name)) Save();
        }
    }
}
