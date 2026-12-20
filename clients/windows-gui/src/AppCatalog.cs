using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Freefall.Windows;

/// <summary>
/// The app catalog: open windows (via <see cref="WindowFocus"/>) and the apps
/// installed for this user (Start Menu shortcuts). Read-only except for the
/// explicit Open / Bring-to-front actions.
/// </summary>
public static class AppCatalog
{
    public sealed record InstalledApp(string Name, string Target);

    /// <summary>Where Windows keeps app shortcuts: this user first, then all users.</summary>
    public static IReadOnlyList<string> ShortcutRoots() => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
    };

    /// <summary>
    /// Every .lnk/.url shortcut under the roots, by display name, de-duplicated
    /// case-insensitively (a per-user copy wins over the all-users one), with
    /// uninstallers left out. Missing or unreadable folders are skipped: the
    /// catalog is a convenience, never worth an exception in the UI.
    /// </summary>
    public static IReadOnlyList<InstalledApp> Apps(IEnumerable<string> roots)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<InstalledApp>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories);
            }
            catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                var extension = Path.GetExtension(file);
                if (!extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(file).Trim();
                if (name.Length == 0 || name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(name)) continue;
                apps.Add(new InstalledApp(name, file));
            }
        }

        apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return apps;
    }

    /// <summary>Open a shortcut the way the Start Menu would; false (never throws) on failure.</summary>
    public static bool Launch(InstalledApp app)
    {
        try
        {
            Process.Start(new ProcessStartInfo(app.Target) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Case-insensitive name filter for the catalog list; "" keeps everything.</summary>
    public static IReadOnlyList<InstalledApp> Filter(IReadOnlyList<InstalledApp> apps, string query)
    {
        var needle = (query ?? "").Trim();
        if (needle.Length == 0) return apps;
        return apps.Where(a => a.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
