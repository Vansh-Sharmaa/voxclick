using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Supervises the local speech sidecar (127.0.0.1:8178) so VoxClick's
/// whisper-local speech-to-text path works offline. Faster-whisper models run
/// under the Python runtime in AppData\VoxClick\whisper-venv; Parakeet and
/// Canary run through onnx-asr under AppData\VoxClick\onnx-venv.
/// </summary>
internal static class LocalWhisperServer
{
    private const string DefaultHealthUrl = "http://127.0.0.1:8178/v1/models";

    private static readonly object Gate = new();
    private static readonly HttpClient HealthHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static Process? _process;
    private static Task<bool>? _startTask;
    private static CancellationTokenSource? _startCts;
    private static volatile bool _stopping;
    private static volatile string _configuredModel = NormalizeModel(
        Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_MODEL_NAME"));

    public static bool IsRuntimeInstalled(string? model) =>
        !UsesExternalServer && ScriptPath() != null && File.Exists(PythonPathFor(model));

    public static bool IsInstalled => IsRuntimeInstalled(ActiveModel);

    public static bool UsesExternalServer =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_URL"));

    public static bool IsOnnxModel(string? model)
    {
        var normalized = NormalizeModel(model);
        return normalized.StartsWith("parakeet:", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("canary:", StringComparison.OrdinalIgnoreCase);
    }

    public static string ActiveModel
    {
        get
        {
            var fromEnv = Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_MODEL_NAME");
            return string.IsNullOrWhiteSpace(fromEnv) ? _configuredModel : NormalizeModel(fromEnv);
        }
    }

    public static string ModelDirectory
    {
        get
        {
            var modelDir = Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_MODEL_DIR");
            if (string.IsNullOrWhiteSpace(modelDir))
            {
                modelDir = Path.Combine(AppPaths.DataDirectory, "whisper-models");
            }
            return modelDir;
        }
    }

    public static string OnnxModelDirectory
    {
        get
        {
            var modelDir = Environment.GetEnvironmentVariable("VOXCLICK_ONNX_MODEL_DIR");
            if (string.IsNullOrWhiteSpace(modelDir))
            {
                modelDir = Path.Combine(AppPaths.DataDirectory, "models");
            }
            return modelDir;
        }
    }

    public static string ModelDirectoryFor(string? model) =>
        IsOnnxModel(model) ? OnnxModelDirectory : ModelDirectory;

    public static string PythonExecutable => PythonPathFor(ActiveModel);

    public static string PythonExecutableFor(string? model) => PythonPathFor(model);

    public static string? ServerScriptPath => ScriptPath();

    public static string NormalizeModel(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "small";
        var lower = trimmed.ToLowerInvariant();
        if (lower.StartsWith("whisper:", StringComparison.Ordinal))
        {
            lower = lower["whisper:".Length..];
        }
        if (lower.StartsWith("faster-whisper-", StringComparison.Ordinal))
        {
            lower = lower["faster-whisper-".Length..];
        }
        if (lower == "turbo") return "large-v3-turbo";
        return trimmed.Contains('/') ? trimmed : lower;
    }

    public static void ConfigureModel(string? model) => _configuredModel = NormalizeModel(model);

    public static async Task<bool> SwitchModelAsync(string model, CancellationToken token = default)
    {
        ConfigureModel(model);
        lock (Gate)
        {
            _stopping = false;
            _startCts?.Cancel();
            _startCts?.Dispose();
            _startCts = null;
            _startTask = null;
        }
        StopProcess();
        return await EnsureStartedAsync(token).ConfigureAwait(false);
    }

    private static string PythonPathFor(string? model)
    {
        if (IsOnnxModel(model))
        {
            var configuredOnnx = Environment.GetEnvironmentVariable("VOXCLICK_ONNX_PYTHON");
            if (!string.IsNullOrWhiteSpace(configuredOnnx) && File.Exists(configuredOnnx)) return configuredOnnx;
            return Path.Combine(AppPaths.DataDirectory, "onnx-venv", "Scripts", "python.exe");
        }
        var configured = Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_PYTHON");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        return Path.Combine(AppPaths.DataDirectory, "whisper-venv", "Scripts", "python.exe");
    }

    private static string? ScriptPath()
    {
        var configured = Environment.GetEnvironmentVariable("VOXCLICK_WHISPER_SERVER_SCRIPT");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;

        var direct = Path.Combine(AppContext.BaseDirectory, "local_whisper_server.py");
        if (File.Exists(direct)) return direct;

        // Running from the repo's bin\Release\... folder: locate the script in
        // the repo's scripts directory while walking up to the repo root.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "scripts", "local_whisper_server.py");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static async Task<bool> IsHealthyAsync(int timeoutMs = 500, CancellationToken token = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeoutMs);
            using var request = new HttpRequestMessage(HttpMethod.Get, DefaultHealthUrl);
            using var response = await HealthHttp.SendAsync(request, cts.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public static Task<bool> EnsureStartedAsync(CancellationToken token = default)
    {
        if (_stopping || !IsInstalled) return Task.FromResult(false);
        lock (Gate)
        {
            if (_startTask is { IsCompleted: false }) return _startTask;
            _startCts?.Cancel();
            _startCts?.Dispose();
            _startCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            _startTask = StartCoreAsync(_startCts.Token);
            return _startTask;
        }
    }

    private static async Task<bool> StartCoreAsync(CancellationToken token)
    {
        try
        {
            var modelName = ActiveModel;
            if (await IsHealthyAsync(600, token).ConfigureAwait(false))
            {
                var runningModel = await GetRunningModelAsync(600, token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(runningModel) ||
                    string.Equals(NormalizeModel(runningModel), NormalizeModel(modelName), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                StartupLog.Note("local whisper", $"running model={runningModel} active={modelName}; restarting");
                await StopRunningServerAsync(token).ConfigureAwait(false);
            }

            var python = PythonPathFor(modelName);
            var script = ScriptPath();
            if (script == null || !File.Exists(python)) return false;

            // Two attempts: right after a model switch the old sidecar may still
            // be closing its socket, so the first spawn can lose the bind race
            // and exit within a few hundred milliseconds.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                Process process;
                lock (Gate)
                {
                    if (_stopping) return false;
                    if (_process is { HasExited: false })
                    {
                        process = _process;
                    }
                    else
                    {
                        var modelDir = ModelDirectoryFor(modelName);
                        Directory.CreateDirectory(modelDir);

                        var info = new ProcessStartInfo
                        {
                            FileName = python,
                            WorkingDirectory = Path.GetDirectoryName(script) ?? AppContext.BaseDirectory,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                        };
                        info.ArgumentList.Add("-u");
                        info.ArgumentList.Add(script);
                        info.ArgumentList.Add("--host");
                        info.ArgumentList.Add("127.0.0.1");
                        info.ArgumentList.Add("--port");
                        info.ArgumentList.Add("8178");
                        info.ArgumentList.Add("--model");
                        info.ArgumentList.Add(modelName);
                        info.ArgumentList.Add("--model-dir");
                        info.ArgumentList.Add(modelDir);
                        info.Environment["PYTHONUNBUFFERED"] = "1";
                        info.Environment["PYTHONIOENCODING"] = "utf-8";
                        info.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
                        info.Environment["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1";

                        process = new Process { StartInfo = info, EnableRaisingEvents = true };
                        process.OutputDataReceived += (_, e) =>
                        {
                            if (!string.IsNullOrWhiteSpace(e.Data)) StartupLog.Note("local whisper", e.Data);
                        };
                        process.ErrorDataReceived += (_, e) =>
                        {
                            if (!string.IsNullOrWhiteSpace(e.Data)) StartupLog.Note("local whisper", e.Data);
                        };
                        process.Exited += (_, _) =>
                        {
                            StartupLog.Note("local whisper", $"process exited code={SafeExitCode(process)}");
                            lock (Gate)
                            {
                                if (ReferenceEquals(_process, process)) _process = null;
                            }
                        };
                        StartupLog.Note("local whisper", $"starting model={modelName} dir='{modelDir}'");
                        try
                        {
                            process.Start();
                            process.BeginOutputReadLine();
                            process.BeginErrorReadLine();
                        }
                        catch (Exception ex)
                        {
                            StartupLog.Write("local whisper start failed", ex);
                            try { process.Dispose(); } catch { }
                            return false;
                        }
                        _process = process;
                    }
                }

                // Wait for model load (first run may also download it).
                var deadline = Environment.TickCount64 + 120_000;
                while (!token.IsCancellationRequested && Environment.TickCount64 < deadline)
                {
                    if (await IsHealthyAsync(400, token).ConfigureAwait(false)) return true;
                    if (process.HasExited) break;
                    await Task.Delay(300, token).ConfigureAwait(false);
                }
                if (token.IsCancellationRequested) return false;
                if (!process.HasExited) return false;
                if (attempt == 0)
                {
                    StartupLog.Note("local whisper",
                        $"sidecar exited before becoming healthy code={SafeExitCode(process)}; retrying once");
                    await Task.Delay(400, token).ConfigureAwait(false);
                }
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            StartupLog.Write("local whisper ensure failed", ex);
            return false;
        }
    }

    private static async Task<string?> GetRunningModelAsync(int timeoutMs, CancellationToken token)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeoutMs);
            using var response = await HealthHttp.GetAsync(DefaultHealthUrl, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.ValueKind == JsonValueKind.Array &&
                data.GetArrayLength() > 0 &&
                data[0].TryGetProperty("id", out var id) &&
                id.ValueKind == JsonValueKind.String)
            {
                return id.GetString();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Older sidecars or a foreign process on the port.
        }
        return null;
    }

    private static async Task StopRunningServerAsync(CancellationToken token)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(1000);
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:8178/v1/shutdown");
            using var response = await HealthHttp.SendAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // The server may already be gone.
        }

        var deadline = Environment.TickCount64 + 3000;
        while (!token.IsCancellationRequested && Environment.TickCount64 < deadline)
        {
            if (!await IsHealthyAsync(300, token).ConfigureAwait(false)) return;
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }

    public static void Stop()
    {
        _stopping = true;
        lock (Gate)
        {
            _startCts?.Cancel();
            _startCts?.Dispose();
            _startCts = null;
            _startTask = null;
        }
        StopProcess();
    }

    private static int SafeExitCode(Process process)
    {
        try { return process.ExitCode; }
        catch { return -1; }
    }

    private static void StopProcess()
    {
        Process? process;
        lock (Gate)
        {
            process = _process;
            _process = null;
        }
        if (process == null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(1500);
            }
        }
        catch
        {
            // The sidecar may have already exited.
        }
        finally
        {
            try { process.Dispose(); } catch { }
        }
    }
}
