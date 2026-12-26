using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace VoxClick.Windows;

/// <summary>
/// User-interface text from one map, with English as the built-in fallback.
///
/// Keys are ascii identifiers (<c>confirm.allow</c>); the English value lives
/// in <see cref="English"/> and any other language is a JSON file under
/// Assets/Loc/<c>culture</c>.json shaped <c>{"confirm.allow": "Zulassen"}</c>.
/// A missing key or an unreadable file returns English, never an empty
/// string, so an unpackaged build without translations still reads correctly.
/// </summary>
public static class Loc
{
    public static readonly IReadOnlyDictionary<string, string> English =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["confirm.title"] = "VoxClick needs your permission",
            ["confirm.caption"] = "Permission needed",
            ["confirm.wants"] = "VoxClick wants to:",
            ["confirm.hint"] = "Say yes or no, or use a button. Silence cancels it.",
            ["confirm.allow"] = "Allow",
            ["confirm.deny"] = "Deny",
            ["confirm.noAnswer"] = "No answer cancels it.",
            ["confirm.cancelling"] = "Cancelling in {0} seconds — say yes to allow.",

            ["today.title"] = "VoxClick Today",
            ["today.heading"] = "Today",
            ["today.subtitle"] =
                "Due reminders and tasks, open commitments, unfinished runs and recent turns. Read-only.",
            ["today.refresh"] = "Refresh",
            ["today.loading"] = "Loading...",
            ["today.asking"] = "Asking the brain...",
            ["today.noBrain"] = "The brain did not answer.",
            ["today.nothingDue"] = "Nothing scheduled.",
            ["today.noCommitments"] = "No open commitments.",
            ["today.noRecovery"] = "No unfinished runs.",
            ["today.noTurns"] = "No turns recorded yet.",
            // {0} is the local time of the snapshot.
            ["today.asOf"] = "As of {0}.",
            ["today.due"] = "Due ({0})",
            ["today.commitments"] = "Commitments ({0})",
            ["today.recovery"] = "Unfinished runs ({0})",
            ["today.recent"] = "Recent ({0})",

            ["common.ok"] = "OK",
            ["common.cancel"] = "Cancel",
            ["common.save"] = "Save",
            ["common.clear"] = "Clear",
            ["common.back"] = "Back",
            ["common.continue"] = "Continue",
            ["common.finish"] = "Finish",
            ["common.change"] = "Change",
            ["common.edit"] = "Edit",
            ["common.delete"] = "Delete",
            ["common.refresh"] = "Refresh",
            ["common.open"] = "Open",
            ["common.none"] = "None",
            ["common.yes"] = "Yes",
            ["common.no"] = "No",
            ["common.dismiss"] = "Dismiss",
            ["common.error"] = "Error",
            ["common.success"] = "Success",
            ["common.confirm"] = "Confirm",
            ["common.on"] = "On",
            ["common.off"] = "Off",
            ["common.done"] = "Done",
            ["common.add"] = "Add",
            ["common.test"] = "Test",

            ["actionconfirm.title"] = "VoxClick needs your permission",
            ["actionconfirm.heading"] = "VoxClick wants to run a destructive command:",
            ["actionconfirm.run"] = "Run",
            ["actionconfirm.countdown"] = "Automatically cancels in {0} seconds.",

            ["shortcutpicker.title"] = "Change shortcut",
            ["shortcutpicker.press"] = "Press your shortcut",
            ["shortcutpicker.hint"] = "Hold Ctrl, Alt or Win with a letter, number, F-key, Space, Tab or Enter.",
            ["shortcutpicker.pressFor"] = "Press the keys you want to use for {0}.",
            ["shortcutpicker.hold"] = "Hold Ctrl, Alt or Win with the key so it doesn't block normal typing.",
            ["shortcutpicker.badKey"] = "That key can't be used. Try a letter, number, F-key, Space, Tab or Enter.",
            ["shortcutpicker.conflict"] = "{0} is already used for {1}. Pick a different combination.",
            ["shortcutpicker.saveHint"] = "Click Save to keep this shortcut.",
            ["shortcutpicker.noneHint"] = "Click Save to disable the extra stop key.",

            ["runhistory.clear"] = "Clear history",
            ["runhistory.heading"] = "Run history",
            ["runhistory.subtitle"] = "Recent tasks and plans with each step's status, app and timing. Stored locally.",
            ["runhistory.empty"] = "No runs yet. Completed tasks and plans will appear here.",
            ["runhistory.noSteps"] = "No step-level trace recorded.",
            ["runhistory.placeholder"] = "What should it have done instead?",
            ["runhistory.correct"] = "Correct this",
            ["runhistory.needText"] = "Say what should have happened instead.",
            ["runhistory.saving"] = "Saving to memory...",
            ["runhistory.saved"] = "Saved. Future plans read this correction.",
            ["runhistory.notSaved"] = "The brain did not save it.",
            ["runhistory.saw"] = "Saw",
            ["runhistory.did"] = "Did",

            ["qualitysettings.title"] = "Quality",
            ["qualitysettings.subtitle"] =
                "Eval pass rates per suite, read-only. These are the suites and floors CI gates on, so a number here is a number that must hold.",
            ["qualitysettings.run"] = "Run evals",
            ["qualitysettings.status"] = "Loading...",
            ["qualitysettings.running"] = "Running the eval suites in the brain...",
            ["qualitysettings.noBrain"] = "The brain did not answer.",
            ["qualitysettings.note"] = "Suites are the ones CI runs; floors are the minimum pass rates.",
            ["qualitysettings.overall"] = "Overall {0}/{1} ({2})",
            ["qualitysettings.allHold"] = "every floor holds.",
            ["qualitysettings.belowFloor"] = "BELOW FLOOR.",
            ["qualitysettings.floor"] = "(floor {0})",
            ["qualitysettings.failed"] = "  failed: ",

            ["appcatalog.title"] = "VoxClick Apps",
            ["appcatalog.filter"] = "Filter apps...",
            ["appcatalog.heading"] = "Apps",
            ["appcatalog.subtitle"] = "Open windows you can bring back, and the apps installed for this user.",
            ["appcatalog.windows"] = "Open windows",
            ["appcatalog.installed"] = "Installed apps",
            ["appcatalog.listError"] = "Could not list windows: ",
            ["appcatalog.noWindows"] = "No open windows.",
            ["appcatalog.openCount"] = "{0} open",
            ["appcatalog.minimized"] = "minimized",
            ["appcatalog.restore"] = "Restore",
            ["appcatalog.bringFront"] = "Bring to front",
            ["appcatalog.noApps"] = "No Start Menu apps were found.",
            ["appcatalog.appCount"] = "{0} apps",
            ["appcatalog.appCountFiltered"] = "{0} of {1} apps",

            ["regionpicker.title"] = "Select a region",
            ["regionpicker.hint"] = "Drag to capture. Esc or right-click cancels.",

            ["personalcommands.save"] = "Save",
            ["personalcommands.clear"] = "Clear",
            ["personalcommands.title"] = "Personal Voice Commands",
            ["personalcommands.subtitle"] =
                "Bind a spoken phrase (e.g. \"start my work setup\") to a multi-app launch or a script. Phrases run locally in under 15 ms with no model call.",
            ["personalcommands.editorCard"] = "Add or edit a command",
            ["personalcommands.savedCard"] = "Saved commands",
            ["personalcommands.name"] = "Name",
            ["personalcommands.namePlaceholder"] = "Name (e.g. Start work setup)",
            ["personalcommands.phrases"] = "Spoken phrases (one per line)",
            ["personalcommands.phrasesPlaceholder"] = "Phrases, one per line (e.g. start my work setup)",
            ["personalcommands.steps"] = "Steps (one per line: open, shell, focus, key, type, say, wait)",
            ["personalcommands.stepsPlaceholder"] =
                "One step per line:\nopen brave\nopen code\nfocus code\nshell Get-Date\nsay Ready\nkey ctrl+s\ntype hello\nwait 500",
            ["personalcommands.empty"] = "No personal commands yet. Add one above.",
            ["personalcommands.phrasesPrefix"] = "Phrases: ",
            ["personalcommands.stepsPrefix"] = "Steps: ",
            ["personalcommands.editing"] = "Editing \"{0}\".",
            ["personalcommands.needPhrase"] = "Add at least one spoken phrase.",
            ["personalcommands.needStep"] = "Add at least one valid step.",
            ["personalcommands.badStep"] = "Unknown step: \"{0}\". Use open, shell, focus, key, type, say or wait.",
            ["personalcommands.saveFailed"] = "Could not save that command (check the limits).",
            ["personalcommands.saved"] = "Saved \"{0}\".",

            ["onboarding.title"] = "Welcome to VoxClick",
            ["onboarding.welcome"] = "Welcome",
            ["onboarding.permissions"] = "Permissions",
            ["onboarding.models"] = "Models",
            ["onboarding.voice"] = "Voice",
            ["onboarding.shortcuts"] = "Shortcuts",
            ["onboarding.disclosure"] = "Disclosure",
            ["onboarding.done"] = "Done",
            ["onboarding.step"] = "Step {0} of {1}",
            ["onboarding.welcomeHeadline"] = "Welcome to VoxClick",
            ["onboarding.welcomeSubtitle"] =
                "The open-source voice and screen agent that works with any model. Talk, it clicks.",
            ["onboarding.whatDoes"] = "What VoxClick does",
            ["onboarding.bulletStream"] = "Streams your screen and voice to any AI model",
            ["onboarding.bulletActs"] = "Acts while you're still speaking",
            ["onboarding.bulletModels"] = "Works with OpenAI, Anthropic, Gemini, OpenRouter, local models",
            ["onboarding.bulletBackground"] = "Runs in background while you keep working",
            ["onboarding.bulletStop"] = "Esc twice stops everything instantly",
            ["onboarding.permissionsSubtitle"] = "VoxClick needs these permissions to work:",
            ["onboarding.permScreen"] = "Screen Capture",
            ["onboarding.permScreenDesc"] = "See your screen to understand what's happening",
            ["onboarding.permMic"] = "Microphone",
            ["onboarding.permMicDesc"] = "Hear your voice commands (hold Ctrl+Space)",
            ["onboarding.permInput"] = "Input Injection",
            ["onboarding.permInputDesc"] = "Click, type, and press keys for you",
            ["onboarding.permissionsNote"] = "On Windows, these work automatically. No system prompts needed.",
            ["onboarding.modelsTitle"] = "Pick a Model",
            ["onboarding.modelsSubtitle"] = "Choose your AI provider and model. One OpenRouter key gives you most models.",
            ["onboarding.apiKeyPlaceholder"] = "Paste your API key here (saved securely)",
            ["onboarding.fieldProvider"] = "Provider",
            ["onboarding.fieldModel"] = "Model",
            ["onboarding.fieldApiKey"] = "API Key",
            ["onboarding.noKeyTry"] = "Quick presets:",
            ["onboarding.useOpenCode"] = "Select OpenCode Zen (needs an OpenCode API key)",
            ["onboarding.useDemo"] = "Use Demo Model (no key, offline)",
            ["onboarding.useChatGpt"] = "Use ChatGPT Plan (install Codex CLI)",
            ["onboarding.useLocal"] = "Use Local Model (Ollama/LM Studio)",
            ["onboarding.keyNeeded"] = "This model needs a {0}. Paste it above or save it in Windows Credential Manager.",
            ["onboarding.keyNotNeeded"] = "{0} needs no API key.",
            ["onboarding.thisProvider"] = "This provider",
            ["onboarding.voiceTitle"] = "Voice Settings",
            ["onboarding.voiceSubtitle"] = "Configure how VoxClick hears and speaks.",
            ["onboarding.voiceLocal"] = "Local (Whisper)",
            ["onboarding.voiceCloud"] = "Cloud",
            ["onboarding.voicePrivate"] = "Voice stays on this PC",
            ["onboarding.voicePrivateDesc"] = "When on, speech-to-text runs locally. No audio leaves this computer.",
            ["onboarding.language"] = "Language",
            ["onboarding.speakReplies"] = "Speak replies aloud",
            ["onboarding.shortcutsSubtitle"] = "Customize your global hotkeys.",
            ["onboarding.talkHold"] = "Talk (hold)",
            ["onboarding.openBox"] = "Open command box",
            ["onboarding.stopKey"] = "Extra stop key",
            ["onboarding.shortcutsNote"] =
                "Hold the Talk shortcut to speak. Tap Open to show the command box. Esc twice always stops everything.",
            ["onboarding.disclosureTitle"] = "Data Sharing",
            ["onboarding.disclosureSubtitle"] = "Review what VoxClick sends and to whom.",
            ["onboarding.disclosureBody"] = "While VoxClick runs, it streams your screen, voice, and app text to:",
            ["onboarding.disclosureChange"] = "You can change this in Settings > Privacy.",
            ["onboarding.disclosureAccept"] = "I understand and accept",
            ["onboarding.doneTitle"] = "You're All Set!",
            ["onboarding.doneBody"] =
                "VoxClick is ready. Click the tray icon or press Ctrl+Shift+Space to open the command box. Hold Ctrl+Space to talk.",
            ["onboarding.trySaying"] = "Try saying:",

            ["settings.title"] = "VoxClick Settings",
            ["settings.cancel"] = "Cancel",
            ["settings.save"] = "Save changes",
            ["settings.section"] = "Settings",
            ["settings.autoSave"] = "Changes save automatically.",
            ["settings.groupSetup"] = "Setup",
            ["settings.groupControl"] = "Control",
            ["settings.groupTrust"] = "Trust",
            ["settings.groupSystem"] = "System",
            ["settings.navConnection"] = "Connection",
            ["settings.navModels"] = "Models",
            ["settings.navVoice"] = "Voice",
            ["settings.navPreferences"] = "Preferences",
            ["settings.navGeneral"] = "General",
            ["settings.navPermissions"] = "Permissions",
            ["settings.navShortcuts"] = "Shortcuts",
            ["settings.navCommands"] = "Commands",
            ["settings.navPhone"] = "Phone",
            ["settings.navPractice"] = "Practice",
            ["settings.navSafety"] = "Safety",
            ["settings.navPrivacy"] = "Privacy",
            ["settings.navAppNotes"] = "App Notes",
            ["settings.navReminders"] = "Reminders",
            ["settings.navMemory"] = "Memory",
            ["settings.navHistory"] = "History",
            ["settings.navQuality"] = "Quality",
            ["settings.navAdvanced"] = "Advanced",
            ["settings.pageConnection"] = "Connection",
            ["settings.pageConnectionSubtitle"] = "Connect VoxClick to a model provider and tune how the session runs.",
            ["settings.pagePhone"] = "Phone",
            ["settings.pagePhoneSubtitle"] = "Configure the Android companion bridge. The hub is reachable on the LAN only when the brain is started with --phone-port N; otherwise it is loopback-only, reachable only from this machine.",
            ["settings.pagePhoneCompanionSubtitle"] = "Android companion: open Zomato on my phone, send messages, and report results.",
            ["settings.pagePermissions"] = "Permissions",
            ["settings.pagePermissionsSubtitle"] = "Audio input, microphone access and what VoxClick may inspect.",
            ["settings.pagePreferences"] = "Preferences",
            ["settings.pagePreferencesSubtitle"] = "Startup, updates, voice behaviour and how VoxClick interacts with your desktop.",
            ["settings.pagePractice"] = "Practice",
            ["settings.pagePracticeSubtitle"] = "A safe sandbox for trying commands without touching other apps.",
            ["settings.pageHistory"] = "History",
            ["settings.pageHistorySubtitle"] = "Recent commands and how they finished.",
            ["settings.pageAppNotes"] = "App Notes",
            ["settings.pageAppNotesSubtitle"] = "Per-app notes and context.",
            ["settings.pageReminders"] = "Reminders & Schedules",
            ["settings.pageRemindersSubtitle"] = "Reminders fire without a model. Scheduled tasks ask the brain at due time, and approvals still apply.",
            ["settings.pageMemory"] = "Memory",
            ["settings.pageMemorySubtitle"] = "Long-term facts VoxClick remembers across sessions. Answers always cite a source and abstain when memory is empty.",
            ["settings.pageGeneral"] = "General",
            ["settings.pageGeneralSubtitle"] = "Startup, companion and guide-mode behaviour.",
            ["settings.pageModels"] = "Models",
            ["settings.pageModelsSubtitle"] = "Pick a model provider and manage API keys stored on this PC.",
            ["settings.pageVoice"] = "Voice",
            ["settings.pageVoiceSubtitle"] = "Choose how VoxClick hears you and speaks back.",
            ["settings.pageSafety"] = "Safety",
            ["settings.pageSafetySubtitle"] = "Approval rules, countdowns and limits that stay active in every mode.",
            ["settings.pagePrivacy"] = "Privacy",
            ["settings.pagePrivacySubtitle"] = "Control what VoxClick captures and shares.",
            ["settings.pageShortcuts"] = "Shortcuts",
            ["settings.pageShortcutsSubtitle"] = "Global keys that work from any app.",
            ["settings.pageAdvanced"] = "Advanced",
            ["settings.pageAdvancedSubtitle"] = "Network endpoints and reset controls for troubleshooting.",

            ["commandbox.title"] = "VoxClick Command Box",
            ["commandbox.placeholder"] = "Ask VoxClick...",
            ["commandbox.settings"] = "Settings",
            ["commandbox.send"] = "Send",
            ["commandbox.sendTip"] = "Send (Enter)",
            ["commandbox.region"] = "Select a screen region for the next request",
            ["commandbox.image"] = "Attach a reference image to the next request",
            ["commandbox.activity"] = "Activity",
            ["commandbox.activityHint"] = "Recent and running",
            ["commandbox.history"] = "Run history",
            ["commandbox.today"] = "Today",
            ["commandbox.apps"] = "Apps",
            ["commandbox.notConnected"] = "Not connected",
            ["commandbox.approvalSmart"] = "Approval: smart",
            ["commandbox.approvalEvery"] = "Approval: every action",
            ["commandbox.approvalNever"] = "Approval: never ask",
            ["commandbox.approvalTip"] = "Click to switch approval mode: smart -> every -> never",
            ["commandbox.permissionNeeded"] = "Permission needed",
            ["commandbox.restarted"] = "Restarted task resumed",
            ["commandbox.recovered"] = "Previous task recovered",
            ["commandbox.whatShould"] = "What should VoxClick do?",
            ["commandbox.emptySubtitle"] = "Type a command or press the mic. Recent tasks and examples show up here.",
            ["commandbox.modeDryRun"] = "Shows what VoxClick would do without touching your screen.",
            ["commandbox.modeBackground"] = "Runs quietly in the background without stealing focus.",
            ["commandbox.modeDrive"] = "Takes over the mouse and keyboard to finish the task.",
            ["commandbox.modeGuide"] = "Points to the next step and waits for you.",

            ["runhistory.title"] = "VoxClick History",
            ["shortcutpicker.clear"] = "Clear",
            ["shortcutpicker.save"] = "Save",
            ["shortcutpicker.cancel"] = "Cancel",

            ["voice.title"] = "VoxClick Voice",
            ["voice.listening"] = "Listening",
            ["voice.release"] = "Release to send",
            ["voice.thinking"] = "Thinking",
            ["voice.acting"] = "Acting",
            ["voice.answer"] = "Answer",
            ["voice.stopHint"] = "Esc Esc to stop",

            ["commandbox.modeDryRunName"] = "Dry run",
            ["commandbox.modeBackgroundName"] = "Background",
            ["commandbox.modeDriveName"] = "Drive",
            ["commandbox.modeGuideName"] = "Guide",
            ["commandbox.voiceTip"] = "Voice ({0})",
            ["commandbox.stopListening"] = "Stop listening ({0})",
            ["commandbox.ready"] = "Ready",
            ["commandbox.running"] = "{0} running",
            ["commandbox.runningParallel"] = "{0} running in parallel",
            ["commandbox.listening"] = "Listening... Speak now!",
            ["commandbox.speakNow"] = "Speak now...",
            ["commandbox.listeningDevice"] = "Listening · {0}",
            ["commandbox.transcribing"] = "Transcribing...",
            ["commandbox.working"] = "Working...",
            ["commandbox.micUnavailable"] = "Microphone unavailable.",
            ["commandbox.micDisconnected"] = "Microphone disconnected. Reconnect it and try again.",
            ["commandbox.didntCatch"] = "Didn't catch that. Try again.",
            ["commandbox.micError"] = "Mic: {0}",
            ["commandbox.noSpeechDevice"] = "Sound detected on {0} but no words. Try speaking closer.",
            ["commandbox.noSoundDevice"] = "No sound from {0}. Check Settings → Permissions → Audio Input.",
            ["commandbox.heardNoWords"] = "Heard sound, no words — try again",
            ["commandbox.didntHear"] = "Didn't hear anything — check microphone",
            ["commandbox.resumedSafely"] = "Resumed safely: ",
            ["commandbox.notReplayed"] = "Not replayed (side effects): ",
            ["commandbox.task"] = "Task",
            ["commandbox.backgroundPrefix"] = "Background · ",
            ["commandbox.unknown"] = "Unknown",
            ["commandbox.connecting"] = "Connecting...",
            ["commandbox.connected"] = "Connected",
            ["commandbox.connectionLost"] = "Connection lost",
            ["commandbox.imageTooLarge"] = "Reference image is larger than 8 MB.",
            ["commandbox.attachFailed"] = "Could not attach image: {0}",
            ["commandbox.exampleOne"] = "Summarize what's on my screen",
            ["commandbox.exampleTwo"] = "Open Notepad and type hello",
            ["commandbox.exampleThree"] = "Click the first search result",

            ["tray.open"] = "Open VoxClick",
            ["tray.today"] = "Today...",
            ["tray.apps"] = "Apps...",
            ["tray.settings"] = "Settings...",
            ["tray.quit"] = "Quit VoxClick",

            ["settings.navActivity"] = "Activity",
            ["settings.pageActivity"] = "Activity & Approvals",
            ["settings.pageActivitySubtitle"] = "Recent tasks, routine runs, failures, and scoped tool allowances.",
            ["activity.filterAll"] = "All",
            ["activity.filterFailed"] = "Failed",
            ["activity.filterRoutines"] = "Routines",
            ["activity.filterApprovals"] = "Approvals",
            ["activity.alwaysAllowed"] = "Always allowed tools",
            ["activity.revoke"] = "Revoke",
            ["activity.runAgain"] = "Run again",
            ["activity.clear"] = "Clear activity",
            ["activity.empty"] = "No activity recorded yet.",
            ["activity.emptyApprovals"] = "No scoped allowances saved.",
            ["confirm.alwaysAllow"] = "Always allow this tool",
            ["settings.navMemoryPrivacy"] = "Memory & Privacy",
            ["settings.pageMemoryPrivacy"] = "Memory & Privacy Center",
            ["settings.pageMemoryPrivacySubtitle"] = "Everything VoxClick knows, sends, and stores locally.",
            ["privacy.whatLeaves"] = "What leaves this computer",
            ["privacy.rememberedFacts"] = "Remembered facts",
            ["privacy.perAppNotes"] = "Per-app notes",
            ["privacy.localData"] = "Local data",
            ["privacy.openFolder"] = "Open data folder",
            ["privacy.clearUsage"] = "Clear usage",
            ["privacy.clearActivity"] = "Clear activity",
            ["models.fallbackProviders"] = "Fallback providers (comma-separated)",
            ["models.offlineProvider"] = "Offline fallback provider (local only)",
        };

    private static Dictionary<string, string>? _active;
    private static string _culture = "";

    /// <summary>The locale the UI is showing; empty means English.</summary>
    public static string Culture => _culture;

    public static string Get(string key)
    {
        if (_active is not null && _active.TryGetValue(key, out var value) && value.Length > 0)
        {
            return value;
        }

        return English.TryGetValue(key, out var english) ? english : key;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>
    /// Loads <paramref name="culture"/>'s map (e.g. <c>de</c>). A regional tag
    /// like <c>hi-IN</c> falls back to its base language. Unknown or empty
    /// culture falls back to English. Returns the culture now in use.
    /// </summary>
    public static string Use(string culture)
    {
        _active = null;
        _culture = "";
        if (string.IsNullOrWhiteSpace(culture))
        {
            return _culture;
        }

        culture = culture.Trim();
        foreach (var candidate in Candidates(culture))
        {
            var path = MapPath(candidate);
            try
            {
                if (path is null || !File.Exists(path))
                {
                    continue;
                }

                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (parsed is { Count: > 0 })
                {
                    _active = new Dictionary<string, string>(parsed, StringComparer.Ordinal);
                    _culture = candidate;
                    return _culture;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // A broken translation must never break the window.
                _active = null;
                _culture = "";
            }
        }

        return _culture;
    }

    private static IEnumerable<string> Candidates(string culture)
    {
        yield return culture;
        var dash = culture.IndexOf('-');
        if (dash > 0)
        {
            yield return culture[..dash];
        }
    }

    /// <summary>Where a language's map is looked up next to the executable.</summary>
    public static string? MapPath(string culture)
    {
        if (!IsLanguageTag(culture))
        {
            return null;
        }

        return Path.Combine(AppContext.BaseDirectory, "Assets", "Loc", culture + ".json");
    }

    /// <summary>
    /// True for a bare language tag (<c>de</c>, <c>pt-BR</c>): ascii letters,
    /// an optional dash and region. The tag becomes a file name, so anything
    /// with a separator, a dot or a colon is refused before it is joined.
    /// </summary>
    public static bool IsLanguageTag(string culture)
    {
        if (string.IsNullOrEmpty(culture) || culture.Length > 16)
        {
            return false;
        }

        foreach (var part in culture.Split('-'))
        {
            if (part.Length is < 1 or > 8)
            {
                return false;
            }

            foreach (var c in part)
            {
                if (!char.IsAsciiLetter(c))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
