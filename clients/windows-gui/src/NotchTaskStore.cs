using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace VoxClick.Windows;

public sealed class NotchTaskItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "";
    public bool Done { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class NotchStateData
{
    public int OpacityPercent { get; set; } = 98;
    public int HorizontalOffsetDip { get; set; } = 0;
    public string CoreMode { get; set; } = "Command";
    public string DictationStyle { get; set; } = "Clean";
    public string Outfit { get; set; } = "None";
    public string ReplyPlacement { get; set; } = "Notch";
    public int StreakCount { get; set; } = 0;
    public string LastCheckInDate { get; set; } = "";
    public bool DoubleTapLatch { get; set; } = false;
    public string AddressTitle { get; set; } = "";
    public Dictionary<string, string> PersonalDictionary { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Snippets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<NotchTaskItem> Tasks { get; set; } = new();
    public int WaterGlassesToday { get; set; } = 0;
    public string WaterDate { get; set; } = "";
    public int WaterGoal { get; set; } = 8;
    public int TotalDictatedWords { get; set; } = 0;
    public Dictionary<string, string> SiteAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> HintsShown { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public float WakeConfidence { get; set; } = 0.78f;
    public string NotchShape { get; set; } = "Notch";
    public string NotchMaterial { get; set; } = "Solid";
    public string NotchTheme { get; set; } = "Terminal";
    public bool Detached { get; set; } = false;
    public double DetachedXFrac { get; set; } = 0.5;
    public double DetachedYFrac { get; set; } = 0.0;
    public string DetachedMonitor { get; set; } = "";
}

/// <summary>
/// Persists notch preferences (opacity, horizontal offset,
/// active 3-mode choice) and quick tasks/reminders in %LOCALAPPDATA%\VoxClick.
/// </summary>
public static class NotchTaskStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoxClick",
        "notch-state.json");

    public static NotchStateData Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        try
        {
            if (!File.Exists(target)) return new NotchStateData();
            var json = File.ReadAllText(target);
            var data = JsonSerializer.Deserialize<NotchStateData>(json, JsonOpts);
            if (data == null) return new NotchStateData();
            data.OpacityPercent = Math.Clamp(data.OpacityPercent, 30, 100);
            data.WakeConfidence = ClampWakeConfidence(data.WakeConfidence);
            data.PersonalDictionary ??= new(StringComparer.OrdinalIgnoreCase);
            data.Snippets ??= new(StringComparer.OrdinalIgnoreCase);
            data.SiteAliases ??= new(StringComparer.OrdinalIgnoreCase);
            data.HintsShown ??= new(StringComparer.OrdinalIgnoreCase);
            data.Tasks ??= new List<NotchTaskItem>();
            data.NotchShape = string.Equals(data.NotchShape, "Island", StringComparison.OrdinalIgnoreCase) ? "Island" : "Notch";
            data.NotchMaterial = string.Equals(data.NotchMaterial, "Glass", StringComparison.OrdinalIgnoreCase) ? "Glass" : "Solid";
            data.NotchTheme = string.Equals(data.NotchTheme, "Nixi", StringComparison.OrdinalIgnoreCase) ? "Nixi" : "Terminal";
            data.DetachedXFrac = double.IsNaN(data.DetachedXFrac) ? 0.5 : Math.Clamp(data.DetachedXFrac, 0.0, 1.0);
            data.DetachedYFrac = double.IsNaN(data.DetachedYFrac) ? 0.0 : Math.Clamp(data.DetachedYFrac, 0.0, 1.0);
            data.DetachedMonitor ??= "";
            return data;
        }
        catch
        {
            return new NotchStateData();
        }
    }

    public static void Save(NotchStateData data, string? path = null)
    {
        var target = path ?? DefaultPath;
        try
        {
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            data.OpacityPercent = Math.Clamp(data.OpacityPercent, 30, 100);
            data.WakeConfidence = ClampWakeConfidence(data.WakeConfidence);
            File.WriteAllText(target, JsonSerializer.Serialize(data, JsonOpts));
        }
        catch
        {
            // Non-fatal.
        }
    }

    public static (int Glasses, int Goal) AddWaterGlass(string? path = null)
    {
        var data = Load(path);
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (!string.Equals(data.WaterDate, today, StringComparison.Ordinal))
        {
            data.WaterGlassesToday = 0;
            data.WaterDate = today;
        }
        data.WaterGlassesToday++;
        if (data.WaterGoal <= 0) data.WaterGoal = 8;
        Save(data, path);
        return (data.WaterGlassesToday, data.WaterGoal);
    }

    private static float ClampWakeConfidence(float value)
        => float.IsNaN(value) ? 0.78f : Math.Clamp(value, 0.60f, 0.92f);
}
