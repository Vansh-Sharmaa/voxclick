using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Freefall.Windows;

/// <summary>
/// In-memory index of installed apps built once at startup from the Start
/// Menu shortcuts and Get-StartApps. Lets "open &lt;app&gt;" launch locally in
/// milliseconds with zero model calls.
/// </summary>
internal static class AppIndex
{
    internal sealed class AppEntry
    {
        public string Name { get; init; } = "";
        public string LaunchTarget { get; init; } = "";
        public bool IsAppId { get; init; }
    }

    private static readonly object Gate = new();
    private static readonly List<AppEntry> Entries = new();
    private static readonly HashSet<string> SeenNames = new(StringComparer.OrdinalIgnoreCase);
    private static bool _started;
    private static Task? _warmTask;

    /// <summary>Starts the background index build. Safe to call more than once.</summary>
    public static void Prewarm()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
        }

        // Start Menu shortcuts are quick to enumerate; run them right away so
        // the first "open ..." already has most apps available.
        try { ScanShortcuts(); } catch { }

        _warmTask = Task.Run(() =>
        {
            try { AddStartApps(); } catch { }
        });
    }

    /// <summary>Launches an installed app or URL matching the query. Returns false when nothing matches.</summary>
    public static bool TryLaunch(string query, out string launchedName)
    {
        launchedName = string.Empty;
        var raw = (query ?? string.Empty).Trim().Trim('"', '\'').Trim();
        if (raw.Length == 0) return false;

        // URLs and existing files/folders open directly.
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return OpenShell(raw, raw, out launchedName);
        }

        if (File.Exists(raw) || Directory.Exists(raw))
        {
            return OpenShell(raw, Path.GetFileNameWithoutExtension(raw), out launchedName);
        }

        var cleaned = NormalizeQuery(raw);
        if (cleaned.Length == 0) return false;

        EnsureIndex();
        AppEntry? best = null;
        var bestScore = 0;
        List<AppEntry> snapshot;
        lock (Gate) { snapshot = Entries.ToList(); }

        foreach (var entry in snapshot)
        {
            var score = MatchScore(entry.Name, cleaned);
            if (score > bestScore || (score == bestScore && score > 0 && best != null && entry.Name.Length < best.Name.Length))
            {
                bestScore = score;
                best = entry;
            }
        }

        if (best == null || bestScore <= 0)
        {
            // "youtube.com"-style shorthand: open in the default browser.
            if (LooksLikeDomain(raw))
            {
                return OpenShell("https://" + raw, raw, out launchedName);
            }
            return false;
        }

        try
        {
            if (best.IsAppId)
            {
                var psi = new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{best.LaunchTarget}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                Process.Start(psi);
            }
            else
            {
                Process.Start(new ProcessStartInfo(best.LaunchTarget) { UseShellExecute = true });
            }
            launchedName = best.Name;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool OpenShell(string target, string name, out string launchedName)
    {
        launchedName = string.Empty;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            launchedName = name;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void EnsureIndex()
    {
        if (!_started) Prewarm();

        Task? warm;
        lock (Gate) { warm = _warmTask; }
        if (warm != null && !warm.IsCompleted)
        {
            try { warm.Wait(1200); } catch { }
        }
    }

    private static void ScanShortcuts()
    {
        var dirs = new List<string>();
        try
        {
            var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
            if (!string.IsNullOrEmpty(common)) dirs.Add(Path.Combine(common, "Programs"));
        }
        catch { }
        try
        {
            var user = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
            if (!string.IsNullOrEmpty(user)) dirs.Add(Path.Combine(user, "Programs"));
        }
        catch { }

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                try
                {
                    var name = Path.GetFileNameWithoutExtension(file).Trim();
                    if (name.Length == 0) continue;
                    if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    AddEntry(new AppEntry { Name = name, LaunchTarget = file, IsAppId = false });
                }
                catch { }
            }
        }
    }

    private static void AddStartApps()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; Get-StartApps | ConvertTo-Json -Compress\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var proc = Process.Start(psi);
        if (proc == null) return;

        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(12000))
        {
            try { proc.Kill(true); } catch { }
            return;
        }

        var json = stdout.GetAwaiter().GetResult().Trim();
        if (json.Length == 0) return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                AddStartAppElement(doc.RootElement);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    AddStartAppElement(item);
                }
            }
        }
        catch { }
    }

    private static void AddStartAppElement(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return;
        var name = item.TryGetProperty("Name", out var n) ? n.GetString() : null;
        var appId = item.TryGetProperty("AppID", out var a) ? a.GetString() : null;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(appId)) return;
        AddEntry(new AppEntry { Name = name.Trim(), LaunchTarget = appId.Trim(), IsAppId = true });
    }

    private static void AddEntry(AppEntry entry)
    {
        var key = Normalize(entry.Name);
        if (key.Length == 0) return;
        lock (Gate)
        {
            if (!SeenNames.Add(key)) return;
            Entries.Add(entry);
        }
    }

    private static string NormalizeQuery(string raw)
    {
        var s = raw.Trim().Trim('"', '\'').Trim();
        foreach (var suffix in new[] { " app", " application", " program" })
        {
            if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && s.Length > suffix.Length)
            {
                s = s.Substring(0, s.Length - suffix.Length).Trim();
                break;
            }
        }
        if (s.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
        {
            s = s.Substring(4).Trim();
        }
        return s;
    }

    /// <summary>Lowercase, punctuation collapsed to single spaces.</summary>
    public static string Normalize(string? name)
    {
        var s = (name ?? string.Empty).ToLowerInvariant();
        s = Regex.Replace(s, @"[^a-z0-9]+", " ").Trim();
        return s;
    }

    private static bool LooksLikeDomain(string raw)
    {
        if (raw.Any(char.IsWhiteSpace)) return false;
        var lower = raw.ToLowerInvariant();
        if (lower.EndsWith(".exe") || lower.EndsWith(".lnk") || lower.EndsWith(".bat") || lower.EndsWith(".cmd")) return false;
        var dot = lower.LastIndexOf('.');
        if (dot <= 0 || dot == lower.Length - 1) return false;
        var tld = lower.Substring(dot + 1);
        return tld.Length is >= 2 and <= 24 && tld.All(char.IsLetter);
    }

    /// <summary>Ranks how well an app name matches a query; 0 means no match.</summary>
    public static int MatchScore(string appName, string query)
    {
        var name = Normalize(appName);
        var q = Normalize(query);
        if (name.Length == 0 || q.Length == 0) return 0;

        if (name == q) return 100;
        if (name.Replace(" ", "") == q.Replace(" ", "")) return 95;
        if (name.StartsWith(q, StringComparison.Ordinal)) return 80;
        if (name.Contains(q, StringComparison.Ordinal)) return 60;

        var nameTokens = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var queryTokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // Every query word is a prefix of some word in the app name ("vs code"
        // matches "Visual Studio Code").
        if (queryTokens.Length > 0 && queryTokens.All(qt => nameTokens.Any(nt => nt.StartsWith(qt, StringComparison.Ordinal))))
        {
            return 52;
        }

        // All query words appear somewhere in the name.
        if (queryTokens.Length > 1 && queryTokens.All(qt => name.Contains(qt, StringComparison.Ordinal)))
        {
            return 48;
        }

        // The app name is a prefix of the query ("notepad" matches "notepad plus").
        if (nameTokens.Length > 0 && name.Length >= 3 && q.StartsWith(name, StringComparison.Ordinal))
        {
            return 44;
        }

        return 0;
    }
}
