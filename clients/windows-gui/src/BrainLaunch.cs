using System;
using System.Collections.Generic;
using System.Linq;

namespace VoxClick.Windows;

public static class BrainLaunch
{
    public static string DefaultBrainUrl => ProviderCatalog.BrainUrl;

    public static string SessionUrl(string brainUrl)
    {
        if (string.IsNullOrWhiteSpace(brainUrl)) return DefaultBrainUrl;
        
        if (!brainUrl.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) &&
            !brainUrl.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            brainUrl = "ws://" + brainUrl;
        }
        
        if (!brainUrl.EndsWith("/v1/session", StringComparison.OrdinalIgnoreCase))
        {
            brainUrl = brainUrl.TrimEnd('/') + "/v1/session";
        }
        
        return brainUrl;
    }

    public static bool IsLocalEndpoint(string url)
    {
        try
        {
            var uri = new Uri(url);
            return uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || 
                   uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// A provider by the name the app shows (or its id/vendor/alias), from the
    /// shared catalog in providers.json. Null when the catalog does not know it.
    /// </summary>
    public static ProviderInfo? ProviderForName(string name)
    {
        var entry = ProviderCatalog.Find(name);
        if (entry == null) return null;
        return new ProviderInfo(entry.Name, entry.Vendor, entry.KeyAccount, entry.DefaultModel, entry.BaseUrl);
    }

    /// <summary>Base URL for a provider from the catalog ("" when it has none).</summary>
    public static string BaseUrlForProvider(string name) => ProviderCatalog.Find(name)?.BaseUrl ?? "";

    /// <summary>The model suggestions for a provider from the catalog.</summary>
    public static IReadOnlyList<string> ModelSuggestionsForProvider(string name) =>
        ProviderCatalog.Find(name)?.ModelSuggestions ?? Array.Empty<string>();

    /// <summary>Display name from the catalog (keeps old saved names working as aliases).</summary>
    public static string CanonicalProviderName(string? name) =>
        ProviderCatalog.Find(name)?.Name ?? (name ?? string.Empty).Trim();

    private static readonly HashSet<string> NonPlannerProviderIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "gemini-live", "gemini-computer-use", "whisper-local", "deepgram", "typesafe", "dashscope", "dexter",
    };

    /// <summary>
    /// Providers the GUI offers for the vision/planner model, in catalog
    /// order. Built from the shared providers.json so the Connection, Models
    /// and Onboarding screens never drift from the brain.
    /// </summary>
    public static IReadOnlyList<string> PlannerProviderNames =>
        ProviderCatalog.Current.Providers
            .Where(e => e.Id.Length > 0 && !NonPlannerProviderIds.Contains(e.Id))
            .Select(e => e.Name)
            .ToArray();

    /// <summary>
    /// The "vendor:model" line the brain is started with. The app shows names
    /// ("LM Studio", "Google Gemini"); the brain knows vendors, so the name is
    /// translated here rather than passed through and refused.
    /// </summary>
    public static string ProviderSpec(string provider, string model)
    {
        var vendor = ProviderForName(provider)?.Vendor
                     ?? (provider ?? string.Empty).Trim().ToLowerInvariant();
        var trimmed = (model ?? string.Empty).Trim();
        return string.IsNullOrEmpty(trimmed) ? vendor : $"{vendor}:{trimmed}";
    }

    public static string DefaultModelForProvider(string provider)
    {
        var known = ProviderForName(provider)?.DefaultModel;
        if (!string.IsNullOrEmpty(known)) return known;
        // Unknown provider: fall back to the catalog's default planner model.
        var spec = ProviderCatalog.Current.DefaultProvider;
        var colon = spec.IndexOf(':');
        return colon >= 0 ? spec[(colon + 1)..] : "";
    }

    public static string[] BrainKeyAccounts(string provider, string liveProvider)
    {
        var accounts = new List<string>();
        
        var p = ProviderForName(provider);
        if (p?.KeyAccount != null) accounts.Add(p.KeyAccount);
        
        var lp = ProviderForName(liveProvider.Split(':')[0]);
        if (lp?.KeyAccount != null && !accounts.Contains(lp.KeyAccount)) accounts.Add(lp.KeyAccount);
        
        // OpenAI for speech-to-text and safety
        if (!accounts.Contains("OPENAI_API_KEY")) accounts.Add("OPENAI_API_KEY");
        
        return accounts.ToArray();
    }

    public static string ExternalBrainNote(string brainUrl, string provider, bool keySaved)
    {
        var p = ProviderForName(provider);
        if (p == null) return $"Brain at {brainUrl}";
        
        if (p.KeyAccount == null)
        {
            return $"Using external brain at {brainUrl} with {p.Name} (no key needed).";
        }
        
        return keySaved
            ? $"Using external brain at {brainUrl} with {p.Name}. Key is in Windows Credential Manager."
            : $"Using external brain at {brainUrl} with {p.Name}. WARNING: No {p.KeyAccount} saved, requests will fail.";
    }

    public static (bool needsChange, string action) SettingsChange(bool brainRunning, bool sessionOpen)
    {
        if (!brainRunning && !sessionOpen) return (false, "nothing");
        if (brainRunning && !sessionOpen) return (true, "reconnect");
        return (true, "restart");
    }

    public static string EffectiveMode(string requestedMode, string provider, bool driveConsent)
    {
        if (requestedMode == "drive" && !driveConsent) return "background";
        if (ProviderForName(provider)?.Name == "Demo") return "dry-run";
        return requestedMode;
    }

    // ---- speech (voice) settings passed to the brain as --stt / --stt-language ----

    /// <summary>Speech-to-text engines the Voice tab offers: label -> brain spec.</summary>
    public static readonly IReadOnlyDictionary<string, string> SpeechEngines = new Dictionary<string, string>
    {
        ["OpenAI · gpt-4o-mini-transcribe"] = "openai:gpt-4o-mini-transcribe",
        ["OpenAI · whisper-1"] = "openai:whisper-1",
        ["DeepSeek · asr"] = "deepseek:asr",
        ["Gemini · gemini-3.5-flash-lite"] = "gemini:gemini-3.5-flash-lite",
        ["Local Whisper server (127.0.0.1:8178)"] = "whisper-local",
        ["Parakeet v3 (on-device)"] = "parakeet:v3",
        ["Canary 180M Flash (on-device)"] = "canary:180m-flash",
        ["Whisper Small (on-device)"] = "whisper:small",
        ["Whisper Turbo (on-device)"] = "whisper:turbo"
    };

    public const string DefaultSpeechEngine = "openai:gpt-4o-mini-transcribe";

    /// <summary>Language picker label -> ISO 639-1 code ("" = detect).</summary>
    public static readonly IReadOnlyDictionary<string, string> SpeechLanguages = new Dictionary<string, string>
    {
        ["Auto"] = "",
        ["English"] = "en",
        ["Spanish"] = "es",
        ["French"] = "fr",
        ["German"] = "de",
        ["Portuguese"] = "pt",
        ["Chinese"] = "zh",
        ["Japanese"] = "ja",
        ["Korean"] = "ko",
        ["Arabic"] = "ar",
        ["Hindi"] = "hi",
        ["Russian"] = "ru"
    };

    /// <summary>The brain spec for the stored engine value (label or spec).</summary>
    public static string SpeechSpec(bool voiceLocal, string? engine)
    {
        if (voiceLocal) return "whisper-local";
        var value = (engine ?? string.Empty).Trim();
        if (SpeechEngines.TryGetValue(value, out var spec)) return spec;
        if (value.Contains(':')) return value;
        return DefaultSpeechEngine;
    }

    public static string SpeechEngineLabel(string? engine)
    {
        if (string.IsNullOrWhiteSpace(engine)) return SpeechEngines.Keys.First();
        if (SpeechEngines.ContainsKey(engine)) return engine;
        foreach (var pair in SpeechEngines)
        {
            if (pair.Value == engine) return pair.Key;
        }
        return SpeechEngines.Keys.First();
    }

    public static string SpeechLanguageCode(string? language)
    {
        var value = (language ?? string.Empty).Trim();
        if (value.Length == 0) return "";
        foreach (var pair in SpeechLanguages)
        {
            if (pair.Key.Equals(value, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        }
        if (value.Length is 2 or 3 && value.All(char.IsLetter)) return value.ToLowerInvariant();
        return "";
    }

    public static string SpeechLanguageLabel(string? code)
    {
        var value = SpeechLanguageCode(code);
        foreach (var pair in SpeechLanguages)
        {
            if (pair.Value == value) return pair.Key;
        }
        return "Auto";
    }

    public static string[] SpeechArguments(bool voiceLocal, string? engine, string? language)
    {
        var args = new List<string> { "--stt", SpeechSpec(voiceLocal, engine) };
        var code = SpeechLanguageCode(language);
        if (code.Length > 0)
        {
            args.Add("--stt-language");
            args.Add(code);
        }
        return args.ToArray();
    }

    /// <summary>--voice-profile for the brain; empty when the profile is off.</summary>
    public static string[] VoiceProfileArguments(bool conversation)
    {
        return conversation
            ? new[] { "--voice-profile", "conversation" }
            : Array.Empty<string>();
    }

    /// <summary>--voice-profile for the brain from a named preset (or fallback to bool).</summary>
    public static string[] VoiceStyleArguments(string? style, bool conversationFallback = false)
    {
        var clean = (style ?? "").Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(clean))
        {
            return new[] { "--voice-profile", clean };
        }
        return VoiceProfileArguments(conversationFallback);
    }

    /// <summary>--no-plans when the user turns typed plans off (the brain default is on).</summary>
    public static string[] PlansArguments(bool plans)
    {
        return plans ? Array.Empty<string>() : new[] { "--no-plans" };
    }

    /// <summary>
    /// The desktop app's wake listener is the single wake gate owner. The brain
    /// gate is disabled for GUI-launched brains so a wake phrase never starts a
    /// turn twice.
    /// </summary>
    public static string[] SingleWakeGateArguments() => new[] { "--no-wake-word" };

    public record ProviderInfo(string Name, string Vendor, string? KeyAccount, string DefaultModel, string DefaultBaseUrl = "");
}