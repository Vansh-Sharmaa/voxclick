using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Runs the brain's own CLI (<c>python -B -m voxclick.cli ...</c>) for settings
/// the brain owns: signed updates and on-device speech models. Uses the same
/// Python and checkout root the brain process uses, so both always agree.
/// </summary>
public static class BrainCli
{
    public sealed record Result(int ExitCode, string Stdout, string Stderr);

    /// <summary>
    /// Provider/endpoint/credential environment the app resolved for its
    /// brain. Set by AppState so short-lived CLI calls (route, job run,
    /// document) follow the same model configuration as the long-running
    /// brain instead of falling back to the config-file default.
    /// </summary>
    public static Func<IReadOnlyDictionary<string, string>>? EnvironmentProvider { get; set; }

    internal static Dictionary<string, string> BuildEnvironment(
        ModelEndpoint endpoint,
        string providerName,
        IEnumerable<string> keyAccounts,
        Func<string, string?> secretFor,
        bool liteMode,
        bool learnSkillsAuto,
        string? fallbackProviders,
        string? offlineProvider,
        string? fastModel)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var accounts = (keyAccounts ?? Array.Empty<string>())
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        env["VOXCLICK_APP_KEYS"] = string.Join(",", accounts);
        env["VOXCLICK_LITE_MODE"] = liteMode ? "1" : "0";
        env["VOXCLICK_LEARN_SKILLS_AUTO"] = learnSkillsAuto ? "1" : "0";
        env["VOXCLICK_FALLBACK_PROVIDERS"] = fallbackProviders ?? "";
        env["VOXCLICK_OFFLINE_PROVIDER"] = offlineProvider ?? "";
        env["VOXCLICK_FAST_MODEL"] = fastModel ?? "";

        foreach (var account in accounts)
        {
            var key = secretFor?.Invoke(account);
            if (!string.IsNullOrEmpty(key))
            {
                env[account] = key;
            }
        }

        var vendor = (endpoint.Vendor ?? "").Trim().ToLowerInvariant();
        if (vendor.Length > 0)
        {
            var vendorEnv = vendor.ToUpperInvariant().Replace("-", "_");
            if (!string.IsNullOrWhiteSpace(endpoint.BaseUrl))
            {
                env["VOXCLICK_" + vendorEnv + "_BASE_URL"] = endpoint.BaseUrl.Trim();
            }
            var model = (endpoint.Model ?? "").Trim();
            if (model.Length > 0)
            {
                env["VOXCLICK_PROVIDER"] = $"{vendor}:{model}";
            }
            if (!string.IsNullOrWhiteSpace(endpoint.ApiKey))
            {
                var keyAccount = BrainLaunch.ProviderForName(providerName)?.KeyAccount;
                if (string.IsNullOrWhiteSpace(keyAccount))
                {
                    keyAccount = vendorEnv + "_API_KEY";
                }
                env[keyAccount] = endpoint.ApiKey.Trim();
            }
        }

        return env;
    }

    internal static void ApplyEnvironment(System.Collections.Specialized.StringDictionary target, IReadOnlyDictionary<string, string>? extra)
    {
        if (extra == null) return;
        foreach (var pair in extra)
        {
            if (string.IsNullOrWhiteSpace(pair.Key)) continue;
            target[pair.Key] = pair.Value ?? "";
        }
    }

    internal static ProcessStartInfo? CreateStartInfo(string[] args)
    {
        var runtime = BrainRuntime.Resolve();
        if (runtime == null)
        {
            return null;
        }

        var psi = new ProcessStartInfo
        {
            FileName = runtime.Python,
            WorkingDirectory = runtime.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-B");
        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add("voxclick.cli");
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        if (runtime.ModuleRoot != null)
        {
            psi.EnvironmentVariables["PYTHONPATH"] = BrainRuntime.PythonPathFor(runtime.ModuleRoot);
        }
        try
        {
            ApplyEnvironment(psi.EnvironmentVariables, EnvironmentProvider?.Invoke());
        }
        catch (Exception ex)
        {
            StartupLog.Write("brain-cli-env", ex);
        }
        return psi;
    }

    /// <summary>The CLI output, or null when no usable Python was found.</summary>
    public static async Task<Result?> RunAsync(params string[] args)
    {
        var psi = CreateStartInfo(args);
        if (psi == null)
        {
            return null;
        }

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
            {
                return null;
            }

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new Result(process.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex)
        {
            StartupLog.Write("brain-cli", ex);
            return null;
        }
    }

    /// <summary>
    /// Runs the CLI and invokes <paramref name="onStdoutLine"/> for each stdout line as it
    /// arrives (used for JSONL event streams such as <c>job run --events</c>).
    /// </summary>
    public static async Task<Result?> RunStreamAsync(string[] args, Action<string> onStdoutLine, CancellationToken cancellationToken = default)
    {
        var psi = CreateStartInfo(args);
        if (psi == null)
        {
            return null;
        }
        if (cancellationToken.IsCancellationRequested)
        {
            return new Result(-1, string.Empty, "cancelled");
        }

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
            {
                return null;
            }

            using var registration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Process may already be exiting.
                }
            });

            var stderrTask = process.StandardError.ReadToEndAsync();
            var stdout = new StringBuilder();
            var readTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    stdout.AppendLine(line);
                    try
                    {
                        onStdoutLine(line);
                    }
                    catch
                    {
                        // A malformed event line must never break the job stream.
                    }
                }
            });
            await process.WaitForExitAsync().ConfigureAwait(false);
            await readTask.ConfigureAwait(false);
            return new Result(process.ExitCode, stdout.ToString(), await stderrTask.ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            StartupLog.Write("brain-cli", ex);
            return null;
        }
    }
}
