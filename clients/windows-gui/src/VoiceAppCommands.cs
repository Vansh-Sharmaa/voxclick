using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

/// <summary>Result of a deterministic local-routing benchmark run.</summary>
public sealed record VoiceRoutingBenchmarkResult(
    int Phrases,
    int Iterations,
    int LocalRoutes,
    double TotalMs,
    double MeanMs,
    double P50Ms,
    double P99Ms);

/// <summary>Times the pure command router over a phrase set without any model or UI.</summary>
public static class VoiceRoutingBenchmark
{
    public static VoiceRoutingBenchmarkResult Run(
        IEnumerable<string>? phrases = null,
        int iterations = 5,
        Func<string, RouteDecision>? route = null)
    {
        var list = (phrases ?? VoiceAppCommands.AllExamples)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();
        if (list.Count == 0 || iterations <= 0)
        {
            return new VoiceRoutingBenchmarkResult(list.Count, Math.Max(iterations, 0), 0, 0, 0, 0, 0);
        }

        route ??= text => CommandRouter.Route(text, hasGeminiKey: true);
        foreach (var phrase in list) route(phrase);

        var samples = new List<double>(list.Count * iterations);
        var localRoutes = 0;
        var total = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            foreach (var phrase in list)
            {
                var start = Stopwatch.GetTimestamp();
                var decision = route(phrase);
                samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                if (decision.Kind == RouteKind.Local) localRoutes++;
            }
        }
        total.Stop();

        samples.Sort();
        double Percentile(double q)
        {
            var index = (int)Math.Ceiling(q * samples.Count) - 1;
            return samples[Math.Clamp(index, 0, samples.Count - 1)];
        }

        return new VoiceRoutingBenchmarkResult(
            list.Count,
            iterations,
            localRoutes,
            total.Elapsed.TotalMilliseconds,
            total.Elapsed.TotalMilliseconds / samples.Count,
            Percentile(0.5),
            Percentile(0.99));
    }
}

/// <summary>One voice capability shown in the coverage catalog and tests.</summary>
public sealed record VoiceCapability(
    string Category,
    string Intent,
    string Description,
    IReadOnlyList<string> Examples);

/// <summary>
/// Local voice commands for VoxClick's own features (windows, settings pages,
/// theme, mode, approvals, voice controls). Exact full-phrase matching keeps
/// multi-step or ambiguous requests on the vision planner. No UI is touched
/// here so the mapping stays unit-testable.
/// </summary>
public static class VoiceAppCommands
{
    private sealed record AppCommand(string Intent, string Target, string Label);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex TerminalPunctuation = new(@"[.!?。！？]+$", RegexOptions.Compiled);
    private static readonly Regex LeadingPolite = new(
        @"^(?:(?:hey|ok|okay)\b[,\s]+(?:voxclick\b[,\s]+)?|voxclick\b[,\s]+|please\b[,\s]+)+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TrailingPolite = new(
        @"[,\s]+(?:please|thanks|thank\s+you)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, AppCommand> Phrases = BuildPhrases();

    /// <summary>Total distinct phrases currently routed without a model call.</summary>
    public static int PhraseCount => Phrases.Count;

    /// <summary>
    /// Representative capabilities used by coverage tests and benchmark runs.
    /// Every example routes locally with the listed intent.
    /// </summary>
    public static IReadOnlyList<VoiceCapability> Capabilities { get; } = new[]
    {
        new VoiceCapability("core", "stop", "Stop work and speech", new[] { "stop", "cancel", "stop everything" }),
        new VoiceCapability("core", "show_numbers", "Number visible elements", new[] { "show numbers" }),
        new VoiceCapability("core", "hide_numbers", "Hide element numbers", new[] { "hide numbers" }),
        new VoiceCapability("core", "clear_region", "Clear the selected region", new[] { "clear region" }),
        new VoiceCapability("core", "click_here", "Click at the pointer", new[] { "click here" }),
        new VoiceCapability("core", "read_screen", "Read the active window", new[]
        {
            "read screen",
            "read window text",
            "copy screen text",
            "what text is on screen",
        }),
        new VoiceCapability("time", "app_control", "Answer the time and date locally", new[]
        {
            "what time is it",
            "what's today's date",
            "what day is it",
        }),
        new VoiceCapability("apps", "open", "Open apps and websites", new[]
        {
            "open notepad",
            "go to youtube",
            "search for cats",
            "play lofi beats",
        }),
        new VoiceCapability("apps", "focus", "Focus an open window", new[] { "focus chrome" }),
        new VoiceCapability("input", "click", "Click a named control", new[] { "click save" }),
        new VoiceCapability("input", "type", "Type dictation", new[] { "type hello world" }),
        new VoiceCapability("input", "scroll", "Scroll the page", new[] { "scroll down", "scroll up three" }),
        new VoiceCapability("input", "press", "Press a key or shortcut", new[] { "press enter", "press ctrl+t" }),
        new VoiceCapability("media", "press", "Media and volume controls", new[]
        {
            "mute",
            "volume up",
            "next track",
            "pause music",
        }),
        new VoiceCapability("window", "press", "Window management", new[]
        {
            "maximize window",
            "minimize window",
            "snap left",
            "show desktop",
            "switch window",
            "close window",
            "minimize all windows",
            "next desktop",
            "previous desktop",
        }),
        new VoiceCapability("browser", "press", "Browser navigation and tabs", new[]
        {
            "go back",
            "go forward",
            "find",
            "find next",
            "reload",
            "new tab",
            "new window",
            "new private window",
            "home page",
            "show downloads",
            "next tab",
            "previous tab",
            "undo",
        }),
        new VoiceCapability("browser", "press", "Zoom controls", new[]
        {
            "zoom in",
            "zoom out",
            "reset zoom",
        }),
        new VoiceCapability("editing", "press", "Editing shortcuts", new[]
        {
            "copy",
            "cut",
            "paste",
            "paste without formatting",
            "rename",
            "select all",
            "save",
            "save as",
            "print",
        }),
        new VoiceCapability("system", "press", "System shortcuts", new[]
        {
            "lock screen",
            "full screen",
            "task view",
            "file explorer",
            "run dialog",
            "windows settings",
            "task manager",
            "take screenshot",
            "clipboard history",
            "emoji picker",
            "quick settings",
            "notification center",
        }),
        new VoiceCapability("voxclick", "app_open", "Open VoxClick windows", new[]
        {
            "open settings",
            "open history",
            "open today",
            "open apps",
            "open command box",
        }),
        new VoiceCapability("voxclick", "app_close", "Close VoxClick windows", new[]
        {
            "close settings",
            "close history",
            "close today",
            "close apps",
            "close command box",
        }),
        new VoiceCapability("settings", "app_page", "Open a settings page", new[]
        {
            "open privacy settings",
            "open voice settings",
            "open model settings",
            "open safety settings",
            "open memory privacy center",
            "open activity feed",
            "open personal commands",
        }),
        new VoiceCapability("theme", "app_theme", "Switch appearance", new[]
        {
            "dark mode",
            "light mode",
            "system theme",
            "toggle theme",
        }),
        new VoiceCapability("mode", "app_mode", "Switch VoxClick input mode", new[]
        {
            "switch to background mode",
            "switch to drive mode",
            "switch to guide mode",
            "switch to dry run mode",
            "next mode",
        }),
        new VoiceCapability("approval", "app_approval", "Change approval policy", new[]
        {
            "smart approval",
            "ask every time",
            "auto approve",
            "cycle approval",
        }),
        new VoiceCapability("voice", "app_control", "Voice, microphone and guidance controls", new[]
        {
            "stop speaking",
            "mute voice",
            "unmute voice",
            "hands free on",
            "hands free off",
            "hot mic on",
            "hot mic off",
            "circle select",
            "next guide step",
            "skip guide step",
            "exit guide",
            "clear memory",
            "clear history",
        }),
    };

    /// <summary>All examples from the catalog, used for stress and coverage checks.</summary>
    public static IEnumerable<string> AllExamples => Capabilities.SelectMany(c => c.Examples);

    private static readonly Regex ClockExclude = new(
        @"\b(?:tomorrow|yesterday|next|last|birthday|anniversary|holiday|calendar|schedule|reminder|"
        + @"appointment|meeting|did\s+(?:we|i|you)|about|\d{4})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ClockTimeQuestion = new(
        @"\b(?:what(?:'s|\s+is)?\s+(?:the\s+)?time|current\s+time|tell\s+me\s+the\s+time|time\s+please|what\s+time\s+is\s+it)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ClockDateQuestion = new(
        @"\b(?:what(?:'s|\s+is)?\s+(?:the\s+)?(?:date|today'?s\s+date)|which\s+date|current\s+date|today'?s\s+date|what\s+date|date\s+today)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ClockDayQuestion = new(
        @"\b(?:what(?:'s|\s+is)?\s+(?:the\s+)?(?:day|today)|which\s+day|today'?s\s+day|what\s+day)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool TryRoute(string? input, out RouteDecision decision)
    {
        decision = new RouteDecision();
        var key = Normalize(input);
        if (key.Length == 0) return false;
        if (Phrases.TryGetValue(key, out var command))
        {
            decision = new RouteDecision
            {
                Kind = RouteKind.Local,
                Intent = command.Intent,
                Target = command.Target,
                Reason = "app command: " + command.Label,
            };
            return true;
        }

        // Any natural phrasing of "what's today / what day / what's the date"
        // is answered from the local system clock. A vision model guessing the
        // date from stale context (e.g. "Wednesday, May 22, 2024") must never
        // override the computer's own calendar.
        if (!ClockExclude.IsMatch(key))
        {
            string? clockTarget = null;
            string? clockLabel = null;
            if (ClockDateQuestion.IsMatch(key))
            {
                clockTarget = "clock_date";
                clockLabel = "today's date";
            }
            else if (ClockDayQuestion.IsMatch(key))
            {
                clockTarget = "clock_day";
                clockLabel = "what day it is";
            }
            else if (ClockTimeQuestion.IsMatch(key))
            {
                clockTarget = "clock_time";
                clockLabel = "current time";
            }
            if (clockTarget != null)
            {
                decision = new RouteDecision
                {
                    Kind = RouteKind.Local,
                    Intent = "app_control",
                    Target = clockTarget,
                    Reason = "app command: " + clockLabel,
                };
                return true;
            }
        }
        return false;
    }

    /// <summary>Normalizes spoken phrasing (case, spacing, punctuation, polite prefix/suffix).</summary>
    public static string Normalize(string? input)
    {
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0) return string.Empty;
        text = TerminalPunctuation.Replace(text, string.Empty).Trim();
        text = Whitespace.Replace(text, " ").Trim();
        var previous = string.Empty;
        // "please open settings please" and "hey voxclick, open settings" both settle here.
        while (!string.Equals(previous, text, StringComparison.Ordinal))
        {
            previous = text;
            text = LeadingPolite.Replace(text, string.Empty).Trim();
            text = TrailingPolite.Replace(text, string.Empty).Trim();
        }
        return text.ToLowerInvariant();
    }

    private static Dictionary<string, AppCommand> BuildPhrases()
    {
        var map = new Dictionary<string, AppCommand>(StringComparer.Ordinal);

        void Add(string intent, string target, string label, params string[] phrases)
        {
            foreach (var phrase in phrases)
            {
                var key = Normalize(phrase);
                if (key.Length > 0) map[key] = new AppCommand(intent, target, label);
            }
        }

        void AddWithVerbs(string intent, string target, string label, string[] bases, params string[] verbs)
        {
            Add(intent, target, label, bases);
            foreach (var verb in verbs)
            {
                foreach (var b in bases) Add(intent, target, label, verb + " " + b);
            }
        }

        var openVerbs = new[] { "open", "show", "go to", "switch to" };

        // Windows.
        AddWithVerbs("app_open", "settings", "open settings", new[] { "settings", "voxclick settings" }, openVerbs);
        AddWithVerbs("app_open", "history", "open history", new[] { "history", "run history", "voxclick history" }, openVerbs);
        AddWithVerbs("app_open", "today", "open today", new[] { "today", "today summary", "what i did today" }, openVerbs);
        AddWithVerbs("app_open", "apps", "open app catalog", new[] { "apps", "app catalog" }, openVerbs);
        AddWithVerbs("app_open", "commandbox", "open command box", new[] { "command box", "voxclick" }, openVerbs);

        AddWithVerbs("app_close", "settings", "close settings", new[] { "settings", "voxclick settings" }, "close");
        AddWithVerbs("app_close", "history", "close history", new[] { "history", "run history" }, "close");
        AddWithVerbs("app_close", "today", "close today", new[] { "today" }, "close");
        AddWithVerbs("app_close", "apps", "close app catalog", new[] { "apps", "app catalog" }, "close");
        AddWithVerbs("app_close", "commandbox", "close command box", new[] { "command box" }, "close");

        // Settings pages.
        AddWithVerbs("app_page", "ConnectionSettings", "connection settings",
            new[] { "connection settings", "connections setup" }, openVerbs);
        AddWithVerbs("app_page", "ModelsSettings", "model settings",
            new[] { "model settings", "models settings", "models" }, openVerbs);
        AddWithVerbs("app_page", "VoiceSettings", "voice settings",
            new[] { "voice settings", "speech settings" }, openVerbs);
        AddWithVerbs("app_page", "PreferencesSettings", "preferences",
            new[] { "preferences", "preferences settings", "appearance settings" }, openVerbs);
        AddWithVerbs("app_page", "GeneralSettings", "general settings",
            new[] { "general settings" }, openVerbs);
        AddWithVerbs("app_page", "PermissionsSettings", "permissions",
            new[] { "permissions", "permissions settings" }, openVerbs);
        AddWithVerbs("app_page", "ShortcutsSettings", "shortcuts",
            new[] { "shortcuts", "keyboard shortcuts", "shortcuts settings" }, openVerbs);
        AddWithVerbs("app_page", "PersonalCommandsSettings", "personal commands",
            new[] { "personal commands", "voice commands", "personal commands settings" }, openVerbs);
        AddWithVerbs("app_page", "PhoneSettings", "phone settings",
            new[] { "phone settings", "phone bridge" }, openVerbs);
        AddWithVerbs("app_page", "PracticeSettings", "practice",
            new[] { "practice", "practice settings", "practice mode" }, openVerbs);
        AddWithVerbs("app_page", "SafetySettings", "safety settings",
            new[] { "safety settings", "safety" }, openVerbs);
        AddWithVerbs("app_page", "PrivacySettings", "privacy settings",
            new[] { "privacy", "privacy settings" }, openVerbs);
        AddWithVerbs("app_page", "AppNotesSettings", "app notes",
            new[] { "app notes", "app notes settings" }, openVerbs);
        AddWithVerbs("app_page", "RemindersSettings", "reminders",
            new[] { "reminders", "reminders settings" }, openVerbs);
        AddWithVerbs("app_page", "RoutinesSettings", "routines",
            new[] { "routines", "routines settings" }, openVerbs);
        AddWithVerbs("app_page", "SkillsSettings", "skills",
            new[] { "skills", "skills settings" }, openVerbs);
        AddWithVerbs("app_page", "ConnectionsSettings", "connections",
            new[] { "connections", "integrations", "connections settings" }, openVerbs);
        AddWithVerbs("app_page", "MemorySettings", "memory settings",
            new[] { "memory settings", "memory" }, openVerbs);
        AddWithVerbs("app_page", "HistorySettings", "history settings",
            new[] { "history settings" }, openVerbs);
        AddWithVerbs("app_page", "ActivitySettings", "activity feed",
            new[] { "activity", "activity feed", "activity settings" }, openVerbs);
        AddWithVerbs("app_page", "MemoryPrivacySettings", "memory privacy center",
            new[] { "memory privacy center", "memory and privacy", "memory and privacy center", "privacy center" }, openVerbs);
        AddWithVerbs("app_page", "QualitySettings", "quality settings",
            new[] { "quality settings", "quality center" }, openVerbs);
        AddWithVerbs("app_page", "AdvancedSettings", "advanced settings",
            new[] { "advanced settings", "advanced" }, openVerbs);

        // Theme.
        Add("app_theme", "dark", "dark theme",
            "dark mode", "switch to dark mode", "turn on dark mode", "dark theme", "use dark theme", "enable dark mode");
        Add("app_theme", "light", "light theme",
            "light mode", "switch to light mode", "turn on light mode", "light theme", "use light theme", "enable light mode");
        Add("app_theme", "system", "system theme",
            "system theme", "system mode", "follow system theme", "use system theme", "auto theme");
        Add("app_theme", "toggle", "toggle theme",
            "toggle theme", "toggle dark mode", "toggle light mode", "switch theme", "change theme", "flip theme");

        // Input mode.
        Add("app_mode", "background", "background mode",
            "background mode", "switch to background mode", "set mode background", "enable background mode");
        Add("app_mode", "drive", "drive mode",
            "drive mode", "switch to drive mode", "set mode drive", "enable drive mode");
        Add("app_mode", "guide", "guide mode",
            "guide mode", "switch to guide mode", "set mode guide", "enable guide mode");
        Add("app_mode", "dryrun", "dry run mode",
            "dry run mode", "dryrun mode", "dry-run mode", "switch to dry run mode", "switch to dry run", "set mode dry run");
        Add("app_mode", "next", "next mode",
            "next mode", "cycle mode", "switch mode", "change mode");

        // Approval policy.
        Add("app_approval", "smart", "smart approvals",
            "smart approval", "smart approvals", "approval smart", "approval mode smart", "set approval smart");
        Add("app_approval", "every", "ask every time",
            "ask every time", "approval every time", "approval mode every", "set approval every", "confirm every action");
        Add("app_approval", "never", "never ask approval",
            "never ask approval", "approval never", "approval mode never", "set approval never", "auto approve", "auto approve actions");
        Add("app_approval", "next", "cycle approval",
            "cycle approval", "cycle approval mode", "switch approval mode", "change approval mode");

        // Voice, microphone, guidance and local data controls.
        Add("app_control", "stop_speaking", "stop speaking",
            "stop speaking", "stop talking", "be quiet", "shut up", "silence");
        Add("app_control", "mute_voice", "mute voice",
            "mute voice", "mute yourself", "mute voxclick", "mute replies", "mute assistant", "voice off");
        Add("app_control", "unmute_voice", "unmute voice",
            "unmute voice", "unmute yourself", "unmute voxclick", "unmute replies", "turn on voice", "voice on");
        Add("app_control", "toggle_voice", "toggle voice",
            "toggle voice", "toggle mute", "toggle replies");
        Add("app_control", "hands_free_on", "hands free on",
            "hands free on", "hands-free on", "enable hands free", "turn on hands free", "start hands free", "wake word on", "enable wake word");
        Add("app_control", "hands_free_off", "hands free off",
            "hands free off", "hands-free off", "disable hands free", "turn off hands free", "stop hands free", "wake word off", "disable wake word");
        Add("app_control", "hot_mic_on", "hot mic on",
            "hot mic on", "enable hot mic", "turn on hot mic");
        Add("app_control", "hot_mic_off", "hot mic off",
            "hot mic off", "disable hot mic", "turn off hot mic");
        Add("app_control", "circle_select", "circle select",
            "circle select", "select area", "select region", "lasso", "circle while talking");
        Add("app_control", "guide_next", "next guide step",
            "next guide step", "guide next", "continue guide");
        Add("app_control", "guide_skip", "skip guide step",
            "skip guide step", "guide skip");
        Add("app_control", "guide_exit", "exit guide",
            "exit guide", "stop guide", "end guide", "close guide");
        Add("app_control", "clear_memory", "clear memory",
            "clear memory", "clear saved memory", "delete memory", "clear my memory", "forget saved memory", "forget everything");
        Add("app_control", "clear_history", "clear history",
            "clear history", "clear run history", "delete history", "clear command history");

        // Local clock answers: zero model call, zero network, never stale.
        Add("app_control", "clock_time", "current time",
            "what time is it", "what time is it now", "what time is it right now", "what's the time",
            "whats the time", "what is the time", "tell me the time", "current time", "time please");
        Add("app_control", "clock_date", "today's date",
            "what's today's date", "what is today's date", "whats today's date", "what's the date",
            "what is the date", "what date is it", "what date is it today", "today's date",
            "current date", "tell me today's date", "what is today's date today");
        Add("app_control", "clock_day", "what day it is",
            "what day is it", "what day is it today", "what day is today", "what's the day",
            "whats the day", "which day is it", "tell me what day it is");

        return map;
    }
}
