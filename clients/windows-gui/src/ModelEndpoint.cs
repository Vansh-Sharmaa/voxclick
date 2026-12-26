using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VoxClick.Windows;

/// <summary>How the GUI vision/planner loop talks to the configured model.</summary>
public enum ModelProtocol
{
    /// <summary>Native Gemini generateContent (the historical GUI path).</summary>
    Gemini,

    /// <summary>Any OpenAI-compatible /chat/completions server (9Router,
    /// Ollama, LM Studio, vLLM, OpenRouter, OpenAI, DeepSeek, custom).</summary>
    OpenAICompatible,

    /// <summary>Native Anthropic Messages API (/messages).</summary>
    Anthropic,
}

/// <summary>
/// One fully-resolved model endpoint: everything the GUI loop needs, with no
/// provider baked in. Resolved dynamically per call from (in priority order)
/// environment overrides, the user's Settings (provider / model / base URL /
/// per-provider key), and finally the provider preset's defaults. A new
/// OpenAI-compatible server needs no new code — point BaseUrl at it.
/// </summary>
public sealed record ModelEndpoint(
    ModelProtocol Protocol,
    string Vendor,
    string BaseUrl,
    string ApiKey,
    string Model,
    bool RequiresApiKey,
    string Label)
{
    /// <summary>True when a call can actually be attempted.</summary>
    public bool Usable =>
        !string.IsNullOrWhiteSpace(Model) &&
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        (!RequiresApiKey || !string.IsNullOrWhiteSpace(ApiKey));

    /// <summary>Why this endpoint cannot be used yet (for user-facing hints), or "" when usable.</summary>
    public string UnusableReason =>
        Usable ? "" :
        string.IsNullOrWhiteSpace(Model) ? "No model selected. Type or discover a model id in Settings > Connection." :
        string.IsNullOrWhiteSpace(BaseUrl) ? "No endpoint URL. Set Base URL in Settings > Connection." :
        "No API key saved for this provider (Settings > Connection).";
}

/// <summary>
/// Pure resolution/translation helpers. Kept free of WinUI, Credential
/// Manager and network access so they are unit-testable and reusable;
/// callers inject secret/env lookups.
/// </summary>
public static class ModelEndpoints
{
    private static readonly HashSet<string> OpenAICompatibleVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        "openai", "openrouter", "deepseek", "vercel", "opencode", "ollama", "lmstudio",
        "vllm", "openai-compatible", "9router",
    };

    /// <summary>Local/self-hosted servers never require a key (one may still be sent when saved).
    /// OpenCode Zen is not keyless: its free tier is restricted to the OpenCode
    /// app, so external clients need an OpenCode Go / paid API key.</summary>
    private static readonly HashSet<string> KeylessVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        "ollama", "lmstudio", "vllm", "openai-compatible", "9router",
    };

    public static bool IsOpenAICompatibleVendor(string? vendor) =>
        !string.IsNullOrWhiteSpace(vendor) && OpenAICompatibleVendors.Contains(vendor.Trim());

    /// <summary>
    /// Normalizes a user-supplied base URL: trims, drops a trailing
    /// "/chat/completions" or "/models" the user may have pasted from a
    /// dashboard, and removes trailing slashes. "" stays "".
    /// </summary>
    public static string NormalizeBaseUrl(string? url)
    {
        var u = (url ?? "").Trim().TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/messages", "/models", "/v1/models" })
        {
            if (u.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                u = u[..^suffix.Length].TrimEnd('/');
                break;
            }
        }
        if (u.Equals("https://opencode.ai/zen/v1", StringComparison.OrdinalIgnoreCase) ||
            u.Equals("https://opencode.ai/inference/v1", StringComparison.OrdinalIgnoreCase))
        {
            u = "https://opencode.ai/inference/openai/v1";
        }
        return u;
    }

    /// <summary>
    /// Resolves the endpoint for the GUI loops.
    /// <paramref name="secretFor"/> returns a saved key by credential account
    /// name (or null); <paramref name="env"/> reads an environment variable.
    /// Environment overrides (VOXCLICK_PROVIDER / VOXCLICK_MODEL /
    /// VOXCLICK_BASE_URL / VOXCLICK_API_KEY, plus the brain's
    /// VOXCLICK_&lt;VENDOR&gt;_BASE_URL convention) win over Settings so a
    /// user can repoint without touching the UI. VOXCLICK_VISION_MODEL, the
    /// pre-existing override, still wins for the model name on Gemini.
    /// </summary>
    public static ModelEndpoint Resolve(
        string? providerName,
        string? configuredModel,
        string? configuredBaseUrl,
        string? settingsApiKey,
        Func<string, string?> secretFor,
        Func<string, string?> env,
        bool ignoreEnvOverrides = false)
    {
        secretFor ??= _ => null;
        env ??= name => Environment.GetEnvironmentVariable(name);

        var envProvider = ignoreEnvOverrides ? null : env("VOXCLICK_PROVIDER");
        var effectiveProvider = !string.IsNullOrWhiteSpace(envProvider) ? envProvider : providerName;
        var info = BrainLaunch.ProviderForName(effectiveProvider ?? "");
        var vendor = info?.Vendor
            ?? (effectiveProvider ?? "").Trim().ToLowerInvariant().Replace(" ", "-");
        if (vendor.StartsWith("9router")) vendor = "openai-compatible";

        string EnvOr(params string[] names)
        {
            if (ignoreEnvOverrides) return "";
            foreach (var n in names)
            {
                var v = env(n);
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return "";
        }

        var envVendorKey = "VOXCLICK_" + vendor.ToUpperInvariant().Replace("-", "_") + "_BASE_URL";
        var envBaseUrl = EnvOr("VOXCLICK_BASE_URL", envVendorKey);
        var baseUrl = NormalizeBaseUrl(
            envBaseUrl.Length > 0 ? envBaseUrl :
            !string.IsNullOrWhiteSpace(configuredBaseUrl) ? configuredBaseUrl :
            info?.DefaultBaseUrl ?? "");

        var account = info?.KeyAccount;
        var apiKey = EnvOr("VOXCLICK_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey) && account != null)
        {
            var saved = secretFor(account);
            if (!string.IsNullOrWhiteSpace(saved)) apiKey = saved.Trim();
        }
        if (string.IsNullOrWhiteSpace(apiKey) && vendor.Equals("gemini", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(settingsApiKey))
        {
            // Legacy `ApiKey` setting was Gemini-only; never send it to a
            // different provider just because its own key is missing.
            apiKey = settingsApiKey.Trim();
        }
        // Brain-convention env key for this vendor (e.g. OPENAI_COMPATIBLE_API_KEY).
        if (!ignoreEnvOverrides && string.IsNullOrWhiteSpace(apiKey) && account != null)
        {
            var fromEnv = env(account);
            if (!string.IsNullOrWhiteSpace(fromEnv)) apiKey = fromEnv.Trim();
        }

        var protocol = vendor.Equals("anthropic", StringComparison.OrdinalIgnoreCase)
            ? ModelProtocol.Anthropic
            : IsOpenAICompatibleVendor(vendor) ? ModelProtocol.OpenAICompatible : ModelProtocol.Gemini;

        string model;
        if (protocol == ModelProtocol.Gemini)
        {
            // Historical behaviour: the GUI loop is pinned to the fast
            // flash-lite unless the user picked a flash-lite themselves or
            // set VOXCLICK_VISION_MODEL. AppState.ResolveVisionModel keeps
            // that contract (and its tests); reuse it here.
            var envVisionModel = EnvOr("VOXCLICK_VISION_MODEL");
            model = AppState.ResolveVisionModel(envVisionModel.Length > 0 ? envVisionModel : configuredModel);
            // A custom Gemini-compatible base (e.g. a router's /v1beta
            // surface) may serve non-Gemini model ids; honour an explicit
            // model from env/settings then.
            if (!string.IsNullOrWhiteSpace(baseUrl) &&
                !baseUrl.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(configuredModel))
            {
                model = configuredModel.Trim();
            }
        }
        else
        {
            var envModel = EnvOr("VOXCLICK_MODEL", "VOXCLICK_VISION_MODEL");
            model = envModel.Length > 0 ? envModel :
                !string.IsNullOrWhiteSpace(configuredModel) ? configuredModel.Trim() :
                info?.DefaultModel ?? "";
        }

        var requiresKey = !KeylessVendors.Contains(vendor);
        return new ModelEndpoint(
            protocol, vendor, baseUrl, apiKey.Trim(), model.Trim(),
            requiresKey, string.IsNullOrWhiteSpace(info?.Name) ? vendor : info!.Name);
    }

    /// <summary>Same provider/URL/key, with an explicit model override.</summary>
    public static ModelEndpoint WithModel(ModelEndpoint endpoint, string? model)
    {
        var trimmed = (model ?? "").Trim();
        return string.IsNullOrEmpty(trimmed) ? endpoint : endpoint with { Model = trimmed };
    }

    /// <summary>
    /// Reasoning models on OpenAI-compatible routers can spend the whole token
    /// budget on hidden reasoning and return the structured JSON in
    /// <c>reasoning_content</c> with an empty <c>content</c>. Suppress reasoning
    /// for JSON calls where the endpoint type is likely to accept it; callers
    /// cache a 400 rejection so each endpoint learns only once.
    /// </summary>
    public static bool SupportsReasoningEffort(ModelEndpoint endpoint)
    {
        var vendor = (endpoint.Vendor ?? "").Trim().ToLowerInvariant();
        if (vendor is "ollama" or "lmstudio" or "vllm") return false;
        if (vendor is "openai-compatible" or "9router" or "deepseek" or "opencode") return true;

        var model = (endpoint.Model ?? "").ToLowerInvariant();
        return model.Contains("deepseek", StringComparison.Ordinal) ||
            model.Contains("reasoner", StringComparison.Ordinal) ||
            model.Contains("thinking", StringComparison.Ordinal) ||
            model.Contains("qwq", StringComparison.Ordinal) ||
            model.Contains("qwen3", StringComparison.Ordinal) ||
            model.Contains("kimi-k2", StringComparison.Ordinal) ||
            model.Contains("glm-4.5", StringComparison.Ordinal) ||
            System.Text.RegularExpressions.Regex.IsMatch(model, @"(^|[-/])(o1|o3|o4|r1|gpt-5)([-/]|$)");
    }

    /// <summary>
    /// Translates a Gemini generateContent payload (the shape every GUI
    /// caller already builds) into an OpenAI-compatible chat-completions
    /// payload for <paramref name="endpoint"/>. Images become image_url
    /// data URLs; inline audio becomes input_audio (servers/models without
    /// audio input will reject that part — the caller can retry text-only).
    /// Returned as JSON with stream/m-token fields left to the transport.
    /// </summary>
    public static string ToOpenAIChatPayload(
        ModelEndpoint endpoint, string geminiPayloadJson, bool suppressReasoning = true)
    {
        var root = JsonNode.Parse(geminiPayloadJson) as JsonObject ?? new JsonObject();
        var messages = new JsonArray();

        var systemText = string.Join("\n", PartsText(root["systemInstruction"]?["parts"] as JsonArray));
        if (systemText.Length > 0)
        {
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = systemText });
        }

        if (root["contents"] is JsonArray contents)
        {
            foreach (var content in contents.OfType<JsonObject>())
            {
                var role = content["role"]?.GetValue<string>() ?? "user";
                var parts = content["parts"] as JsonArray;
                var textParts = PartsText(parts);
                var hasMedia = parts != null && parts.OfType<JsonObject>().Any(p => p["inlineData"] != null);
                JsonNode contentNode;
                if (!hasMedia)
                {
                    contentNode = JsonValue.Create(string.Join("\n", textParts));
                }
                else
                {
                    var arr = new JsonArray();
                    foreach (var t in textParts.Where(t => t.Length > 0))
                    {
                        arr.Add(new JsonObject { ["type"] = "text", ["text"] = t });
                    }
                    if (parts != null)
                    {
                        foreach (var part in parts.OfType<JsonObject>())
                        {
                            var data = part["inlineData"] as JsonObject;
                            if (data == null) continue;
                            var mime = data["mimeType"]?.GetValue<string>() ?? "image/jpeg";
                            var b64 = data["data"]?.GetValue<string>() ?? "";
                            if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                            {
                                arr.Add(new JsonObject
                                {
                                    ["type"] = "image_url",
                                    ["image_url"] = new JsonObject { ["url"] = $"data:{mime};base64,{b64}" },
                                });
                            }
                            else if (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                            {
                                var format = mime.Contains("wav", StringComparison.OrdinalIgnoreCase) ? "wav"
                                    : mime.Contains("mp3", StringComparison.OrdinalIgnoreCase) || mime.Contains("mpeg", StringComparison.OrdinalIgnoreCase) ? "mp3"
                                    : "wav";
                                arr.Add(new JsonObject
                                {
                                    ["type"] = "input_audio",
                                    ["input_audio"] = new JsonObject { ["data"] = b64, ["format"] = format },
                                });
                            }
                        }
                    }
                    contentNode = arr;
                }
                messages.Add(new JsonObject { ["role"] = role, ["content"] = contentNode });
            }
        }

        var gen = root["generationConfig"] as JsonObject;
        var payload = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["messages"] = messages,
            ["temperature"] = gen?["temperature"]?.DeepClone() ?? JsonValue.Create(0.1),
        };
        if (gen?["maxOutputTokens"] != null) payload["max_tokens"] = gen["maxOutputTokens"]!.DeepClone();

        // Structured JSON: ask for it where the server is known to support
        // response_format; local Ollama/LM Studio compat layers vary, and
        // every GUI prompt already demands JSON-only, so skip it there.
        var wantsJson = gen?["responseMimeType"]?.GetValue<string>() == "application/json";
        if (wantsJson && !endpoint.Vendor.Equals("ollama", StringComparison.OrdinalIgnoreCase) &&
            !endpoint.Vendor.Equals("lmstudio", StringComparison.OrdinalIgnoreCase))
        {
            payload["response_format"] = new JsonObject { ["type"] = "json_object" };
        }
        if (wantsJson && suppressReasoning && SupportsReasoningEffort(endpoint))
        {
            payload["reasoning_effort"] = "none";
        }

        return payload.ToJsonString();
    }

    /// <summary>Translates a Gemini-shaped GUI payload into Anthropic Messages API JSON.</summary>
    public static string ToAnthropicMessagesPayload(ModelEndpoint endpoint, string geminiPayloadJson)
    {
        var root = JsonNode.Parse(geminiPayloadJson) as JsonObject ?? new JsonObject();
        var messages = new JsonArray();
        if (root["contents"] is JsonArray contents)
        {
            foreach (var content in contents.OfType<JsonObject>())
            {
                var role = content["role"]?.GetValue<string>() == "assistant" ? "assistant" : "user";
                var parts = content["parts"] as JsonArray;
                var blocks = new JsonArray();
                if (parts != null)
                {
                    foreach (var part in parts.OfType<JsonObject>())
                    {
                        var inline = part["inlineData"] as JsonObject;
                        if (inline != null)
                        {
                            var mime = inline["mimeType"]?.GetValue<string>() ?? "image/jpeg";
                            if (!mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) continue;
                            blocks.Add(new JsonObject
                            {
                                ["type"] = "image",
                                ["source"] = new JsonObject
                                {
                                    ["type"] = "base64",
                                    ["media_type"] = mime,
                                    ["data"] = inline["data"]?.GetValue<string>() ?? "",
                                },
                            });
                        }
                        else
                        {
                            var text = part["text"]?.GetValue<string>();
                            if (!string.IsNullOrEmpty(text))
                            {
                                blocks.Add(new JsonObject { ["type"] = "text", ["text"] = text });
                            }
                        }
                    }
                }
                if (blocks.Count == 0)
                {
                    blocks.Add(new JsonObject { ["type"] = "text", ["text"] = "" });
                }
                messages.Add(new JsonObject { ["role"] = role, ["content"] = blocks });
            }
        }

        var gen = root["generationConfig"] as JsonObject;
        var payload = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["max_tokens"] = gen?["maxOutputTokens"]?.DeepClone() ?? JsonValue.Create(1024),
            ["temperature"] = gen?["temperature"]?.DeepClone() ?? JsonValue.Create(0.1),
            ["messages"] = messages,
        };
        var systemText = string.Join("\n", PartsText(root["systemInstruction"]?["parts"] as JsonArray));
        if (systemText.Length > 0) payload["system"] = systemText;
        return payload.ToJsonString();
    }

    private static IEnumerable<string> PartsText(JsonArray? parts)
    {
        if (parts == null) yield break;
        foreach (var part in parts.OfType<JsonObject>())
        {
            var text = part["text"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(text)) yield return text!;
        }
    }

    /// <summary>One discovered model id.</summary>
    public sealed record DiscoveredModel(string Id, bool Vision, bool AudioInput);

    /// <summary>
    /// Parses an OpenAI-style GET /models response. Vision flags come from
    /// the router's capabilities extension when present (9Router emits
    /// capabilities.vision); unknown means "not advertised", treated as
    /// text-only for the vision filter so a coding-only model never
    /// silently replaces the screen planner.
    /// </summary>
    public static IReadOnlyList<DiscoveredModel> ParseModels(string modelsJson)
    {
        var result = new List<DiscoveredModel>();
        try
        {
            using var doc = JsonDocument.Parse(modelsJson);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                return result;
            }
            foreach (var item in data.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;
                var vision = false;
                var audio = false;
                if (item.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Object)
                {
                    vision = caps.TryGetProperty("vision", out var v) && v.ValueKind == JsonValueKind.True;
                    audio = caps.TryGetProperty("audioInput", out var a) && a.ValueKind == JsonValueKind.True;
                }
                // OpenCode advertises modalities.input (e.g. "text", "image/png",
                // "audio/wav") instead of the capabilities object.
                if (item.TryGetProperty("modalities", out var modalities) &&
                    modalities.ValueKind == JsonValueKind.Object &&
                    modalities.TryGetProperty("input", out var inputs) &&
                    inputs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var input in inputs.EnumerateArray())
                    {
                        if (input.ValueKind != JsonValueKind.String) continue;
                        var kind = input.GetString() ?? "";
                        if (kind.Equals("image", StringComparison.OrdinalIgnoreCase) ||
                            kind.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        {
                            vision = true;
                        }
                        else if (kind.Equals("audio", StringComparison.OrdinalIgnoreCase) ||
                                 kind.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                        {
                            audio = true;
                        }
                    }
                }
                result.Add(new DiscoveredModel(id!.Trim(), vision, audio));
            }
        }
        catch (JsonException)
        {
            // Not a models document: return what we have (nothing).
        }
        return result;
    }

    /// <summary>Strips a ```json fence a chat model may wrap around its JSON reply.</summary>
    public static string StripCodeFence(string text)
    {
        var t = (text ?? "").Trim();
        if (!t.StartsWith("```", StringComparison.Ordinal)) return t;
        var end = t.Length;
        if (t.EndsWith("```", StringComparison.Ordinal) && t.Length > 3) end -= 3;
        var body = t[3..end];
        if (body.StartsWith("json", StringComparison.OrdinalIgnoreCase)) body = body[4..];
        return body.Trim();
    }

    /// <summary>
    /// Some reasoning routers place the whole structured answer in
    /// reasoning_content and leave content empty. Salvage only a standalone
    /// JSON object/array (optionally fenced) and never expose prose reasoning.
    /// </summary>
    public static string SalvageStandaloneJson(string? reasoning)
    {
        var t = (reasoning ?? "").Trim();
        if (t.Length == 0) return "";
        var body = StripCodeFence(t).Trim();
        if (body.Length == 0 || (body[0] != '{' && body[0] != '[')) return "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? body : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }
}
