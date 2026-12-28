using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace VoxClick.Windows;

/// <summary>
/// How to start a brain: the Python that runs it and, for a source checkout,
/// the root it is imported from. A Python that carries the brain in its own
/// site-packages (the one the MSI ships) has no root.
/// </summary>
public sealed record BrainRuntimeInfo(string Python, string? ModuleRoot)
{
    public string WorkingDirectory =>
        ModuleRoot ?? Path.GetDirectoryName(Python) ?? Environment.CurrentDirectory;

    public string Arguments(string host, int port, string providerSpec, IEnumerable<string>? extra = null)
    {
        var line = $"-B -m voxclick.cli serve --host {host} --port {port} --provider \"{providerSpec}\"";
        if (extra != null)
        {
            foreach (var arg in extra)
            {
                line += " " + arg;
            }
        }

        return line;
    }
}

/// <summary>
/// Finds the Python that can run the brain, in the order the app should trust:
/// one named by VOXCLICK_PYTHON, the one the MSI ships beside the app
/// (..\brain\python\python.exe), then the first Python on PATH that can
/// actually import the brain. A Python that cannot import it used to be
/// started anyway and then reported as a 30 second timeout; it is now skipped.
/// </summary>
public static class BrainRuntime
{
    public const string PythonVariable = "VOXCLICK_PYTHON";
    public const string HomeVariable = "VOXCLICK_HOME";

    private static readonly string[] PathCandidates =
    {
        "python",
        "python3",
        "python3.13",
        "python3.12",
        "python3.11",
        @"C:\Python313\python.exe",
        @"C:\Python312\python.exe",
        @"C:\Python311\python.exe",
        @"C:\Program Files\Python313\python.exe",
        @"C:\Program Files\Python312\python.exe",
        @"C:\Program Files\Python311\python.exe"
    };

    public static BrainRuntimeInfo? Resolve() =>
        Resolve(
            AppContext.BaseDirectory,
            Environment.CurrentDirectory,
            Environment.GetEnvironmentVariable,
            Usable);

    /// <summary>
    /// The same search with the machine taken out, so tests can say which
    /// Python answers. <paramref name="usable"/> is asked about every
    /// candidate; <paramref name="environment"/> supplies the two overrides.
    /// </summary>
    public static BrainRuntimeInfo? Resolve(
        string baseDirectory,
        string workingDirectory,
        Func<string, string?> environment,
        Func<string, string?, bool> usable)
    {
        var moduleRoot = SourceRoot(environment(HomeVariable))
                         ?? FindSourceRoot(baseDirectory)
                         ?? FindSourceRoot(workingDirectory);

        var named = environment(PythonVariable);
        if (!string.IsNullOrWhiteSpace(named) && File.Exists(named))
        {
            return new BrainRuntimeInfo(Path.GetFullPath(named), moduleRoot);
        }

        var bundled = BundledPython(baseDirectory);
        if (bundled != null && usable(bundled, moduleRoot))
        {
            return new BrainRuntimeInfo(bundled, moduleRoot);
        }

        // A source checkout keeps its brain in .venv (make app, or the README's
        // `python -m pip install -e .`). The PATH Python often is not the one
        // the brain was installed into, so the checkout's own environment is
        // tried before anything else on the machine.
        var venv = VenvPython(moduleRoot);
        if (venv != null && usable(venv, moduleRoot))
        {
            return new BrainRuntimeInfo(venv, moduleRoot);
        }

        foreach (var candidate in PathCandidates)
        {
            if (usable(candidate, moduleRoot))
            {
                return new BrainRuntimeInfo(candidate, moduleRoot);
            }
        }

        return null;
    }

    /// <summary>The Python the MSI installs next to the app, or null in a checkout.</summary>
    public static string? BundledPython(string baseDirectory)
    {
        foreach (var relative in new[]
                 {
                     Path.Combine("..", "brain", "python", "python.exe"),
                     Path.Combine("brain", "python", "python.exe")
                 })
        {
            var candidate = Path.GetFullPath(Path.Combine(baseDirectory, relative));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The Python inside a checkout's virtual environment, or null when there is none.</summary>
    public static string? VenvPython(string? moduleRoot)
    {
        if (string.IsNullOrWhiteSpace(moduleRoot))
        {
            return null;
        }

        foreach (var relative in new[]
                 {
                     Path.Combine(".venv", "Scripts", "python.exe"),
                     Path.Combine(".venv", "bin", "python"),
                     Path.Combine("venv", "Scripts", "python.exe"),
                     Path.Combine("venv", "bin", "python")
                 })
        {
            var candidate = Path.GetFullPath(Path.Combine(moduleRoot, relative));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The checkout that holds src/voxclick, looking upwards from a directory.</summary>
    public static string? FindSourceRoot(string start)
    {
        if (string.IsNullOrWhiteSpace(start))
        {
            return null;
        }

        var directory = new DirectoryInfo(start);
        while (directory != null)
        {
            if (IsSourceRoot(directory.FullName))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    public static bool IsSourceRoot(string directory) =>
        File.Exists(Path.Combine(directory, "src", "voxclick", "__init__.py"));

    private static string? SourceRoot(string? home) =>
        !string.IsNullOrWhiteSpace(home) && IsSourceRoot(home) ? Path.GetFullPath(home) : null;

    /// <summary>The PYTHONPATH that makes `import voxclick` work from a checkout:
    /// a source checkout keeps the package in src/, a bundled brain does not.</summary>
    public static string PythonPathFor(string moduleRoot)
    {
        var src = Path.Combine(moduleRoot, "src");
        return File.Exists(Path.Combine(src, "voxclick", "__init__.py")) ? src : moduleRoot;
    }

    public static string NotFoundMessage() =>
        "VoxClick could not find a Python that can run the brain. Install Python 3.11 or newer with the "
        + "brain's dependencies (in the checkout: python -m venv .venv, then .venv\\Scripts\\python -m pip install -e .), "
        + "or set VOXCLICK_PYTHON to a python.exe that can import voxclick "
        + $"(and {HomeVariable} to a checkout when running from source).";

    /// <summary>
    /// True when this Python is 3.11 or newer and can import the brain with
    /// the server it needs. Importing the server is the check that matters:
    /// a Python without the brain's dependencies used to start and then fail
    /// silently.
    /// </summary>
    public static bool Usable(string python, string? moduleRoot)
    {
        const string code =
            "import sys; sys.exit(1) if sys.version_info < (3, 11) else None; import voxclick.server";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = python,
                Arguments = "-c \"" + code + "\"",
                WorkingDirectory = moduleRoot ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            if (moduleRoot != null)
            {
                psi.EnvironmentVariables["PYTHONPATH"] = PythonPathFor(moduleRoot);
            }

            using var process = Process.Start(psi);
            if (process == null)
            {
                return false;
            }

            // Drained by the event handlers, so a chatty probe cannot fill a pipe.
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit(20000))
            {
                try { process.Kill(true); } catch { }
                return false;
            }

            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
