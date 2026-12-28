using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace VoxClick.Windows;

public sealed class GoalView
{
    public string Id { get; set; } = "";
    public string Objective { get; set; } = "";
    public string Status { get; set; } = "active";
    public int StepsTaken { get; set; }
    public int MaxSteps { get; set; } = 20;
    public string LastCheckpoint { get; set; } = "";
    public string Evidence { get; set; } = "";
}

/// <summary>
/// Read-only view of the brain's durable agent harness goals
/// (<c>goals.json</c> in <c>VOXCLICK_DATA_DIR</c> or <c>~/.voxclick</c>).
/// </summary>
public static class GoalStoreView
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("VOXCLICK_DATA_DIR");
            var dir = !string.IsNullOrWhiteSpace(env)
                ? env
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".voxclick");
            return Path.Combine(dir, "goals.json");
        }
    }

    public static GoalView? Active(string? path = null)
    {
        try
        {
            var target = path ?? DefaultPath;
            if (!File.Exists(target)) return null;
            // The brain replaces goals.json atomically via os.replace; on
            // Windows the reader must allow FileShare.Delete or that replace
            // intermittently fails with WinError 5 while the notch redraws.
            string text;
            using (var stream = new FileStream(target, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                text = reader.ReadToEnd();
            }
            var goals = JsonSerializer.Deserialize<List<GoalView>>(text, Opts);
            return goals?.FirstOrDefault(g => string.Equals(g.Status, "active", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }
}

public sealed class CliNoticeItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Source { get; set; } = "Agent"; // "Claude Code" | "Gemini CLI" | "Agent"
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Status { get; set; } = "running"; // "running" | "approval" | "done" | "error"
    public string FilePath { get; set; } = "";
    public long UpdatedUtcMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public bool PopupSeen { get; set; }
}

/// <summary>
/// Persists recent Claude Code, Gemini CLI, and background agent notices
/// under %LOCALAPPDATA%\VoxClick\cli-notices.json (max 10 items).
/// </summary>
public static class CliNoticeStore
{
    private const int MaxItems = 10;
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoxClick",
        "cli-notices.json");

    public static List<CliNoticeItem> Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        lock (Sync)
        {
            return LoadUnlocked(target);
        }
    }

    public static void Save(List<CliNoticeItem> items, string? path = null)
    {
        var target = path ?? DefaultPath;
        lock (Sync)
        {
            SaveUnlocked(items ?? new List<CliNoticeItem>(), target);
        }
    }

    public static List<CliNoticeItem> Upsert(CliNoticeItem item, string? path = null)
    {
        if (item == null) return Load(path);
        var target = path ?? DefaultPath;
        lock (Sync)
        {
            var items = LoadUnlocked(target);
            var id = string.IsNullOrWhiteSpace(item.Id) ? Guid.NewGuid().ToString("N")[..12] : item.Id.Trim();
            var status = NormalizeStatus(item.Status);
            var source = NormalizeSource(item.Source);
            var existing = items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            var statusChanged = existing == null || !string.Equals(existing.Status, status, StringComparison.OrdinalIgnoreCase);

            items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

            var normalized = new CliNoticeItem
            {
                Id = id,
                Source = source,
                Title = (item.Title ?? "").Trim(),
                Detail = (item.Detail ?? "").Trim(),
                Status = status,
                FilePath = (item.FilePath ?? "").Trim(),
                UpdatedUtcMs = item.UpdatedUtcMs > 0 ? item.UpdatedUtcMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                PopupSeen = statusChanged ? false : item.PopupSeen,
            };

            items.Insert(0, normalized);
            items = items
                .OrderByDescending(i => i.UpdatedUtcMs)
                .Take(MaxItems)
                .ToList();

            SaveUnlocked(items, target);
            return items;
        }
    }

    public static List<CliNoticeItem> Upsert(
        string id,
        string source,
        string title,
        string detail = "",
        string status = "running",
        string filePath = "",
        string? path = null)
    {
        return Upsert(new CliNoticeItem
        {
            Id = id,
            Source = source,
            Title = title,
            Detail = detail,
            Status = status,
            FilePath = filePath,
            UpdatedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        }, path);
    }

    public static List<CliNoticeItem> Dismiss(string id, string? path = null)
    {
        var target = path ?? DefaultPath;
        lock (Sync)
        {
            var items = LoadUnlocked(target);
            if (!string.IsNullOrWhiteSpace(id))
            {
                var removed = items.RemoveAll(i => string.Equals(i.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    SaveUnlocked(items, target);
                }
            }
            return items;
        }
    }

    public static void Clear(string? path = null)
    {
        Save(new List<CliNoticeItem>(), path);
    }

    /// <summary>
    /// Returns the latest unseen notice with status "approval", "done", or "error"
    /// and marks it as seen so each transition pops a toast once.
    /// </summary>
    public static CliNoticeItem? ConsumePendingPopup(string? path = null)
    {
        var target = path ?? DefaultPath;
        lock (Sync)
        {
            if (!File.Exists(target)) return null;
            var items = LoadUnlocked(target);
            var match = items
                .Where(i => !i.PopupSeen && IsPopupStatus(i.Status))
                .OrderByDescending(i => i.UpdatedUtcMs)
                .FirstOrDefault();

            if (match == null) return null;

            match.PopupSeen = true;
            SaveUnlocked(items, target);
            return match;
        }
    }

    public static bool OpenItem(CliNoticeItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.FilePath)) return false;
        if (!File.Exists(item.FilePath) && !Directory.Exists(item.FilePath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<CliNoticeItem> LoadUnlocked(string target)
    {
        try
        {
            if (!File.Exists(target)) return new List<CliNoticeItem>();
            var json = File.ReadAllText(target);
            var items = JsonSerializer.Deserialize<List<CliNoticeItem>>(json, JsonOpts) ?? new List<CliNoticeItem>();
            return items
                .Where(i => i != null && (!string.IsNullOrWhiteSpace(i.Title) || !string.IsNullOrWhiteSpace(i.Detail)))
                .Select(i =>
                {
                    i.Id = string.IsNullOrWhiteSpace(i.Id) ? Guid.NewGuid().ToString("N")[..12] : i.Id.Trim();
                    i.Source = NormalizeSource(i.Source);
                    i.Status = NormalizeStatus(i.Status);
                    i.Title ??= "";
                    i.Detail ??= "";
                    i.FilePath ??= "";
                    return i;
                })
                .OrderByDescending(i => i.UpdatedUtcMs)
                .Take(MaxItems)
                .ToList();
        }
        catch
        {
            return new List<CliNoticeItem>();
        }
    }

    private static void SaveUnlocked(List<CliNoticeItem> items, string target)
    {
        try
        {
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var trimmed = items
                .OrderByDescending(i => i.UpdatedUtcMs)
                .Take(MaxItems)
                .ToList();
            File.WriteAllText(target, JsonSerializer.Serialize(trimmed, JsonOpts));
        }
        catch
        {
            // Non-fatal.
        }
    }

    private static bool IsPopupStatus(string? status)
    {
        return string.Equals(status, "approval", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "done", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "error", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSource(string? source)
    {
        if (string.Equals(source, "Claude Code", StringComparison.OrdinalIgnoreCase)) return "Claude Code";
        if (string.Equals(source, "Gemini CLI", StringComparison.OrdinalIgnoreCase)) return "Gemini CLI";
        return "Agent";
    }

    private static string NormalizeStatus(string? status)
    {
        if (string.Equals(status, "approval", StringComparison.OrdinalIgnoreCase)) return "approval";
        if (string.Equals(status, "done", StringComparison.OrdinalIgnoreCase)) return "done";
        if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase)) return "error";
        return "running";
    }
}
