using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace VoxClick.Windows;

public enum BrowserSelectionSource
{
    None,
    Configured,
    Foreground,
    UserOpened,
    Running,
    Default,
}

public sealed record BrowserTarget(string ExecutablePath, bool IsRunning, BrowserSelectionSource Source);

internal sealed record BrowserSelectionInput(
    string? ConfiguredExecutable,
    string? ForegroundExecutable,
    string? RememberedExecutable,
    IReadOnlyList<string> OpenBrowserExecutables,
    IReadOnlyCollection<string> RunningExecutables,
    string? DefaultExecutable,
    IReadOnlyCollection<string> RegisteredExecutables);

/// <summary>
/// Resolves the browser to use from live system state: a browser the user
/// opened, otherwise the Windows default browser, otherwise the shell default.
/// Browser executables come from Windows URL associations rather than a
/// hard-coded product list.
/// </summary>
public static class BrowserDiscovery
{
    private const long CacheMs = 30000;
    private static readonly object Gate = new();
    private static string _remembered = "";
    private static long _registeredTick;
    private static string[] _registered = Array.Empty<string>();
    private static long _defaultTick;
    private static string? _defaultExe;

    public static void RememberOpenedExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return;
        string full;
        try { full = Path.GetFullPath(executablePath.Trim().Trim('"')); }
        catch { return; }
        if (!File.Exists(full)) return;
        if (!IsRegisteredBrowserExecutable(full)) return;
        lock (Gate) { _remembered = full; }
    }

    internal static string RememberedExecutableForTests
    {
        get { lock (Gate) return _remembered; }
        set { lock (Gate) _remembered = value ?? string.Empty; }
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _remembered = "";
            _registeredTick = 0;
            _registered = Array.Empty<string>();
            _defaultTick = 0;
            _defaultExe = null;
        }
    }

    public static BrowserTarget? ResolveTarget()
    {
        try
        {
            var registered = GetRegisteredBrowserExecutables();
            var registeredSet = new HashSet<string>(registered.Select(PathKey), StringComparer.Ordinal);
            var configuredEnv = Environment.GetEnvironmentVariable("VOXCLICK_BROWSER_PATH");
            string? configured = null;
            if (!string.IsNullOrWhiteSpace(configuredEnv) && File.Exists(configuredEnv))
            {
                configured = configuredEnv;
                registeredSet.Add(PathKey(configured));
            }

            var scan = ScanRunningBrowsers(registeredSet);
            string remembered;
            lock (Gate) { remembered = _remembered; }
            var input = new BrowserSelectionInput(
                ConfiguredExecutable: configured,
                ForegroundExecutable: scan.Foreground,
                RememberedExecutable: remembered,
                OpenBrowserExecutables: scan.Open,
                RunningExecutables: scan.Running,
                DefaultExecutable: GetDefaultBrowserExecutable(),
                RegisteredExecutables: registered);
            return SelectTarget(input);
        }
        catch
        {
            return null;
        }
    }

    internal static BrowserTarget? SelectTarget(BrowserSelectionInput? input)
    {
        if (input == null) return null;
        var registered = new HashSet<string>(
            (input.RegisteredExecutables ?? Array.Empty<string>()).Select(PathKey),
            StringComparer.Ordinal);
        var running = new HashSet<string>(
            (input.RunningExecutables ?? Array.Empty<string>()).Select(PathKey),
            StringComparer.Ordinal);

        static string? Full(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.GetFullPath(path.Trim().Trim('"')); }
            catch { return null; }
        }

        BrowserTarget? Make(string? path, BrowserSelectionSource source, bool allowUnregistered = false)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var full = Full(path);
            if (full == null) return null;
            var key = PathKey(full);
            if (!allowUnregistered && !registered.Contains(key)) return null;
            return new BrowserTarget(full, running.Contains(key), source);
        }

        var target = Make(input.ConfiguredExecutable, BrowserSelectionSource.Configured, allowUnregistered: true);
        if (target != null) return target;

        target = Make(input.ForegroundExecutable, BrowserSelectionSource.Foreground);
        if (target != null) return target;

        if (!string.IsNullOrWhiteSpace(input.RememberedExecutable) &&
            running.Contains(PathKey(input.RememberedExecutable)))
        {
            target = Make(input.RememberedExecutable, BrowserSelectionSource.UserOpened);
            if (target != null) return target;
        }

        foreach (var exe in input.OpenBrowserExecutables ?? Array.Empty<string>())
        {
            target = Make(exe, BrowserSelectionSource.Running);
            if (target != null) return target;
        }

        target = Make(input.RememberedExecutable, BrowserSelectionSource.UserOpened);
        if (target != null) return target;

        return Make(input.DefaultExecutable, BrowserSelectionSource.Default);
    }

    public static BrowserResult OpenUrl(string? url, CancellationToken token = default)
    {
        if (token.IsCancellationRequested) throw new OperationCanceledException(token);
        if (!BrowserUrlPolicy.TryNormalizeHttpUrl(url, out var normalized))
        {
            return BrowserResult.Fail("invalid or unsafe URL", BrowserFailureKind.InvalidUrl);
        }

        var host = new Uri(normalized).Host;
        var target = ResolveTarget();
        if (target != null && File.Exists(target.ExecutablePath))
        {
            try
            {
                var psi = new ProcessStartInfo(target.ExecutablePath)
                {
                    UseShellExecute = false,
                };
                var dir = Path.GetDirectoryName(target.ExecutablePath);
                if (!string.IsNullOrWhiteSpace(dir)) psi.WorkingDirectory = dir;
                psi.ArgumentList.Add(normalized);
                Process.Start(psi);
                RememberOpenedExecutable(target.ExecutablePath);
                StartupLog.Note(
                    "browser",
                    $"opened host={host} via={target.Source.ToString().ToLowerInvariant()} browser={Path.GetFileName(target.ExecutablePath)}");
                return BrowserResult.Ok("opened", host);
            }
            catch (Exception ex)
            {
                try { StartupLog.Note("browser", $"direct open failed via={target.Source.ToString().ToLowerInvariant()}: {ex.GetType().Name}"); } catch { }
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(normalized) { UseShellExecute = true });
            StartupLog.Note("browser", $"opened host={host} via=system-default");
            return BrowserResult.Ok("opened", host);
        }
        catch (Exception ex)
        {
            StartupLog.Write("browser open", ex);
            return BrowserResult.Fail("could not open browser", BrowserFailureKind.Failed);
        }
    }

    private static readonly string[] CdpEngineExecutables =
    {
        "chrome.exe", "msedge.exe", "brave.exe", "vivaldi.exe", "opera.exe",
        "chromium.exe", "thorium.exe", "yandex.exe", "iron.exe",
    };

    /// <summary>
    /// True when the executable is a Chromium-family browser that understands
    /// --remote-debugging-port. Capability check only; no per-product paths.
    /// </summary>
    public static bool SupportsCdp(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;
        try
        {
            var name = Path.GetFileName(executablePath.Trim().Trim('"'));
            return CdpEngineExecutables.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static readonly Regex ProcessSuffix = new(
        @"\(([A-Za-z0-9_.\- ]+)\)\s*$", RegexOptions.Compiled);

    /// <summary>True when a window title ("Page - Browser (msedge)") belongs to a browser process.</summary>
    public static bool IsBrowserWindow(string? windowTitle)
    {
        var title = (windowTitle ?? string.Empty).Trim();
        if (title.Length == 0) return false;
        var m = ProcessSuffix.Match(title);
        if (!m.Success) return false;
        return IsBrowserProcessName(m.Groups[1].Value);
    }

    public static bool IsBrowserProcessName(string? processName)
    {
        var name = (processName ?? string.Empty).Trim().ToLowerInvariant();
        if (name.Length == 0) return false;
        if (!name.EndsWith(".exe", StringComparison.Ordinal)) name += ".exe";
        if (SupportsCdp(name)) return true;
        if (name is "firefox.exe" or "iexplore.exe" or "opera.exe") return true;
        try
        {
            return GetRegisteredBrowserExecutables().Any(exe =>
                string.Equals(Path.GetFileName(exe), name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public static string DebugProfileDirectory()
    {
        var env = Environment.GetEnvironmentVariable("VOXCLICK_BROWSER_PROFILE_DIR");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        return Path.Combine(AppPaths.DataDirectory, "browser-profile");
    }

    /// <summary>
    /// Launches a CDP-capable browser with a dedicated profile and the given
    /// loopback debug port. Returns false when no Chromium-family browser is
    /// resolvable so callers can fall back to the universal GUI path.
    /// </summary>
    public static bool TryLaunchForDebugging(int port, CancellationToken token = default)
    {
        if (port is < 1 or > 65535) return false;
        token.ThrowIfCancellationRequested();
        string? exe = null;
        try
        {
            var target = ResolveTarget();
            if (target != null && SupportsCdp(target.ExecutablePath) && File.Exists(target.ExecutablePath))
            {
                exe = target.ExecutablePath;
            }
            if (exe == null)
            {
                exe = GetRegisteredBrowserExecutables()
                    .FirstOrDefault(e => SupportsCdp(e) && File.Exists(e));
            }
        }
        catch
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return false;

        try
        {
            var profile = DebugProfileDirectory();
            Directory.CreateDirectory(profile);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
            };
            var dir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrWhiteSpace(dir)) psi.WorkingDirectory = dir;
            psi.ArgumentList.Add($"--remote-debugging-port={port}");
            psi.ArgumentList.Add($"--user-data-dir={profile}");
            psi.ArgumentList.Add("--no-first-run");
            psi.ArgumentList.Add("--no-default-browser-check");
            Process.Start(psi);
            RememberOpenedExecutable(exe);
            StartupLog.Note("browser", $"launched for DOM debugging port={port} browser={Path.GetFileName(exe)}");
            return true;
        }
        catch (Exception ex)
        {
            try { StartupLog.Note("browser", $"debug launch failed: {ex.GetType().Name}"); } catch { }
            return false;
        }
    }

    internal static string? ParseExecutableFromCommand(string? command)
    {
        var raw = Environment.ExpandEnvironmentVariables((command ?? string.Empty).Trim());
        if (raw.Length == 0) return null;

        string candidate;
        if (raw[0] == '"')
        {
            var end = raw.IndexOf('"', 1);
            if (end <= 1) return null;
            candidate = raw.Substring(1, end - 1);
        }
        else
        {
            var exeIndex = raw.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            candidate = exeIndex >= 0
                ? raw.Substring(0, exeIndex + 4)
                : raw.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[0];
        }

        candidate = candidate.Trim().Trim('"');
        if (candidate.Length == 0) return null;
        try { return Path.GetFullPath(candidate); }
        catch { return null; }
    }

    internal static IReadOnlyList<string> GetRegisteredBrowserExecutables()
    {
        lock (Gate)
        {
            if (_registered.Length > 0 && Environment.TickCount64 - _registeredTick < CacheMs)
            {
                return _registered;
            }
        }

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddExe(string? exe)
        {
            if (string.IsNullOrWhiteSpace(exe)) return;
            try
            {
                var full = Path.GetFullPath(exe);
                if (File.Exists(full)) found.Add(full);
            }
            catch { }
        }

        AddExe(ReadDefaultBrowserExecutable());
        CollectCapabilities(Registry.LocalMachine, @"SOFTWARE\RegisteredApplications", addExe: AddExe);
        CollectCapabilities(Registry.CurrentUser, @"Software\RegisteredApplications", addExe: AddExe);
        CollectStartMenuInternet(Registry.LocalMachine, @"SOFTWARE\Clients\StartMenuInternet", AddExe);
        CollectStartMenuInternet(Registry.CurrentUser, @"Software\Clients\StartMenuInternet", AddExe);

        var result = found.ToArray();
        lock (Gate)
        {
            _registered = result;
            _registeredTick = Environment.TickCount64;
        }
        return result;
    }

    private static void CollectCapabilities(RegistryKey root, string appsPath, Action<string?> addExe)
    {
        try
        {
            using var apps = root.OpenSubKey(appsPath);
            if (apps == null) return;
            foreach (var name in apps.GetValueNames())
            {
                if (apps.GetValue(name) is not string capabilitiesPath || string.IsNullOrWhiteSpace(capabilitiesPath)) continue;
                using var capabilities = root.OpenSubKey(capabilitiesPath) ?? root.OpenSubKey(@"SOFTWARE\" + capabilitiesPath);
                if (capabilities == null) continue;
                CollectUrlAssociations(capabilities, addExe);
            }
        }
        catch { }
    }

    private static void CollectStartMenuInternet(RegistryKey root, string path, Action<string?> addExe)
    {
        try
        {
            using var clients = root.OpenSubKey(path);
            if (clients == null) return;
            foreach (var name in clients.GetSubKeyNames())
            {
                using var client = clients.OpenSubKey(name);
                if (client == null) continue;
                var before = new List<string>();
                using (var capabilities = client.OpenSubKey("Capabilities"))
                {
                    if (capabilities != null) CollectUrlAssociations(capabilities, s => before.Add(s ?? ""));
                }
                foreach (var exe in before) addExe(exe);
                if (before.Count > 0) continue;
                try
                {
                    using var command = client.OpenSubKey(@"shell\open\command");
                    if (command?.GetValue(null) is string raw)
                    {
                        addExe(ParseExecutableFromCommand(raw));
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private static void CollectUrlAssociations(RegistryKey capabilities, Action<string?> addExe)
    {
        try
        {
            using var assoc = capabilities.OpenSubKey("URLAssociations");
            if (assoc == null) return;
            foreach (var scheme in new[] { "http", "https" })
            {
                if (assoc.GetValue(scheme) is string progId && !string.IsNullOrWhiteSpace(progId))
                {
                    addExe(ResolveProgIdExecutable(progId));
                }
            }
        }
        catch { }
    }

    private static string? ResolveProgIdExecutable(string? progId)
    {
        if (string.IsNullOrWhiteSpace(progId)) return null;
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(progId.Trim() + @"\shell\open\command");
            return ParseExecutableFromCommand(key?.GetValue(null) as string);
        }
        catch
        {
            return null;
        }
    }

    private static string? GetDefaultBrowserExecutable()
    {
        lock (Gate)
        {
            if (Environment.TickCount64 - _defaultTick < CacheMs && _defaultTick != 0)
            {
                return _defaultExe;
            }
        }

        var resolved = ReadDefaultBrowserExecutable();
        lock (Gate)
        {
            _defaultExe = resolved;
            _defaultTick = Environment.TickCount64;
        }
        return resolved;
    }

    private static string? ReadDefaultBrowserExecutable()
    {
        foreach (var scheme in new[] { "http", "https" })
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    $@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{scheme}\UserChoice");
                var progId = (key?.GetValue("ProgId") as string ?? string.Empty).Trim();
                if (progId.Length == 0) continue;
                var exe = ResolveProgIdExecutable(progId);
                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe)) return Path.GetFullPath(exe);
            }
            catch { }
        }

        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"http\shell\open\command");
            var exe = ParseExecutableFromCommand(key?.GetValue(null) as string);
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe)) return Path.GetFullPath(exe);
        }
        catch { }
        return null;
    }

    private static bool IsRegisteredBrowserExecutable(string path)
    {
        var key = PathKey(path);
        if (key.Length == 0) return false;
        foreach (var exe in GetRegisteredBrowserExecutables())
        {
            if (string.Equals(PathKey(exe), key, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private sealed record RunningBrowserScan(string? Foreground, List<string> Open, List<string> Running);

    private static RunningBrowserScan ScanRunningBrowsers(HashSet<string> registered)
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new List<(long Started, string Path)>();
        var pidPaths = new Dictionary<uint, string>();
        string? foreground = null;

        var foregroundPid = GetForegroundProcessId();
        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    string path;
                    try
                    {
                        var file = process.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(file)) continue;
                        path = Path.GetFullPath(file);
                    }
                    catch
                    {
                        continue;
                    }

                    if (!registered.Contains(PathKey(path))) continue;
                    all.Add(path);
                    pidPaths[(uint)process.Id] = path;

                    if (foregroundPid != 0 && (uint)process.Id == foregroundPid)
                    {
                        foreground = path;
                    }

                    var hasWindow = false;
                    try { hasWindow = process.MainWindowHandle != IntPtr.Zero; } catch { }
                    if (!hasWindow) continue;
                    long started = 0;
                    try { started = process.StartTime.ToUniversalTime().Ticks; } catch { }
                    open.Add((started, path));
                }
            }
        }
        catch { }

        var ordered = new List<string>();
        var topmost = GetTopmostBrowserWindowExecutable(pidPaths, registered);
        if (topmost != null) ordered.Add(topmost);
        ordered.AddRange(open
            .OrderByDescending(item => item.Started)
            .Select(item => item.Path));
        var distinct = ordered.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new RunningBrowserScan(foreground, distinct, all.ToList());
    }

    private static string? GetTopmostBrowserWindowExecutable(
        Dictionary<uint, string> pidPaths,
        HashSet<string> registered)
    {
        if (pidPaths.Count == 0) return null;
        string? found = null;
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                if (GetWindow(hwnd, GwOwner) != IntPtr.Zero) return true;
                if (GetWindowTextLength(hwnd) <= 0) return true;
                if (!GetWindowRect(hwnd, out var rect)) return true;
                if (rect.Right - rect.Left <= 0 || rect.Bottom - rect.Top <= 0) return true;
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pidPaths.TryGetValue(pid, out var path) && registered.Contains(PathKey(path)))
                {
                    found = path;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return found;
    }

    private static uint GetForegroundProcessId()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out var pid);
            return pid;
        }
        catch
        {
            return 0;
        }
    }

    internal static string PathKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try { return Path.GetFullPath(path.Trim().Trim('"')).ToLowerInvariant(); }
        catch { return path.Trim().Trim('"').ToLowerInvariant(); }
    }

    private const int GwOwner = 4;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out WindowRect lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, int uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
