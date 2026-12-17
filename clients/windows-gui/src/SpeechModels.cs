using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace Freefall.Windows;

/// <summary>
/// The on-device speech models (<c>freefall speech-model</c>): status, download
/// and removal. The models live on this PC and need no API key.
/// </summary>
public static class SpeechModels
{
    public static readonly IReadOnlyList<(string Spec, string Label, string Detail)> Catalog =
    [
        ("parakeet:v3", "Parakeet v3", "670 MB · 25 languages"),
        ("canary:180m-flash", "Canary 180M Flash", "580 MB · EN/FR/DE/ES"),
        ("whisper:small", "Whisper Small", "250 MB · 99 languages"),
        ("whisper:turbo", "Whisper Turbo", "1.1 GB · 99 languages")
    ];

    public sealed record Status(bool PythonSupported, bool Runtime, IReadOnlyDictionary<string, string> Models, string? Error);

    public static async Task<Status?> StatusAsync()
    {
        var result = await BrainCli.RunAsync("speech-model", "status", "--json");
        if (result == null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(result.Stdout);
            var root = doc.RootElement;
            var models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("models", out var map) && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var item in map.EnumerateObject())
                {
                    if (item.Value.ValueKind == JsonValueKind.String)
                    {
                        models[item.Name] = item.Value.GetString() ?? "missing";
                    }
                }
            }

            return new Status(
                root.TryGetProperty("python_supported", out var py) && py.ValueKind == JsonValueKind.True,
                root.TryGetProperty("runtime", out var rt) && rt.ValueKind == JsonValueKind.True,
                models,
                root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String ? err.GetString() : null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static async Task<(bool Ok, string Message)> InstallAsync(string spec)
    {
        var result = await BrainCli.RunAsync("speech-model", "install", spec);
        if (result == null)
        {
            return (false, "No Python that can run the brain was found.");
        }

        return Interpret(result);
    }

    public static async Task<(bool Ok, string Message)> RemoveAsync(string spec)
    {
        var result = await BrainCli.RunAsync("speech-model", "remove", spec);
        if (result == null)
        {
            return (false, "No Python that can run the brain was found.");
        }

        return Interpret(result);
    }

    private static (bool Ok, string Message) Interpret(BrainCli.Result result)
    {
        // The CLI prints progress lines then "ready" (install) or "missing"
        // (remove), or "error <why>".
        string? error = null;
        var ready = false;
        foreach (var raw in result.Stdout.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("error ", StringComparison.Ordinal))
            {
                error = line[6..].Trim();
            }
            else if (line == "ready")
            {
                ready = true;
            }
        }

        if (error != null)
        {
            return (false, error);
        }

        if (result.ExitCode == 0 && (ready || result.Stdout.Contains("missing", StringComparison.Ordinal)))
        {
            return (true, ready ? "Model downloaded and ready." : "Model removed.");
        }

        var stderr = result.Stderr.Trim();
        return (false, stderr.Length > 0 ? stderr : "The speech model command failed.");
    }
}
