using System;
using System.Collections.Generic;
using System.Linq;

namespace Freefall.Windows;

public static class BrainLaunch
{
    public static string DefaultBrainUrl => "ws://127.0.0.1:8765/v1/session";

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

    public static ProviderInfo? ProviderForName(string name)
    {
        return (name ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "openai" => new ProviderInfo("OpenAI", "openai", "OPENAI_API_KEY", "gpt-6-luna", "https://api.openai.com/v1"),
            "anthropic" => new ProviderInfo("Anthropic", "anthropic", "ANTHROPIC_API_KEY", "claude-haiku-5-5", "https://api.anthropic.com/v1"),
            "gemini" => new ProviderInfo("Google Gemini", "gemini", "GEMINI_API_KEY", "gemini-3.1-flash-lite", "https://generativelanguage.googleapis.com/v1beta"),
            "openrouter" => new ProviderInfo("OpenRouter", "openrouter", "OPENROUTER_API_KEY", "anthropic/claude-haiku-5.5", "https://openrouter.ai/api/v1"),
            "gemini-live" => new ProviderInfo("Google Gemini Live", "gemini-live", "GEMINI_API_KEY", "gemini-2.5-flash-live", "https://generativelanguage.googleapis.com/v1beta"),
            "google gemini" => new ProviderInfo("Google Gemini", "gemini", "GEMINI_API_KEY", "gemini-3.1-flash-lite", "https://generativelanguage.googleapis.com/v1beta"),
            "lm studio" => new ProviderInfo("LM Studio (local)", "lmstudio", null, "local-model", "http://localhost:1234/v1"),
            "ollama (local)" => new ProviderInfo("Ollama (local)", "ollama", null, "llama3.1", "http://localhost:11434/v1"),
            "vercel ai gateway" => new ProviderInfo("Vercel AI Gateway", "vercel", "AI_GATEWAY_API_KEY", "vercel/llama-3.1-70b", "https://ai-gateway.vercel.sh/v1"),
            "deepseek" => new ProviderInfo("DeepSeek", "deepseek", "DEEPSEEK_API_KEY", "deepseek-flash", "https://api.deepseek.com/v1"),
            "vercel" => new ProviderInfo("Vercel AI Gateway", "vercel", "AI_GATEWAY_API_KEY", "vercel/llama-3.1-70b", "https://ai-gateway.vercel.sh/v1"),
            "ollama" => new ProviderInfo("Ollama (local)", "ollama", null, "llama3.1", "http://localhost:11434/v1"),
            "lmstudio" => new ProviderInfo("LM Studio (local)", "lmstudio", null, "local-model", "http://localhost:1234/v1"),
            "vllm" => new ProviderInfo("vLLM (local)", "vllm", null, "local-model", "http://localhost:8000/v1"),
            // Dynamic OpenAI-compatible endpoints: the URL/model/key are the
            // user's (Settings or env), these are only sensible defaults.
            // 9Router (localhost:20128) is one such server; the model id is
            // whatever the router/combo exposes, discovered from /v1/models.
            "9router" or "9router (openai-compatible)" or "9 router" =>
                new ProviderInfo("9Router (OpenAI-compatible)", "openai-compatible", "OPENAI_COMPATIBLE_API_KEY", "", "http://localhost:20128/v1"),
            "openai-compatible" or "openai compatible" or "custom (openai-compatible)" or
            "openai-compatible (custom)" or "custom" =>
                new ProviderInfo("OpenAI-compatible (custom)", "openai-compatible", "OPENAI_COMPATIBLE_API_KEY", "", "http://localhost:8000/v1"),
            "chatgpt" => new ProviderInfo("ChatGPT Plan", "chatgpt", null, "chatgpt"),
            "demo" => new ProviderInfo("Demo", "fake", null, "demo"),
            "local" or "local only" or "local-only" or "offline" or "local only (no key, no network)" =>
                new ProviderInfo("Local only", "local", null, ""),
            _ => null
        };
    }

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
        return ProviderForName(provider)?.DefaultModel ?? "anthropic/claude-haiku-5.5";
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