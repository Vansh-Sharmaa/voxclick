using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VoxClick.Windows;

/// <summary>
/// In-memory index of installed apps built once at startup from the Start
/// Menu shortcuts and Get-StartApps. Lets "open &lt;app&gt;" launch locally in
/// milliseconds with zero model calls. Kept fresh while running (Start Menu
/// watcher + on-miss refresh) so newly installed software is found too.
/// </summary>
internal static class AppIndex
{
    internal sealed class AppEntry
    {
        public string Name { get; init; } = "";
        public string Normalized { get; set; } = "";
        public string LaunchTarget { get; init; } = "";
        public bool IsAppId { get; init; }
        public bool IsExecutable { get; init; }

        // Resolved lazily (or in the background warm task) from a .lnk.
        public bool ResolveTried;
        public string TargetExe = "";
        public string Arguments = "";
        public string WorkingDirectory = "";
    }

    private static readonly object Gate = new();
    private static readonly List<AppEntry> Entries = new();
    private static readonly HashSet<string> SeenNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, AppEntry> ExactIndex = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, AppEntry> CompactIndex = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, List<AppEntry>> TokenIndex = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, List<AppEntry>> PrefixIndex = new(StringComparer.Ordinal);
    private static readonly List<FileSystemWatcher> Watchers = new();
    private static bool _started;
    private static Task? _warmTask;
    private static long _lastStartAppsTick;
    private static int _startAppsRefreshInFlight;
    private static int _refreshScheduled;
    private static volatile string _lastLaunchedNormalized = "";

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
        try { ScanAppPaths(); } catch { }
        StartWatchers();

        _warmTask = Task.Run(() =>
        {
            try { AddStartApps(12000); } catch { }
            try { ResolveTopShortcuts(64); } catch { }
            ResolveAllShortcuts();
        });
    }

    /// <summary>Names of indexed apps (used to build the on-device speech grammar).</summary>
    public static string[] GetAppNames(int max = 120)
    {
        lock (Gate)
        {
            var names = new List<string>(Math.Min(max, Entries.Count));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Entries)
            {
                if (names.Count >= max) break;
                if (string.IsNullOrWhiteSpace(entry.Name)) continue;
                if (seen.Add(entry.Name)) names.Add(entry.Name);
            }
            return names.ToArray();
        }
    }

    /// <summary>Launches an installed app or URL matching the query. Returns false when nothing matches.</summary>
    public static bool TryLaunch(string query, out string launchedName)
    {
        launchedName = string.Empty;
        var raw = (query ?? string.Empty).Trim().Trim('"', '\'').Trim();
        if (raw.Length == 0) return false;

        if (KnownFolders.TryResolve(raw, out var knownTarget, out var knownName))
        {
            return OpenShell(knownTarget, knownName, out launchedName);
        }

        // URLs and existing files/folders open directly.
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!BrowserUrlPolicy.TryNormalizeHttpUrl(raw, out var safeUrl)) return false;
            if (!BrowserDiscovery.OpenUrl(safeUrl).Success) return false;
            launchedName = safeUrl;
            return true;
        }

        if (File.Exists(raw) || Directory.Exists(raw))
        {
            return OpenShell(raw, Path.GetFileNameWithoutExtension(raw), out launchedName);
        }

        var cleaned = NormalizeQuery(raw);
        var normalizedQuery = Normalize(cleaned);
        if (normalizedQuery.Length == 0) return false;

        EnsureIndex(normalizedQuery);
        var best = FindBest(normalizedQuery, out var bestScore);

        if (best == null || bestScore <= 0)
        {
            // A newly installed app may not be indexed yet: refresh once and retry.
            RefreshOnMiss();
            best = FindBest(normalizedQuery, out bestScore);
        }

        if (best == null || bestScore <= 0)
        {
            // "youtube.com"-style shorthand: open in the user's/default browser.
            if (LooksLikeDomain(raw))
            {
                if (!BrowserDiscovery.OpenUrl("https://" + raw).Success) return false;
                launchedName = raw;
                return true;
            }
            best = DiscoverExecutableEntry(cleaned, normalizedQuery, out bestScore);
            if (best == null || bestScore <= 0) return false;
        }

        try
        {
            if (!TryLaunchEntry(best))
            {
                return false;
            }
            _lastLaunchedNormalized = best.Normalized;
            RememberBrowserEntry(best);
            launchedName = best.Name;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Opens an app or URL: focuses an already-running matching window first,
    /// otherwise launches it. Returns immediately after activation/spawn.
    /// </summary>
    public static bool TryOpenOrFocus(string query, out string displayName, out bool focusedExisting)
    {
        displayName = string.Empty;
        focusedExisting = false;
        var raw = (query ?? string.Empty).Trim().Trim('"', '\'').Trim();
        if (raw.Length == 0) return false;

        if (KnownFolders.TryResolve(raw, out var knownTarget, out var knownName))
        {
            return OpenShell(knownTarget, knownName, out displayName);
        }

        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!BrowserUrlPolicy.TryNormalizeHttpUrl(raw, out var safeUrl)) return false;
            if (!BrowserDiscovery.OpenUrl(safeUrl).Success) return false;
            displayName = safeUrl;
            return true;
        }
        if (File.Exists(raw) || Directory.Exists(raw))
        {
            return OpenShell(raw, Path.GetFileNameWithoutExtension(raw), out displayName);
        }

        var cleaned = NormalizeQuery(raw);
        var normalizedQuery = Normalize(cleaned);
        if (normalizedQuery.Length == 0) return false;

        EnsureIndex(normalizedQuery);
        var best = FindBest(normalizedQuery, out var bestScore);
        if (best == null || bestScore <= 0)
        {
            RefreshOnMiss();
            best = FindBest(normalizedQuery, out bestScore);
        }
        if (best == null || bestScore <= 0)
        {
            if (LooksLikeDomain(raw))
            {
                if (!BrowserDiscovery.OpenUrl("https://" + raw).Success) return false;
                displayName = raw;
                return true;
            }
            best = DiscoverExecutableEntry(cleaned, normalizedQuery, out bestScore);
            if (best == null || bestScore <= 0) return false;
        }

        try
        {
            if (WindowFocus.TryFocus(best.Name, out var title))
            {
                _lastLaunchedNormalized = best.Normalized;
                displayName = title.Length > 0 ? title : best.Name;
                focusedExisting = true;
                RememberBrowserEntry(best);
                return true;
            }
            if (!string.Equals(best.Name, raw, StringComparison.OrdinalIgnoreCase) &&
                WindowFocus.TryFocus(raw, out title))
            {
                _lastLaunchedNormalized = best.Normalized;
                displayName = title.Length > 0 ? title : best.Name;
                focusedExisting = true;
                RememberBrowserEntry(best);
                return true;
            }
        }
        catch
        {
            // Focus is best effort; launching still works.
        }

        try
        {
            if (!TryLaunchEntry(best)) return false;
            _lastLaunchedNormalized = best.Normalized;
            displayName = best.Name;
            RememberBrowserEntry(best);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void RememberBrowserEntry(AppEntry entry)
    {
        if (entry.IsAppId) return;
        try
        {
            lock (entry) { ResolveShortcutLocked(entry); }
            if (!string.IsNullOrWhiteSpace(entry.TargetExe))
            {
                BrowserDiscovery.RememberOpenedExecutable(entry.TargetExe);
            }
        }
        catch { }
    }

    private static AppEntry? FindBest(string normalizedQuery, out int bestScore)
    {
        bestScore = 0;
        AppEntry? best = null;

        AppEntry[] snapshot;
        lock (Gate)
        {
            if (ExactIndex.TryGetValue(normalizedQuery, out var exact))
            {
                snapshot = new[] { exact };
            }
            else
            {
                var compactQuery = Compact(normalizedQuery);
                if (compactQuery.Length > 0 && CompactIndex.TryGetValue(compactQuery, out var compact))
                {
                    snapshot = new[] { compact };
                }
                else
                {
                    snapshot = CollectCandidatesLocked(normalizedQuery);
                }
            }
        }

        var lastLaunched = _lastLaunchedNormalized;
        foreach (var entry in snapshot)
        {
            var score = MatchScoreNormalized(entry.Normalized, normalizedQuery);
            if (score > 0 && entry.Normalized == lastLaunched) score = Math.Min(100, score + 12);
            if (score > bestScore ||
                (score == bestScore && score > 0 && best != null && entry.Name.Length < best.Name.Length))
            {
                bestScore = score;
                best = entry;
            }
        }
        return best;
    }

    /// <summary>
    /// O(1)-ish candidate collection for common queries: normalized tokens and
    /// the leading 3-character bucket narrow the scan; only truly unknown
    /// queries fall back to scoring the full index.
    /// </summary>
    private static AppEntry[] CollectCandidatesLocked(string normalizedQuery)
    {
        if (Entries.Count == 0) return Array.Empty<AppEntry>();
        var seen = new HashSet<AppEntry>(ReferenceEqualityComparer.Instance);
        var candidates = new List<AppEntry>();

        void Add(AppEntry entry)
        {
            if (seen.Add(entry)) candidates.Add(entry);
        }

        if (ExactIndex.TryGetValue(normalizedQuery, out var exact)) Add(exact);
        var compactQuery = Compact(normalizedQuery);
        if (compactQuery.Length > 0 && CompactIndex.TryGetValue(compactQuery, out var compactEntry)) Add(compactEntry);
        if (normalizedQuery.Length >= 3 && PrefixIndex.TryGetValue(normalizedQuery.Substring(0, 3), out var prefixBucket))
        {
            foreach (var entry in prefixBucket) Add(entry);
        }
        foreach (var token in normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TokenIndex.TryGetValue(token, out var tokenBucket))
            {
                foreach (var entry in tokenBucket) Add(entry);
            }
        }

        if (candidates.Count == 0) return Entries.ToArray();
        return candidates.ToArray();
    }

    private static string Compact(string normalized) => normalized.Replace(" ", "", StringComparison.Ordinal);

    private static void ResolveTopShortcuts(int max)
    {
        AppEntry[] snapshot;
        lock (Gate)
        {
            snapshot = Entries
                .Where(e => !e.IsAppId)
                .OrderBy(e => TopAppPriority(e.Normalized))
                .ThenBy(e => e.Name.Length)
                .Take(Math.Max(1, max))
                .ToArray();
        }
        foreach (var entry in snapshot)
        {
            try { lock (entry) { ResolveShortcutLocked(entry); } }
            catch { }
        }
    }

    private static int TopAppPriority(string normalized)
    {
        string[] hot =
        {
            "chrome", "google chrome", "edge", "microsoft edge", "brave", "brave browser",
            "firefox", "mozilla firefox", "notepad", "calculator", "spotify", "discord",
            "slack", "visual studio code", "code", "word", "excel", "terminal",
            "windows terminal", "command prompt", "file explorer", "settings",
        };
        for (var i = 0; i < hot.Length; i++)
        {
            if (normalized == hot[i] || normalized.StartsWith(hot[i] + " ", StringComparison.Ordinal))
            {
                return i;
            }
        }
        return hot.Length;
    }

    private static bool TryLaunchEntry(AppEntry entry)
    {
        if (entry.IsAppId)
        {
            return TryActivateUwp(entry.LaunchTarget);
        }

        if (entry.IsExecutable && File.Exists(entry.TargetExe))
        {
            try
            {
                var workDir = Directory.Exists(entry.WorkingDirectory)
                    ? entry.WorkingDirectory
                    : Path.GetDirectoryName(entry.TargetExe) ?? "";
                Process.Start(new ProcessStartInfo(entry.TargetExe)
                {
                    UseShellExecute = true,
                    WorkingDirectory = workDir,
                });
                return true;
            }
            catch
            {
                // Fall through to shell launch by path.
            }
        }

        bool resolved;
        lock (entry)
        {
            resolved = ResolveShortcutLocked(entry);
        }

        if (resolved && File.Exists(entry.TargetExe))
        {
            try
            {
                var workDir = Directory.Exists(entry.WorkingDirectory)
                    ? entry.WorkingDirectory
                    : Path.GetDirectoryName(entry.TargetExe) ?? "";
                var psi = new ProcessStartInfo(entry.TargetExe)
                {
                    UseShellExecute = false,
                    WorkingDirectory = workDir,
                };
                if (!string.IsNullOrEmpty(entry.Arguments)) psi.Arguments = entry.Arguments;
                Process.Start(psi);
                return true;
            }
            catch
            {
                // Elevated or special target: let the shell handle the shortcut.
            }
        }

        Process.Start(new ProcessStartInfo(entry.LaunchTarget) { UseShellExecute = true });
        return true;
    }

    private static void ResolveAllShortcuts()
    {
        AppEntry[] snapshot;
        lock (Gate) { snapshot = Entries.ToArray(); }
        foreach (var entry in snapshot)
        {
            if (entry.IsAppId) continue;
            try
            {
                lock (entry) { ResolveShortcutLocked(entry); }
            }
            catch { }
        }
    }

    private static bool ResolveShortcutLocked(AppEntry entry)
    {
        if (entry.ResolveTried) return !string.IsNullOrEmpty(entry.TargetExe);
        entry.ResolveTried = true;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return false;
            var shell = Activator.CreateInstance(shellType);
            if (shell == null) return false;
            var shortcut = shellType.InvokeMember(
                "CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { entry.LaunchTarget });
            if (shortcut == null) return false;

            var shortcutType = shortcut.GetType();
            entry.TargetExe = (shortcutType.InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string ?? "").Trim();
            entry.Arguments = (shortcutType.InvokeMember("Arguments", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string ?? "").Trim();
            entry.WorkingDirectory = (shortcutType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string ?? "").Trim();
            return !string.IsNullOrEmpty(entry.TargetExe);
        }
        catch
        {
            return false;
        }
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            int options,
            out uint processId);
    }

    private static bool TryActivateUwp(string appId)
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"));
            if (type != null)
            {
                var manager = Activator.CreateInstance(type) as IApplicationActivationManager;
                if (manager != null && manager.ActivateApplication(appId, null, 0, out _) == 0)
                {
                    return true;
                }
            }
        }
        catch
        {
            // Fall back to the AppsFolder shell route below.
        }

        try
        {
            var psi = new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{appId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            Process.Start(psi);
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

    /// <summary>
    /// Side-effect-free probe: true when an installed app matches the query.
    /// Never blocks on the background index warm and never refreshes; the
    /// launch path handles cold misses.
    /// </summary>
    public static bool HasMatch(string? query, out string matchedName)
    {
        matchedName = string.Empty;
        var raw = (query ?? string.Empty).Trim().Trim('"', '\'').Trim();
        if (raw.Length == 0) return false;
        if (KnownFolders.TryResolve(raw, out _, out var knownName))
        {
            matchedName = knownName;
            return true;
        }
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var normalizedQuery = Normalize(NormalizeQuery(raw));
        if (normalizedQuery.Length == 0) return false;
        var best = FindBest(normalizedQuery, out var bestScore);
        if (best == null || bestScore <= 0) return false;
        matchedName = best.Name;
        return true;
    }

    private static void EnsureIndex(string? normalizedQuery = null)
    {
        if (!_started) Prewarm();
    }

    private static void RefreshOnMiss()
    {
        // Start Menu shortcuts are fast to re-scan; store apps come from
        // Get-StartApps, which is spawned in the background with single-flight
        // throttling so a miss never stalls the first open.
        try { ScanShortcuts(); } catch { }
        try { ScanAppPaths(); } catch { }
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastStartAppsTick);
        if (now - last <= 15000) return;
        if (Interlocked.CompareExchange(ref _startAppsRefreshInFlight, 1, 0) != 0) return;
        _ = Task.Run(() =>
        {
            try { AddStartApps(4000); } catch { }
            finally { Interlocked.Exchange(ref _startAppsRefreshInFlight, 0); }
        });
    }

    private static List<string> StartMenuProgramsDirs()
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
        return dirs;
    }

    private static void StartWatchers()
    {
        lock (Gate)
        {
            if (Watchers.Count > 0) return;
            foreach (var dir in StartMenuProgramsDirs())
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var watcher = new FileSystemWatcher(dir, "*.lnk")
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                        EnableRaisingEvents = true,
                    };
                    watcher.Created += (_, _) => ScheduleRefresh();
                    watcher.Renamed += (_, _) => ScheduleRefresh();
                    watcher.Changed += (_, _) => ScheduleRefresh();
                    Watchers.Add(watcher);
                }
                catch
                {
                    // A watched folder we cannot open simply relies on misses.
                }
            }
        }
    }

    private static void ScheduleRefresh()
    {
        if (Interlocked.Exchange(ref _refreshScheduled, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(700);
                try { ScanShortcuts(); } catch { }
            }
            finally
            {
                Interlocked.Exchange(ref _refreshScheduled, 0);
            }
        });
    }

    private static AppEntry? DiscoverExecutableEntry(string cleaned, string normalizedQuery, out int score)
    {
        score = 0;
        try { ScanAppPaths(); } catch { }
        try { RegisterPathExecutable(cleaned); } catch { }
        return FindBest(normalizedQuery, out score);
    }

    /// <summary>
    /// Scans the standard App Paths registry keys so apps that register an
    /// executable (browsers, Office, installers) are launchable even without a
    /// Start Menu shortcut.
    /// </summary>
    private static void ScanAppPaths()
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var paths = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                    if (paths == null) continue;

                    foreach (var subName in paths.GetSubKeyNames())
                    {
                        try
                        {
                            using var sub = paths.OpenSubKey(subName);
                            if (sub == null) continue;
                            var raw = (sub.GetValue(string.Empty) as string ?? sub.GetValue(null) as string) ?? "";
                            var exe = CleanExecutablePath(raw);
                            if (exe.Length == 0 || !File.Exists(exe)) continue;

                            var friendly = (sub.GetValue("FriendlyAppName") as string ?? "").Trim();
                            var exeName = Path.GetFileNameWithoutExtension(subName);
                            var display = friendly.Length > 0 ? friendly : exeName;
                            if (display.Length == 0) continue;

                            AddExecutableEntry(display, exe, sub.GetValue("Path") as string);
                            if (exeName.Length > 0 &&
                                !string.Equals(exeName, display, StringComparison.OrdinalIgnoreCase))
                            {
                                AddExecutableEntry(exeName, exe, sub.GetValue("Path") as string);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
    }

    private static void AddExecutableEntry(string name, string exePath, string? registeredWorkDir)
    {
        var workDir = !string.IsNullOrWhiteSpace(registeredWorkDir) && Directory.Exists(registeredWorkDir)
            ? registeredWorkDir!
            : Path.GetDirectoryName(exePath) ?? "";
        AddEntry(new AppEntry
        {
            Name = name.Trim(),
            LaunchTarget = exePath,
            IsExecutable = true,
            TargetExe = exePath,
            WorkingDirectory = workDir,
            ResolveTried = true,
        });
    }

    private static void RegisterPathExecutable(string query)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"'))
            .Where(d => d.Length > 0 && Directory.Exists(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        if (!ResolveExecutableInDirs(dirs, query, out var exePath, out var displayName)) return;
        AddExecutableEntry(displayName, exePath, null);
    }

    /// <summary>Pure helper: strips quotes/arguments from an App Paths value.</summary>
    internal static string CleanExecutablePath(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0) return string.Empty;
        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text.Substring(1, end - 1).Trim() : text.Trim('"').Trim();
        }
        var exeIndex = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeIndex > 0 ? text.Substring(0, exeIndex + 4).Trim() : text;
    }

    /// <summary>
    /// Finds an executable on PATH: exact basename match first, then a strong
    /// name match. Testable against any directory list.
    /// </summary>
    internal static bool ResolveExecutableInDirs(
        IEnumerable<string> dirs,
        string query,
        out string exePath,
        out string displayName)
    {
        exePath = string.Empty;
        displayName = string.Empty;
        var raw = (query ?? string.Empty).Trim().Trim('"', '\'').Trim();
        var normalized = Normalize(raw);
        if (normalized.Length == 0) return false;

        var bestScore = 0;
        foreach (var dir in dirs)
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.exe"); }
            catch { continue; }

            try
            {
                foreach (var file in files)
                {
                    var baseName = Path.GetFileNameWithoutExtension(file);
                    var candidate = Normalize(baseName);
                    if (candidate.Length == 0) continue;
                    if (candidate == normalized || candidate == normalized + " exe")
                    {
                        exePath = file;
                        displayName = baseName;
                        return true;
                    }
                    var score = MatchScoreNormalized(candidate, normalized);
                    if (score >= 60 && score > bestScore)
                    {
                        bestScore = score;
                        exePath = file;
                        displayName = baseName;
                    }
                }
            }
            catch { }
        }
        return bestScore >= 60 && exePath.Length > 0;
    }

    private static void ScanShortcuts()
    {
        foreach (var dir in StartMenuProgramsDirs())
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

    private static void AddStartApps(int timeoutMs = 12000)
    {
        Interlocked.Exchange(ref _lastStartAppsTick, Environment.TickCount64);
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
        if (!proc.WaitForExit(timeoutMs))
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
            entry.Normalized = key;
            Entries.Add(entry);
            ExactIndex[key] = entry;
            var compact = Compact(key);
            if (compact.Length > 0 && !CompactIndex.ContainsKey(compact))
            {
                CompactIndex[compact] = entry;
            }
            if (key.Length >= 3)
            {
                var prefix = key.Substring(0, 3);
                if (!PrefixIndex.TryGetValue(prefix, out var prefixBucket))
                {
                    prefixBucket = new List<AppEntry>();
                    PrefixIndex[prefix] = prefixBucket;
                }
                prefixBucket.Add(entry);
            }
            foreach (var token in key.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!TokenIndex.TryGetValue(token, out var tokenBucket))
                {
                    tokenBucket = new List<AppEntry>();
                    TokenIndex[token] = tokenBucket;
                }
                tokenBucket.Add(entry);
            }
        }
    }

    internal static AppEntry? FindBestForTest(string query, out int bestScore)
    {
        var cleaned = NormalizeQuery(query ?? string.Empty);
        var normalized = Normalize(cleaned);
        if (normalized.Length == 0)
        {
            bestScore = 0;
            return null;
        }
        return FindBest(normalized, out bestScore);
    }

    internal static void AddEntryForTest(string name, string launchTarget = "test.exe")
    {
        AddEntry(new AppEntry { Name = name, LaunchTarget = launchTarget, IsAppId = false });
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
        // Keep "Notepad++" / "C++" distinct from "Notepad" / "C" so an exact
        // match never lands on a different app that only shares the name stem.
        s = s.Replace("+", " plus ");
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
    public static int MatchScore(string appName, string query) =>
        MatchScoreNormalized(Normalize(appName), Normalize(query));

    /// <summary>
    /// Best match score for a spoken query without launching anything. Used by
    /// the live voice session to fire "open &lt;app&gt;" as soon as the spoken
    /// target resolves to an indexed app.
    /// </summary>
    public static int BestMatchScore(string? query)
    {
        var cleaned = NormalizeQuery(query ?? string.Empty);
        var q = Normalize(cleaned);
        if (q.Length == 0) return 0;
        EnsureIndex(q);
        AppEntry[] snapshot;
        lock (Gate) { snapshot = CollectCandidatesLocked(q); }
        var best = 0;
        foreach (var entry in snapshot)
        {
            var score = MatchScoreNormalized(entry.Normalized, q);
            if (score > best) best = score;
        }
        return best;
    }

    /// <summary>Same scoring for already-normalized strings (hot path).</summary>
    internal static int MatchScoreNormalized(string name, string q)
    {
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
