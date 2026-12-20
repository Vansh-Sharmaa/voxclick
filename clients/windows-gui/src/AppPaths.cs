using System;
using System.IO;

namespace VoxClick.Windows;

/// <summary>
/// One writable directory for settings, memory, logs and the engine handshake.
/// A machine that denies the profile folder still gets a working app, with the
/// data beside the executable.
/// </summary>
internal static class AppPaths
{
    public static string DataDirectory { get; } = Resolve();

    private static string Resolve()
    {
        foreach (var root in new[]
                 {
                     Environment.GetEnvironmentVariable("LOCALAPPDATA"),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     AppContext.BaseDirectory
                 })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var dir = Path.Combine(root, "VoxClick");
            try
            {
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch
            {
                // Try the next place.
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "VoxClick");
    }
}
