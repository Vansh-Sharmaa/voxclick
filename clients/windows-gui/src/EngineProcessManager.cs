using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Launches VoxClick-windows.exe --serve as a child process and waits for the
/// handshake file it writes. The engine tries %LOCALAPPDATA%\VoxClick, %TEMP%
/// and finally its own directory; all three are checked here.
/// </summary>
public sealed class EngineProcessManager : IDisposable
{
    private static readonly string[] EngineFileNames = { "voxclick-windows.exe", "voxclick-windows.exe" };
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private const int TailLines = 12;

    private readonly object _lock = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly List<string> _stderrTail = new();
    private readonly EngineJob _job = new();
    private Process? _process;
    private bool _disposed;

    public EngineProcessManager()
    {
        // The child must not outlive the GUI even when the process is killed.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
    }

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _process is { HasExited: false };
            }
        }
    }

    public static string[] HandshakePaths()
    {
        var paths = new List<string>();
        foreach (var root in new[]
                 {
                     Environment.GetEnvironmentVariable("LOCALAPPDATA"),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                 })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            foreach (var appDir in new[] { "VoxClick", "VoxClick" })
            {
                var path = Path.Combine(root, appDir, "engine.json");
                if (!paths.Contains(path))
                {
                    paths.Add(path);
                }
            }
        }

        // The engine falls back to %TEMP%\VoxClick when there is no local app
        // data directory.
        var temp = Path.GetTempPath();
        if (!string.IsNullOrEmpty(temp))
        {
            foreach (var appDir in new[] { "VoxClick", "VoxClick" })
            {
                var path = Path.Combine(temp, appDir, "engine.json");
                if (!paths.Contains(path))
                {
                    paths.Add(path);
                }
            }
        }

        // Last resort in the engine (clients/core/src/serve.rs): a directory
        // that can deny both user-data and temp still lets it write beside its
        // own executable. Check the same place so a handshake is never missed.
        var binary = LocateBinary();
        if (binary != null)
        {
            var besideBinary = Path.Combine(Path.GetDirectoryName(binary) ?? "", "engine.json");
            if (!paths.Contains(besideBinary))
            {
                paths.Add(besideBinary);
            }
        }

        return paths.ToArray();
    }

    /// <summary>
    /// VOXCLICK_ENGINE, then ..\bin next to the GUI exe (the MSI layout), then
    /// clients\target\release and clients\target\debug under the repo root.
    /// </summary>
    public static string? LocateBinary()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("VOXCLICK_ENGINE");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
        {
            return Path.GetFullPath(fromEnvironment);
        }

        var baseDirectory = AppContext.BaseDirectory;
        foreach (var name in EngineFileNames)
        {
            var packaged = Path.GetFullPath(Path.Combine(baseDirectory, "..", "bin", name));
            if (File.Exists(packaged))
            {
                return packaged;
            }
        }

        var repoRoot = FindRepoRoot(baseDirectory);
        if (repoRoot != null)
        {
            foreach (var profile in new[] { "release", "debug" })
            {
                foreach (var name in EngineFileNames)
                {
                    var candidate = Path.Combine(repoRoot, "clients", "target", profile, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }

    private static string? FindRepoRoot(string start)
    {
        var directory = new DirectoryInfo(start);
        while (directory != null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "clients", "windows-gui")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    /// <summary>
    /// Reuses a live child when one is already serving, otherwise starts one
    /// and waits for its handshake file.
    /// </summary>
    public async Task<EngineEndpoint> StartAsync(CancellationToken cancellationToken = default)
    {
        // Only one start at a time: two overlapping reconnects must not spawn
        // two engines and orphan the first one.
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            return await StartCoreAsync(cancellationToken);
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task<EngineEndpoint> StartCoreAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_process is { HasExited: false })
            {
                var running = ReadHandshake(_process.Id);
                if (running != null)
                {
                    return running;
                }
            }
        }

        var binary = LocateBinary()
            ?? throw new FileNotFoundException(
                $"{string.Join(" or ", EngineFileNames)} was not found. Set VOXCLICK_ENGINE to its path, or build it with cargo.");

        // Engines from earlier GUI runs can keep listening after the GUI was
        // killed; they are never reusable because their handshake is dropped.
        StopOtherEngines();

        // A handshake file left by an engine that is gone would make us wait on
        // a port nobody listens on.
        DeleteHandshake();

        var startInfo = new ProcessStartInfo
        {
            FileName = binary,
            Arguments = "--serve",
            WorkingDirectory = Path.GetDirectoryName(binary) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
            {
                Debug.WriteLine($"[engine] {e.Data}");
                StartupLog.Transcript("engine", e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data))
            {
                return;
            }

            Debug.WriteLine($"[engine stderr] {e.Data}");
            StartupLog.Transcript("engine stderr", e.Data);
            lock (_lock)
            {
                _stderrTail.Add(e.Data);
                if (_stderrTail.Count > TailLines)
                {
                    _stderrTail.RemoveAt(0);
                }
            }
        };

        process.Start();
        _job.Add(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        lock (_lock)
        {
            _process = process;
        }

        try
        {
            var deadline = DateTime.UtcNow + StartupTimeout;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (process.HasExited)
                {
                    // HasExited flips before the async ErrorDataReceived callbacks have
                    // necessarily run. Wait for the process to finish flushing those
                    // pipes, otherwise the reason it died is lost and all we can say
                    // is "no output captured" -- which hides the actual failure.
                    try { process.WaitForExit(TimeSpan.FromSeconds(1)); } catch { }
                    await Task.Delay(100, cancellationToken);
                    throw new InvalidOperationException(
                        $"The engine exited with code {process.ExitCode} before it was ready. {StderrTail()}");
                }

                var endpoint = ReadHandshake(process.Id);
                if (endpoint != null)
                {
                    return endpoint;
                }

                await Task.Delay(PollInterval, cancellationToken);
            }

            throw new TimeoutException(
                $"The engine did not write engine.json within {StartupTimeout.TotalSeconds:0} seconds. {StderrTail()}");
        }
        catch
        {
            // A superseded reconnect (cancellation) or a failed start must not
            // leave an orphaned engine running in the background.
            lock (_lock)
            {
                if (ReferenceEquals(_process, process))
                {
                    _process = null;
                }
            }

            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    process.WaitForExit(3000);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
            finally
            {
                process.Dispose();
                DeleteHandshake();
            }

            throw;
        }
    }

    /// <summary>The handshake of the running child, or null when it is not serving.</summary>
    public EngineEndpoint? TryGetHandshake()
    {
        lock (_lock)
        {
            return _process is { HasExited: false } ? ReadHandshake(_process.Id) : null;
        }
    }

    private static EngineEndpoint? ReadHandshake(int expectedPid)
    {
        foreach (var path in HandshakePaths())
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var port = root.TryGetProperty("port", out var portValue) && portValue.TryGetInt32(out var parsedPort)
                    ? parsedPort
                    : 0;
                var token = root.TryGetProperty("token", out var tokenValue) && tokenValue.ValueKind == JsonValueKind.String
                    ? tokenValue.GetString()
                    : null;
                var pid = root.TryGetProperty("pid", out var pidValue) && pidValue.TryGetInt32(out var parsedPid)
                    ? parsedPid
                    : 0;

                if (port <= 0 || string.IsNullOrEmpty(token))
                {
                    continue;
                }

                // Only ever trust a handshake written by the process we started.
                if (pid != expectedPid)
                {
                    continue;
                }

                return new EngineEndpoint(port, token!, pid);
            }
            catch (IOException)
            {
                // Being written; the next poll reads it whole.
            }
            catch (JsonException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    private static void DeleteHandshake()
    {
        foreach (var path in HandshakePaths())
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void StopOtherEngines()
    {
        var keepPid = 0;
        lock (_lock)
        {
            if (_process is { HasExited: false })
            {
                keepPid = _process.Id;
            }
        }

        var name = Path.GetFileNameWithoutExtension(EngineFileNames[0]);
        Process[] engines;
        try
        {
            engines = Process.GetProcessesByName(name);
        }
        catch
        {
            return;
        }

        foreach (var engine in engines)
        {
            try
            {
                if (engine.Id == Environment.ProcessId || engine.Id == keepPid)
                {
                    continue;
                }

                engine.Kill(true);
                engine.WaitForExit(2000);
                StartupLog.Note("engine cleanup", $"stopped stale engine pid {engine.Id}");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
            finally
            {
                engine.Dispose();
            }
        }
    }

    private string StderrTail()
    {
        lock (_lock)
        {
            return _stderrTail.Count == 0 ? "No engine output was captured." : string.Join(" | ", _stderrTail);
        }
    }

    public void Stop()
    {
        Process? process;
        lock (_lock)
        {
            process = _process;
            _process = null;
        }

        if (process == null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                process.WaitForExit(3000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
            // The engine deletes its own handshake on a clean exit; a kill does not.
            DeleteHandshake();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _job.Dispose();
    }

    /// <summary>
    /// A Windows job with KILL_ON_JOB_CLOSE: the engine cannot outlive this
    /// process even when the GUI is killed from Task Manager or crashes.
    /// </summary>
    private sealed class EngineJob : IDisposable
    {
        private const int ExtendedLimitInformationClass = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x2000;

        private IntPtr _handle;

        public EngineJob()
        {
            _handle = CreateJobObject(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero)
            {
                return;
            }

            var info = new JobObjectExtendedLimitInformation
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = JobObjectLimitKillOnJobClose
                }
            };
            if (!SetInformationJobObject(
                    _handle,
                    ExtendedLimitInformationClass,
                    ref info,
                    (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
            {
                StartupLog.Note("engine job", $"SetInformationJobObject failed: {Marshal.GetLastWin32Error()}");
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }

        public void Add(Process process)
        {
            if (_handle == IntPtr.Zero)
            {
                return;
            }

            try
            {
                if (!AssignProcessToJobObject(_handle, process.Handle))
                {
                    StartupLog.Note("engine job", $"AssignProcessToJobObject failed: {Marshal.GetLastWin32Error()}");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                StartupLog.Note("engine job", $"AssignProcessToJobObject failed: {ex.Message}");
            }
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(
            IntPtr job,
            int infoClass,
            ref JobObjectExtendedLimitInformation info,
            uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
