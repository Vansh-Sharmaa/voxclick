using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace VoxClick.Windows;

public sealed class ShelfItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "file"; // "file" | "folder"
    public long AddedUtcMs { get; set; }
}

/// <summary>
/// Persists files and folders dragged onto the VoxClick Dynamic Island notch
/// under %LOCALAPPDATA%\VoxClick\shelf\shelf.json.
/// </summary>
public static class ShelfStore
{
    private const int MaxItems = 12;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoxClick", "shelf", "shelf.json");

    public static List<ShelfItem> Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return new List<ShelfItem>();
            var items = JsonSerializer.Deserialize<List<ShelfItem>>(File.ReadAllText(StorePath)) ?? new List<ShelfItem>();
            return items.Where(i => !string.IsNullOrWhiteSpace(i.Path) && (File.Exists(i.Path) || Directory.Exists(i.Path))).ToList();
        }
        catch
        {
            return new List<ShelfItem>();
        }
    }

    public static void Save(List<ShelfItem> items)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(items, JsonOpts));
        }
        catch
        {
            // Non-fatal.
        }
    }

    public static List<ShelfItem> AddPath(string rawPath)
    {
        var items = Load();
        var clean = (rawPath ?? string.Empty).Trim();
        if (clean.Length == 0 || (!File.Exists(clean) && !Directory.Exists(clean))) return items;

        items.RemoveAll(i => string.Equals(i.Path, clean, StringComparison.OrdinalIgnoreCase));
        var isDir = Directory.Exists(clean);
        var name = Path.GetFileName(clean.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name)) name = clean;

        items.Insert(0, new ShelfItem
        {
            Name = name,
            Path = clean,
            Kind = isDir ? "folder" : "file",
            AddedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        });
        if (items.Count > MaxItems) items.RemoveRange(MaxItems, items.Count - MaxItems);
        Save(items);
        return items;
    }

    public static void Clear() => Save(new List<ShelfItem>());

    public static bool OpenItem(ShelfItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Path)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
