using System;
using System.Diagnostics;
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

    /// <summary>The CLI output, or null when no usable Python was found.</summary>
    public static async Task<Result?> RunAsync(params string[] args)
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
}
