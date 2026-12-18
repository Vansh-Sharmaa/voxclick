using System;

namespace Freefall.Windows;

/// <summary>
/// Kill switches for the V4 speed features. Environment variables override
/// settings so a bad rollout can be disabled without rebuilding.
/// </summary>
public sealed class SpeedFlags
{
    public const string BrowserAutomationEnv = "VOXCLICK_BROWSER_AUTOMATION";
    public const string SpeculativePlannerEnv = "VOXCLICK_SPECULATIVE_PLANNER";
    public const string ParallelSchedulerEnv = "VOXCLICK_PARALLEL_SCHEDULER";
    public const string LivePlannerEnv = "VOXCLICK_LIVE_PLANNER";

    public bool BrowserAutomation { get; init; } = true;
    public bool SpeculativePlanner { get; init; } = true;
    public bool ParallelScheduler { get; init; } = true;
    public bool LivePlanner { get; init; }

    public static bool ParseBool(string? value, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(value)) return defaultValue;
        return value.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "on" or "yes" or "enabled" => true,
            "0" or "false" or "off" or "no" or "disabled" => false,
            _ => defaultValue,
        };
    }

    public static SpeedFlags FromEnvironment(SettingsManager? settings = null)
    {
        return Resolve(
            name => Environment.GetEnvironmentVariable(name),
            settings == null ? null : (key, fallback) => settings.GetBool(key, fallback));
    }

    public static SpeedFlags Resolve(
        Func<string, string?> env,
        Func<string, bool, bool>? setting = null,
        bool browserDefault = true,
        bool speculativeDefault = true,
        bool parallelDefault = true,
        bool livePlannerDefault = false)
    {
        env ??= _ => null;
        bool Read(string envName, string settingKey, bool fallback)
        {
            var rawEnv = env(envName);
            if (!string.IsNullOrWhiteSpace(rawEnv)) return ParseBool(rawEnv, fallback);
            return setting != null ? setting(settingKey, fallback) : fallback;
        }

        return new SpeedFlags
        {
            BrowserAutomation = Read(BrowserAutomationEnv, "featureBrowserAutomation", browserDefault),
            SpeculativePlanner = Read(SpeculativePlannerEnv, "featureSpeculativePlanner", speculativeDefault),
            ParallelScheduler = Read(ParallelSchedulerEnv, "featureParallelScheduler", parallelDefault),
            LivePlanner = Read(LivePlannerEnv, "featureLivePlanner", livePlannerDefault),
        };
    }
}
