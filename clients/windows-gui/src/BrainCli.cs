using System;
using System.Diagnostics;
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

    private static ProcessStartInfo? CreateStartInfo(string[] args)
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
