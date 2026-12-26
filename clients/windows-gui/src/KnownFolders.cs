using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

/// <summary>
/// Maps spoken names of Windows shell folders to open targets so "open
/// downloads" and similar requests run locally without an app-index scan or a
/// model call. Names are generic OS folders, never per-app rules.
/// </summary>
public static class KnownFolders
{
    private sealed record FolderEntry(
        string DisplayName,
        Environment.SpecialFolder? Folder = null,
        string? Suffix = null,
        string? ShellTarget = null);

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly string[] FolderSuffixes = { " folder", " directory", " dir" };

    private static readonly Dictionary<string, FolderEntry> Entries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["desktop"] = new("Desktop", Environment.SpecialFolder.DesktopDirectory),
        ["documents"] = new("Documents", Environment.SpecialFolder.MyDocuments),
        ["document"] = new("Documents", Environment.SpecialFolder.MyDocuments),
        ["docs"] = new("Documents", Environment.SpecialFolder.MyDocuments),
        ["downloads"] = new("Downloads", Environment.SpecialFolder.UserProfile, "Downloads"),
        ["download"] = new("Downloads", Environment.SpecialFolder.UserProfile, "Downloads"),
        ["pictures"] = new("Pictures", Environment.SpecialFolder.MyPictures),
        ["picture"] = new("Pictures", Environment.SpecialFolder.MyPictures),
        ["photos"] = new("Pictures", Environment.SpecialFolder.MyPictures),
        ["music"] = new("Music", Environment.SpecialFolder.MyMusic),
        ["videos"] = new("Videos", Environment.SpecialFolder.MyVideos),
        ["video"] = new("Videos", Environment.SpecialFolder.MyVideos),
        ["movies"] = new("Videos", Environment.SpecialFolder.MyVideos),
        ["home"] = new("Home", Environment.SpecialFolder.UserProfile),
        ["user folder"] = new("Home", Environment.SpecialFolder.UserProfile),
        ["user profile"] = new("Home", Environment.SpecialFolder.UserProfile),
        ["profile"] = new("Home", Environment.SpecialFolder.UserProfile),
        ["this pc"] = new("This PC", ShellTarget: "shell:MyComputerFolder"),
        ["computer"] = new("This PC", ShellTarget: "shell:MyComputerFolder"),
        ["my computer"] = new("This PC", ShellTarget: "shell:MyComputerFolder"),
        ["recycle bin"] = new("Recycle Bin", ShellTarget: "shell:RecycleBinFolder"),
        ["recyclebin"] = new("Recycle Bin", ShellTarget: "shell:RecycleBinFolder"),
        ["trash"] = new("Recycle Bin", ShellTarget: "shell:RecycleBinFolder"),
    };

    private static string Normalize(string? query)
    {
        var text = (query ?? string.Empty).Trim().Trim('"', '\'').Trim().ToLowerInvariant();
        if (text.Length == 0) return string.Empty;
        text = Spaces.Replace(text, " ");
        if (text.StartsWith("the ", StringComparison.Ordinal)) text = text.Substring(4);
        if (text.StartsWith("my ", StringComparison.Ordinal) && !Entries.ContainsKey(text))
            text = text.Substring(3);
        foreach (var suffix in FolderSuffixes)
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal) && text.Length > suffix.Length)
            {
                text = text.Substring(0, text.Length - suffix.Length).Trim();
                break;
            }
        }
        return text;
    }

    public static bool TryResolve(
        string? query,
        out string target,
        out string displayName,
        Func<Environment.SpecialFolder, string>? getFolder = null)
    {
        target = string.Empty;
        displayName = string.Empty;
        var key = Normalize(query);
        if (key.Length == 0 || !Entries.TryGetValue(key, out var entry)) return false;

        if (!string.IsNullOrEmpty(entry.ShellTarget))
        {
            target = entry.ShellTarget!;
            displayName = entry.DisplayName;
            return true;
        }
        if (entry.Folder == null) return false;

        var lookup = getFolder ?? Environment.GetFolderPath;
        var root = lookup(entry.Folder.Value);
        if (string.IsNullOrWhiteSpace(root)) return false;

        target = string.IsNullOrEmpty(entry.Suffix) ? root : Path.Combine(root, entry.Suffix!);
        displayName = entry.DisplayName;
        return true;
    }
}
