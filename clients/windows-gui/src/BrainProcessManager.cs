using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Starts the Python brain as a child process and waits until it listens.
///
/// What it used to get wrong: the exit handler cleared the process field, so a
/// brain that died at once (wrong Python, missing module, port taken) was never
/// seen as dead and the wait ended in a bare "did not start within 30 seconds"
/// with the brain's own message thrown away. The process is now watched
/// directly and the last lines it printed are part of every failure.
/// </summary>
public sealed class BrainProcessManager : IDisposable
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private const int TailLines = 40;
    private const int MessageLines = 8;

    private readonly object _lock = new();
    private readonly System.Threading.SemaphoreSlim _startGate = new(1, 1);
    private readonly List<string> _output = new();
    private AppState? _state;
    private Process? _brainProcess;
    private bool _disposed = false;

    public void Initialize(AppState state)
    {
        _state = state;
    }

    /// <summary>Returns true when this app started (or already owns) the brain.
    /// False when a brain someone else started answers on the port.</summary>
    public async Task<bool> EnsureRunningAsync()
    {
        if (_state == null) return false;

        await _startGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                if (_brainProcess is { HasExited: false })
                {
                    return true; // Already running
                }
            }

            if (!_state.AutoStartBrain)
            {
                return false; // User will start brain manually
            }

            var (checkHost, checkPort) = BrainEndpoint(_state.BrainUrl);
            if (await CanConnectAsync(checkHost, checkPort))
            {
                if (!await ReplaceStaleBrainAsync())
                {
                    return false; // a brain VoxClick does not own already listens here
                }
            }

            await StartBrainAsync();
            return true;
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// After a crash a brain VoxClick started earlier can still hold the port
    /// with old provider/settings. A real VoxClick brain answers "ping" on its
    /// token-protected control channel; stop that process so the next start
    /// uses the settings currently saved in the app.
    /// </summary>
    private async Task<bool> ReplaceStaleBrainAsync()
    {
        var identity = await BrainControl.PingAsync(_state!.BrainUrl);
        if (identity == null)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(identity.Pid);
            var name = process.ProcessName;
            if (!name.StartsWith("python", StringComparison.OrdinalIgnoreCase))
            {
                StartupLog.Note("brain", $"stale brain pid {identity.Pid} is '{name}', not replacing it");
                return false;
            }

            process.Kill(true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            StartupLog.Note("brain", $"stopped stale brain pid {identity.Pid} to apply current settings");
        }
        catch (Exception ex)
        {
            StartupLog.Note("brain", $"could not replace stale brain pid {identity.Pid}: {ex.Message}");
            return false;
        }

        var (host, port) = BrainEndpoint(_state.BrainUrl);
        for (var i = 0; i < 30; i++)
        {
            if (!await CanConnectAsync(host, port))
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private async Task StartBrainAsync()
    {
        var (host, port) = BrainEndpoint(_state!.BrainUrl);

        // A brain already listening is the one the session will use; a second
        // one would only fight over the port.
        if (await CanConnectAsync(host, port))
        {
            return;
        }

        var runtime = BrainRuntime.Resolve()
            ?? throw new InvalidOperationException(BrainRuntime.NotFoundMessage());

        var psi = new ProcessStartInfo
        {
            FileName = runtime.Python,
            Arguments = runtime.Arguments(host, port, _state.ProviderSpec, _state.VoiceArguments),
            WorkingDirectory = runtime.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        if (runtime.ModuleRoot != null)
        {
            psi.EnvironmentVariables["PYTHONPATH"] = BrainRuntime.PythonPathFor(runtime.ModuleRoot);
        }
        psi.EnvironmentVariables["VOXCLICK_APP_KEYS"] = string.Join(",", _state.KeyAccountsForBrain);
        psi.EnvironmentVariables["VOXCLICK_LITE_MODE"] = _state.LiteMode ? "1" : "0";
        psi.EnvironmentVariables["VOXCLICK_LEARN_SKILLS_AUTO"] = _state.LearnSkillsAuto ? "1" : "0";
        psi.EnvironmentVariables["VOXCLICK_FALLBACK_PROVIDERS"] = _state.FallbackProviders ?? "";
        psi.EnvironmentVariables["VOXCLICK_OFFLINE_PROVIDER"] = _state.OfflineProvider ?? "";
        psi.EnvironmentVariables["VOXCLICK_FAST_MODEL"] = _state.FastModel ?? "";

        // Dynamic endpoint: the brain reads VOXCLICK_<VENDOR>_BASE_URL, so a
        // user pointed Settings at 9Router/a custom server and the brain
        // follows without a second place to configure.
        var endpoint = _state.CurrentModelEndpoint();
        if (!string.IsNullOrWhiteSpace(endpoint.BaseUrl) && !string.IsNullOrWhiteSpace(endpoint.Vendor))
        {
            var envName = "VOXCLICK_" + endpoint.Vendor.ToUpperInvariant().Replace("-", "_") + "_BASE_URL";
            psi.EnvironmentVariables[envName] = endpoint.BaseUrl;
        }

        // Add API keys from Credential Manager
        foreach (var account in _state.KeyAccountsForBrain)
        {
            var key = CredentialManager.Read(account);
            if (!string.IsNullOrEmpty(key))
            {
                psi.EnvironmentVariables[account] = key;
            }
        }

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null) Append(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) Append(e.Data);
        };

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new InvalidOperationException(
                $"The brain could not be started with {runtime.Python}: {ex.Message}", ex);
        }

        lock (_lock)
        {
            _brainProcess = process;
        }

        try
        {
            await WaitForBrainReadyAsync(process, host, port);
        }
        catch
        {
            // A windowed app has no console, so the brain's own words go where
            // the rest of startup trouble goes.
            StartupLog.Transcript("brain output", Tail(TailLines, "\n"));
            throw;
        }
    }

    private async Task WaitForBrainReadyAsync(Process process, string host, int port)
    {
        var deadline = DateTime.UtcNow + ReadyTimeout;

        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"The brain exited with code {process.ExitCode} before it was ready. {Tail(MessageLines, " | ")}");
            }

            if (await CanConnectAsync(host, port))
            {
                return;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The brain did not listen on {host}:{port} within {ReadyTimeout.TotalSeconds:0} seconds. "
            + Tail(MessageLines, " | "));
    }

    /// <summary>The brain speaks WebSocket only, so readiness is the port answering.</summary>
    private static async Task<bool> CanConnectAsync(string host, int port)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(host, port);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static (string Host, int Port) BrainEndpoint(string brainUrl)
    {
        try
        {
            var uri = new Uri(BrainLaunch.SessionUrl(brainUrl));
            return (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : uri.Host, uri.Port);
        }
        catch
        {
            return ("127.0.0.1", ProviderCatalog.BrainPort);
        }
    }

    private void Append(string line)
    {
        StartupLog.Transcript("brain", line);
        lock (_lock)
        {
            _output.Add(line);
            if (_output.Count > TailLines)
            {
                _output.RemoveAt(0);
            }
        }
    }

    /// <summary>The last lines the brain printed, newest last.</summary>
    private string Tail(int lines, string separator)
    {
        lock (_lock)
        {
            if (_output.Count == 0)
            {
                return "The brain printed nothing.";
            }

            var start = Math.Max(0, _output.Count - lines);
            return string.Join(separator, _output.GetRange(start, _output.Count - start));
        }
    }

    public void Stop()
    {
        Process? process;
        lock (_lock)
        {
            process = _brainProcess;
            _brainProcess = null;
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
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _brainProcess is { HasExited: false };
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
