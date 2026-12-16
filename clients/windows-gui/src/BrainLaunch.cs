using System;
using System.Collections.Generic;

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
            "openai" => new ProviderInfo("OpenAI", "openai", "OPENAI_API_KEY", "gpt-6-luna"),
            "anthropic" => new ProviderInfo("Anthropic", "anthropic", "ANTHROPIC_API_KEY", "claude-haiku-5-5"),
            "gemini" => new ProviderInfo("Google Gemini", "gemini", "GEMINI_API_KEY", "gemini-3.1-flash-lite"),
            "openrouter" => new ProviderInfo("OpenRouter", "openrouter", "OPENROUTER_API_KEY", "anthropic/claude-haiku-5.5"),
            "gemini-live" => new ProviderInfo("Google Gemini Live", "gemini-live", "GEMINI_API_KEY", "gemini-2.5-flash-live"),
            "google gemini" => new ProviderInfo("Google Gemini", "gemini", "GEMINI_API_KEY", "gemini-3.1-flash-lite"),
            "lm studio" => new ProviderInfo("LM Studio (local)", "lmstudio", null, "local-model"),
            "ollama (local)" => new ProviderInfo("Ollama (local)", "ollama", null, "llama3.1"),
            "vercel ai gateway" => new ProviderInfo("Vercel AI Gateway", "vercel", "AI_GATEWAY_API_KEY", "vercel/llama-3.1-70b"),
            "deepseek" => new ProviderInfo("DeepSeek", "deepseek", "DEEPSEEK_API_KEY", "deepseek-flash"),
            "vercel" => new ProviderInfo("Vercel AI Gateway", "vercel", "AI_GATEWAY_API_KEY", "vercel/llama-3.1-70b"),
            "ollama" => new ProviderInfo("Ollama (local)", "ollama", null, "llama3.1"),
            "lmstudio" => new ProviderInfo("LM Studio (local)", "lmstudio", null, "local-model"),
            "vllm" => new ProviderInfo("vLLM (local)", "vllm", null, "local-model"),
            "chatgpt" => new ProviderInfo("ChatGPT Plan", "chatgpt", null, "chatgpt"),
            "demo" => new ProviderInfo("Demo", "fake", null, "demo"),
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

    public record ProviderInfo(string Name, string Vendor, string? KeyAccount, string DefaultModel);
}