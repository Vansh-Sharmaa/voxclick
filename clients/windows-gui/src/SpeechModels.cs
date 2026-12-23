using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Local speech models used by the on-device speech sidecar: catalog, download,
/// removal and detection of models already present on disk. Parakeet and Canary
/// run through onnx-asr; Whisper models run through faster-whisper. Models stay
/// on this PC and need no API key.
/// </summary>
public static class SpeechModels
{
    public static readonly IReadOnlyList<(string Spec, string Label, string Detail)> Catalog =
    [
        ("parakeet:v3", "Parakeet v3", "~660 MB · 25 languages · fast on CPU"),
        ("canary:180m-flash", "Canary 180M Flash", "~220 MB · English, French, German, Spanish"),
        ("small", "Whisper Small", "~490 MB · recommended · 99 languages"),
        ("base", "Whisper Base", "~145 MB · fast · 99 languages"),
        ("tiny", "Whisper Tiny", "~75 MB · fastest · lower accuracy"),
        ("large-v3-turbo", "Whisper Turbo", "~1.6 GB · most accurate · slower on CPU")
    ];

    private sealed record OnnxModel(string Folder, IReadOnlyList<(string Name, long Size)> Files);

    private static readonly Dictionary<string, OnnxModel> OnnxModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["parakeet:v3"] = new("parakeet-tdt-0.6b-v3-int8",
        [
            ("config.json", 97L),
            ("vocab.txt", 93939L),
            ("decoder_joint-model.int8.onnx", 18202004L),
            ("encoder-model.int8.onnx", 652183999L),
        ]),
        ["canary:180m-flash"] = new("canary-180m-flash-int8",
        [
            ("config.json", 68L),
            ("vocab.txt", 53555L),
            ("decoder-model.int8.onnx", 79520211L),
            ("encoder-model.int8.onnx", 133710896L),
        ]),
    };

    private static readonly Dictionary<string, string> RepoIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tiny"] = "Systran/faster-whisper-tiny",
        ["base"] = "Systran/faster-whisper-base",
        ["small"] = "Systran/faster-whisper-small",
        ["large-v3-turbo"] = "mobiuslabsgmbh/faster-whisper-large-v3-turbo",
    };

    private static readonly Dictionary<string, long> ExpectedBytes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tiny"] = 80L * 1024 * 1024,
        ["base"] = 150L * 1024 * 1024,
        ["small"] = 490L * 1024 * 1024,
        ["large-v3-turbo"] = 1650L * 1024 * 1024,
    };

    public sealed record Status(
        bool Runtime,
        string ActiveModel,
        IReadOnlyDictionary<string, bool> Downloaded,
        string ModelDirectory,
        string? Error);

    public static string LabelFor(string spec)
    {
        var normalized = LocalWhisperServer.NormalizeModel(spec);
        foreach (var item in Catalog)
        {
            if (string.Equals(item.Spec, normalized, StringComparison.OrdinalIgnoreCase)) return item.Label;
        }
        return normalized;
    }

    public static string ActiveModel => LocalWhisperServer.ActiveModel;

    public static Status GetStatus()
    {
        var activeModel = LocalWhisperServer.ActiveModel;
        var runtime = LocalWhisperServer.IsRuntimeInstalled(activeModel);
        var downloaded = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (spec, _, _) in Catalog)
        {
            downloaded[spec] = IsDownloaded(spec);
        }

        string? error = null;
        if (!runtime)
        {
            if (LocalWhisperServer.UsesExternalServer)
            {
                error = "An external Whisper server is configured (VOXCLICK_WHISPER_URL); local model management is off.";
            }
            else if (LocalWhisperServer.IsOnnxModel(activeModel))
            {
                error = @"Parakeet/Canary runtime not found under AppData\VoxClick\onnx-venv.";
            }
            else
            {
                error = @"Local Whisper runtime not found under AppData\VoxClick\whisper-venv.";
            }
        }

        return new Status(
            runtime,
            activeModel,
            downloaded,
            LocalWhisperServer.ModelDirectoryFor(activeModel),
            error);
    }

    public static Task<Status> StatusAsync() => Task.FromResult(GetStatus());

    public static bool IsDownloaded(string spec, string? modelDirectory = null)
    {
        var normalized = LocalWhisperServer.NormalizeModel(spec);
        if (OnnxModels.TryGetValue(normalized, out var onnx))
        {
            var root = modelDirectory ?? LocalWhisperServer.OnnxModelDirectory;
            var folder = Path.Combine(root, onnx.Folder);
            try
            {
                return onnx.Files.All(file =>
                {
                    var info = new FileInfo(Path.Combine(folder, file.Name));
                    return info.Exists && info.Length == file.Size;
                });
            }
            catch
            {
                return false;
            }
        }
        return FindSnapshot(normalized, modelDirectory) != null;
    }

    private static string? FindSnapshot(string spec, string? modelDirectory = null)
    {
        var normalized = LocalWhisperServer.NormalizeModel(spec);
        if (!RepoIds.TryGetValue(normalized, out var repo)) return null;

        var root = modelDirectory ?? LocalWhisperServer.ModelDirectory;
        var snapshots = Path.Combine(root, "models--" + repo.Replace("/", "--"), "snapshots");
        if (!Directory.Exists(snapshots)) return null;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(snapshots))
            {
                if (File.Exists(Path.Combine(dir, "model.bin")) &&
                    File.Exists(Path.Combine(dir, "config.json")))
                {
                    return dir;
                }
            }
        }
        catch
        {
            // A half-written cache directory is treated as not downloaded.
        }
        return null;
    }

    public static async Task<(bool Ok, string Message)> InstallAsync(string spec, Action<double>? progress = null)
    {
        var normalized = LocalWhisperServer.NormalizeModel(spec);
        var label = LabelFor(normalized);
        if (!RepoIds.ContainsKey(normalized) && !OnnxModels.ContainsKey(normalized))
        {
            return (false, $"Unknown speech model '{spec}'.");
        }
        if (!LocalWhisperServer.IsRuntimeInstalled(normalized))
        {
            return (false, LocalWhisperServer.IsOnnxModel(normalized)
                ? "Parakeet/Canary runtime not found under AppData\\VoxClick\\onnx-venv."
                : GetStatus().Error ?? "Local Whisper runtime is not installed.");
        }
        if (IsDownloaded(normalized))
        {
            progress?.Invoke(1);
            return (true, $"{label} is already downloaded.");
        }

        var python = LocalWhisperServer.PythonExecutableFor(normalized);
        var script = LocalWhisperServer.ServerScriptPath;
        if (script == null)
        {
            return (false, "Local Whisper server script was not found.");
        }

        var modelDir = LocalWhisperServer.ModelDirectoryFor(normalized);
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
        info.ArgumentList.Add("--download-only");
        info.ArgumentList.Add("--model");
        info.ArgumentList.Add(normalized);
        info.ArgumentList.Add("--model-dir");
        info.ArgumentList.Add(modelDir);
        info.Environment["PYTHONUNBUFFERED"] = "1";
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        info.Environment["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1";

        var errors = new List<string>();
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) StartupLog.Note("local whisper download", e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            StartupLog.Note("local whisper download", e.Data);
            lock (errors)
            {
                if (errors.Count < 20) errors.Add(e.Data.Trim());
            }
        };

        try
        {
            if (!process.Start())
            {
                return (false, "Could not start the speech model downloader.");
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write("local whisper download start failed", ex);
            return (false, $"Could not start the speech model downloader: {ex.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        progress?.Invoke(0);

        while (!process.HasExited)
        {
            await Task.Delay(300).ConfigureAwait(false);
            progress?.Invoke(EstimateProgress(normalized, modelDir));
        }
        process.WaitForExit();
        progress?.Invoke(1);

        if (process.ExitCode == 0 && IsDownloaded(normalized, modelDir))
        {
            return (true, $"{label} downloaded.");
        }

        string detail;
        lock (errors)
        {
            detail = string.Join(" ", errors.TakeLast(2));
        }
        return (false, detail.Length > 0
            ? $"Download failed: {detail}"
            : $"Download failed (exit code {process.ExitCode}).");
    }

    public static Task<(bool Ok, string Message)> RemoveAsync(string spec)
    {
        var normalized = LocalWhisperServer.NormalizeModel(spec);
        var label = LabelFor(normalized);
        if (!RepoIds.ContainsKey(normalized) && !OnnxModels.ContainsKey(normalized))
        {
            return Task.FromResult((false, $"Unknown speech model '{spec}'."));
        }
        if (string.Equals(normalized, LocalWhisperServer.ActiveModel, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult((false, $"{label} is active. Switch to another model before removing it."));
        }
        if (!IsDownloaded(normalized))
        {
            return Task.FromResult((true, $"{label} is not downloaded."));
        }

        var dir = OnnxModels.TryGetValue(normalized, out var onnx)
            ? Path.Combine(LocalWhisperServer.OnnxModelDirectory, onnx.Folder)
            : Path.Combine(LocalWhisperServer.ModelDirectory, "models--" + RepoIds[normalized].Replace("/", "--"));
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex)
        {
            return Task.FromResult((false, $"Could not remove {label}: {ex.Message}"));
        }
        return Task.FromResult((true, $"{label} removed."));
    }

    private static long DirectoryBytes(string root)
    {
        if (!Directory.Exists(root)) return 0;
        long bytes = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(file).Length; }
                catch { }
            }
        }
        catch
        {
            // A file may vanish while the downloader rotates it into place.
        }
        return bytes;
    }

    private static double EstimateProgress(string spec, string modelDir)
    {
        if (OnnxModels.TryGetValue(spec, out var onnx))
        {
            var expected = onnx.Files.Sum(file => file.Size);
            if (expected <= 0) return 0;
            var bytes = DirectoryBytes(Path.Combine(modelDir, onnx.Folder));
            return Math.Clamp((double)bytes / expected, 0, 0.99);
        }
        if (!RepoIds.TryGetValue(spec, out var repo) ||
            !ExpectedBytes.TryGetValue(spec, out var expectedBytes) ||
            expectedBytes <= 0)
        {
            return 0;
        }

        var whisperRoot = Path.Combine(modelDir, "models--" + repo.Replace("/", "--"));
        return Math.Clamp((double)DirectoryBytes(whisperRoot) / expectedBytes, 0, 0.99);
    }
}
