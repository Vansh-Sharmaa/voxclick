using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace VoxClick.Windows;

/// <summary>
/// "Start VoxClick at login": one HKCU Run value, written when the user turns
/// the setting on and removed by the MSI on uninstall. The registry is the
/// truth — the toggle reads it back each time, so it never claims to be on
/// when the entry is missing (or off when something else put it back).
/// </summary>
internal static class StartupRegistration
{
    internal const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "VoxClick";
    // The relaunch is a tray presence, not a window popping up at login.
    internal const string LaunchArgument = "--background";

    /// <summary>The command the Run value holds: the executable, quoted, then --background.</summary>
    internal static string Command(string? executable = null)
    {
        var exe = executable ?? Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? Path.Combine(AppContext.BaseDirectory, "VoxClick.exe");
        return $"\"{exe}\" {LaunchArgument}";
    }

    internal static bool IsEnabled(string valueName = ValueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(valueName) is string value && value.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Writes or removes the Run value. False when Windows refused
    /// (policy, locked-down profile); the caller keeps the toggle honest.</summary>
    internal static bool TrySetEnabled(bool enabled, string valueName = ValueName, string? executable = null)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return false;
            if (enabled) key.SetValue(valueName, Command(executable), RegistryValueKind.String);
            else key.DeleteValue(valueName, throwOnMissingValue: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
