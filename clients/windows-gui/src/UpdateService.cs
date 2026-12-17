using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Freefall.Windows;

/// <summary>
/// The signed updater, through the brain's own <c>freefall update</c> command.
/// A check is one GET to GitHub; a download verifies the Ed25519-signed manifest
/// and the installer's SHA-256 before the file is kept. Nothing here trusts a
/// release that the brain's shipped update keys did not sign.
/// </summary>
public static class UpdateService
{
    public sealed record CheckResult(
        bool Available,
        string Status,
        string? Version,
        string? Current,
        string? NotesUrl,
        string? ReleasesUrl,
        string? Message)
    {
        public bool IsError => Status is "error" or "no_key";
    }

    public sealed record DownloadResult(bool Ok, string? Path, string Message);

    public static async Task<CheckResult> CheckAsync()
    {
        var result = await BrainCli.RunAsync("update", "check", "--json");
        if (result == null)
        {
            return new CheckResult(false, "error", null, null, null, null, "No Python that can run the brain was found.");
        }

        try
        {
            using var doc = JsonDocument.Parse(result.Stdout);
            var root = doc.RootElement;
            var status = JsonString(root, "status") ?? "error";
            return new CheckResult(
                status == "available",
                status,
                JsonString(root, "version"),
                JsonString(root, "current"),
                JsonString(root, "notes_url"),
                JsonString(root, "releases_url"),
                JsonString(root, "error") ?? JsonString(root, "message"));
        }
        catch (Exception)
        {
            var message = result.Stderr.Trim();
            if (message.Length == 0)
            {
                message = result.ExitCode == 0 ? "The updater returned no answer." : "The update check failed.";
            }
            return new CheckResult(false, "error", null, null, null, null, message);
        }
    }

    public static async Task<DownloadResult> DownloadAsync()
    {
        var target = Path.Combine(AppPaths.DataDirectory, "updates");
        try
        {
            Directory.CreateDirectory(target);
        }
        catch (Exception ex)
        {
            return new DownloadResult(false, null, $"Could not create the updates folder: {ex.Message}");
        }

        var result = await BrainCli.RunAsync("update", "download", "--to", target, "--json");
        if (result == null)
        {
            return new DownloadResult(false, null, "No Python that can run the brain was found.");
        }

        try
        {
            using var doc = JsonDocument.Parse(result.Stdout);
            var root = doc.RootElement;
            var status = JsonString(root, "status");
            if (status == "downloaded" && JsonString(root, "path") is { Length: > 0 } path)
            {
                return new DownloadResult(true, path, $"Downloaded and verified VoxClick {JsonString(root, "version")}.");
            }

            return new DownloadResult(false, null, JsonString(root, "error") ?? "The update could not be downloaded.");
        }
        catch (Exception)
        {
            var message = result.Stderr.Trim();
            if (message.Length == 0)
            {
                message = "The updater returned no answer.";
            }
            return new DownloadResult(false, null, message);
        }
    }

    private static string? JsonString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
