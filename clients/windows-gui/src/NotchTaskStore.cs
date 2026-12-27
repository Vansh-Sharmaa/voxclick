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
    public List<NotchTaskItem> Tasks { get; set; } = new();
}

/// <summary>
/// Persists HeyNixi-style notch preferences (opacity, horizontal offset,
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
            data.Tasks ??= new List<NotchTaskItem>();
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
            File.WriteAllText(target, JsonSerializer.Serialize(data, JsonOpts));
        }
        catch
        {
            // Non-fatal.
        }
    }
}
