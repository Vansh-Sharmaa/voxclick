using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VoxClick.Windows;

public static class Disclosure
{
    public static string ProviderToCompany(string provider)
    {
        return provider.ToLower() switch
        {
            "openai" => "OpenAI",
            "anthropic" => "Anthropic",
            "gemini" => "Google",
            "gemini-live" => "Google",
            "gemini-computer-use" => "Google",
            "openrouter" => "OpenRouter",
            "opencode" or "opencode zen" or "opencode (free)" or "opencode-zen" or "zen" => "OpenCode Zen (opencode.ai)",
            "deepseek" => "DeepSeek",
            "vercel" => "Vercel",
            "ollama" => "Local (Ollama)",
            "lmstudio" => "Local (LM Studio)",
            "vllm" => "Local (vLLM)",
            "chatgpt" => "OpenAI (ChatGPT Plan)",
            "demo" => "Local (Demo)",
            "fake" => "Local (Demo)",
            "local" or "local-only" or "local-live" or "offline" => "Local (this PC)",
            "openai-compatible" or "9router" or "9router (openai-compatible)" => "Your local router (9Router/custom endpoint)",
            "openai-compatible (custom)" => "Your custom endpoint",
            _ => provider
        };
    }

    public static string[] Recipients(string provider, string model, string? liveProvider, bool openAIKey, string? localBaseUrl, bool voiceLocal)
    {
        var list = new List<string> { ProviderToCompany(provider) };
        
        if (!string.IsNullOrEmpty(liveProvider))
        {
            list.Add(ProviderToCompany(liveProvider.Split(':')[0]));
        }
        
        if (openAIKey && !voiceLocal)
        {
            list.Add("OpenAI");
        }
        
        return list.Distinct().ToArray();
    }

    public static string FirstRun(string[] recipients, bool voiceLocal, bool memoryOn)
    {
        var sb = new StringBuilder();
        sb.AppendLine("VoxClick sends your screen, your voice and the text of the app you are using to:");
        sb.AppendLine();
        
        foreach (var r in recipients)
        {
            sb.AppendLine($"  • {r}");
        }
        
        sb.AppendLine();
        sb.AppendLine("while it is running.");
        sb.AppendLine();
        sb.AppendLine("You can change this in Settings > Privacy.");
        sb.AppendLine();
        
        if (voiceLocal)
        {
            sb.AppendLine("Voice stays on this Mac: speech-to-text runs locally, no audio leaves this computer.");
            sb.AppendLine();
        }
        
        if (memoryOn)
        {
            sb.AppendLine("Per-app notes are sent with requests while that app is in front.");
            sb.AppendLine();
        }
        
        sb.AppendLine("Accept to continue.");
        return sb.ToString();
    }

    public static string Indicator(string captureMode, string? targetApp, string[] recipients, bool active, bool voiceLocal)
    {
        var capture = captureMode == "app" && !string.IsNullOrEmpty(targetApp) 
            ? $"app: {targetApp}" 
            : "screen";
        
        var recip = string.Join(", ", recipients);
        
        if (active)
        {
            return $"{capture} → {recip}";
        }
        else
        {
            return $"Shared with {recip} when you ask";
        }
    }

    public static string MenuBarTitle(string captureMode, string? targetApp, string[] recipients, bool active)
    {
        if (!active) return "VoxClick";
        
        var capture = captureMode == "app" && !string.IsNullOrEmpty(targetApp) 
            ? targetApp 
            : "Screen";
        
        var recip = string.Join(", ", recipients);
        return $"{capture} → {recip}";
    }

    public static string NewRecipientsLine(string[] unaccepted)
    {
        if (unaccepted.Length == 0) return "";
        return $"New since you last agreed: {string.Join(", ", unaccepted)}";
    }

    public static string BaseUrl(string vendor, IDictionary<string, string> env, string? configText)
    {
        var upper = vendor.ToUpper().Replace('-', '_');
        foreach (var envKey in new[] { "VOXCLICK_" + upper + "_BASE_URL", upper + "_BASE_URL" })
        {
            if (env.TryGetValue(envKey, out var url) && !string.IsNullOrWhiteSpace(url)) return url;
        }
        
        if (!string.IsNullOrEmpty(configText))
        {
            // Simple TOML parsing for base_url
            foreach (var line in configText.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("base_url") && trimmed.Contains('='))
                {
                    var parts = trimmed.Split('=', 2);
                    if (parts.Length == 2)
                    {
                        var value = parts[1].Trim().Trim('"', '\'');
                        if (!string.IsNullOrEmpty(value)) return value;
                    }
                }
            }
        }
        
        return vendor.ToLower() switch
        {
            "ollama" => BrainLaunch.BaseUrlForProvider("ollama"),
            "lmstudio" => BrainLaunch.BaseUrlForProvider("lmstudio"),
            "vllm" => BrainLaunch.BaseUrlForProvider("vllm"),
            _ => null
        } is { Length: > 0 } catalogUrl ? catalogUrl : null;
    }

    public static string NotesRecipient(string provider, string model, string? localBaseUrl)
    {
        return ProviderToCompany(provider);
    }
}