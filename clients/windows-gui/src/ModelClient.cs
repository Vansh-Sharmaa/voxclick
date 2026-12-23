using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Transport for whichever endpoint <see cref="ModelEndpoints.Resolve"/>
/// produced. Gemini keeps its native client (now base-URL aware); every
/// OpenAI-compatible server — 9Router, Ollama, LM Studio, vLLM, OpenRouter,
/// a custom URL — goes through one streaming /chat/completions path with a
/// non-streaming fallback, mirroring GeminiClient's contract: callers
/// always hand over a Gemini-shaped payload and get accumulated JSON text
/// back (with partial text streamed to the callback).
/// </summary>
internal static class ModelClient
{
    public sealed record ConnectionTestResult(bool Ok, bool AuthRejected, int StatusCode, string Message);

    /// <summary>
    /// Sends one tiny real chat request (not just GET /models) and reports
    /// whether inference actually works. The UI uses this for Test and before
    /// saving a key so a reachable metadata endpoint can never look "Ready"
    /// while chat itself is refused.
    /// </summary>
    public static async Task<ConnectionTestResult> TestConnectionAsync(ModelEndpoint endpoint, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Model))
        {
            return new ConnectionTestResult(false, false, 0, "No model selected. Type or discover a model id first.");
        }
        if (string.IsNullOrWhiteSpace(endpoint.BaseUrl))
        {
            return new ConnectionTestResult(false, false, 0, "No endpoint URL. Set Base URL first.");
        }

        try
        {
            if (endpoint.Protocol == ModelProtocol.Gemini)
            {
                return await TestGeminiAsync(endpoint, token).ConfigureAwait(false);
            }
            if (endpoint.Protocol == ModelProtocol.Anthropic)
            {
                return await TestAnthropicAsync(endpoint, token).ConfigureAwait(false);
            }
            return await TestOpenAICompatibleAsync(endpoint, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new ConnectionTestResult(false, false, 0, $"{EndpointName(endpoint)}: timed out. Check Base URL/network and try again.");
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(false, false, 0, $"Could not reach {endpoint.BaseUrl}: {Truncate(ex.Message, 180)}");
        }
    }

    private static async Task<ConnectionTestResult> TestOpenAICompatibleAsync(ModelEndpoint endpoint, CancellationToken token)
    {
        var url = ModelEndpoints.NormalizeBaseUrl(endpoint.BaseUrl) + "/chat/completions";
        var bearer = string.IsNullOrWhiteSpace(endpoint.ApiKey) ? null : endpoint.ApiKey.Trim();
        var raw = await PostJsonAsync(url, BuildTestChatPayload(endpoint.Model, useMaxCompletionTokens: false), bearer, token).ConfigureAwait(false);
        if (raw.StatusCode == 400 && raw.Detail.Contains("max_tokens", StringComparison.OrdinalIgnoreCase))
        {
            // Newer OpenAI reasoning models reject max_tokens in favour of max_completion_tokens.
            raw = await PostJsonAsync(url, BuildTestChatPayload(endpoint.Model, useMaxCompletionTokens: true), bearer, token).ConfigureAwait(false);
        }
        if (raw.TimedOut || raw.StatusCode == 0 || raw.StatusCode < 200 || raw.StatusCode >= 300)
        {
            return ClassifyFailure(endpoint, raw.StatusCode, raw.Detail, raw.TimedOut);
        }

        var (reply, bodyError) = ExtractChatReply(raw.Body);
        if (bodyError.Length > 0)
        {
            return ClassifyFailure(endpoint, raw.StatusCode, bodyError, timedOut: false);
        }
        return Success(endpoint, reply, raw.StatusCode);
    }

    private static async Task<ConnectionTestResult> TestGeminiAsync(ModelEndpoint endpoint, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(endpoint.ApiKey))
        {
            return new ConnectionTestResult(false, false, 0, "Enter a Gemini API key first.");
        }
        var baseUrl = GeminiBase(endpoint.BaseUrl);
        var url = $"{baseUrl}/models/{endpoint.Model}:generateContent?key={Uri.EscapeDataString(endpoint.ApiKey.Trim())}";
        var payload = new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray { new JsonObject { ["text"] = "Reply with OK." } },
                },
            },
            ["generationConfig"] = new JsonObject { ["maxOutputTokens"] = 16, ["temperature"] = 0 },
        }.ToJsonString();
        var raw = await PostJsonAsync(url, payload, bearer: null, token).ConfigureAwait(false);
        if (raw.TimedOut || raw.StatusCode == 0 || raw.StatusCode < 200 || raw.StatusCode >= 300)
        {
            return ClassifyFailure(endpoint, raw.StatusCode, raw.Detail, raw.TimedOut);
        }
        var (reply, bodyError) = ExtractGeminiReply(raw.Body);
        if (bodyError.Length > 0)
        {
            return ClassifyFailure(endpoint, raw.StatusCode, bodyError, timedOut: false);
        }
        return Success(endpoint, reply, raw.StatusCode);
    }

    private const string AnthropicVersion = "2023-06-01";

    private static async Task<ConnectionTestResult> TestAnthropicAsync(ModelEndpoint endpoint, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(endpoint.ApiKey))
        {
            return new ConnectionTestResult(false, false, 0, "Enter an Anthropic API key first.");
        }
        var url = endpoint.BaseUrl.TrimEnd('/') + "/messages";
        var payload = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["max_tokens"] = 16,
            ["temperature"] = 0,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "Reply with OK." } },
                },
            },
        }.ToJsonString();
        var headers = new Dictionary<string, string>
        {
            ["x-api-key"] = endpoint.ApiKey.Trim(),
            ["anthropic-version"] = AnthropicVersion,
        };
        var raw = await PostJsonAsync(url, payload, bearer: null, token, headers).ConfigureAwait(false);
        if (raw.TimedOut || raw.StatusCode == 0 || raw.StatusCode < 200 || raw.StatusCode >= 300)
        {
            return ClassifyFailure(endpoint, raw.StatusCode, raw.Detail, raw.TimedOut);
        }
        var (reply, bodyError) = ExtractAnthropicReply(raw.Body);
        if (bodyError.Length > 0)
        {
            return ClassifyFailure(endpoint, raw.StatusCode, bodyError, timedOut: false);
        }
        return Success(endpoint, reply, raw.StatusCode);
    }

    private static (string Reply, string Error) ExtractAnthropicReply(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                return ("", ExtractErrorMessage(error));
            }
            var sb = new StringBuilder();
            if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out var type) &&
                        type.ValueKind == JsonValueKind.String &&
                        type.GetString() == "text" &&
                        block.TryGetProperty("text", out var text) &&
                        text.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(text.GetString());
                    }
                }
            }
            return (sb.ToString(), "");
        }
        catch (JsonException)
        {
            return ("", Truncate(body, 160));
        }
    }

    private static string BuildTestChatPayload(string model, bool useMaxCompletionTokens)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["content"] = "Reply with OK." },
            },
            ["stream"] = false,
            ["temperature"] = 0,
        };
        payload[useMaxCompletionTokens ? "max_completion_tokens" : "max_tokens"] = 16;
        return payload.ToJsonString();
    }

    private sealed record RawReply(int StatusCode, string Body, string Detail, bool TimedOut);

    private static async Task<RawReply> PostJsonAsync(
        string url, string payloadJson, string? bearer, CancellationToken token,
        IDictionary<string, string>? headers = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(bearer))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }
        if (headers != null)
        {
            foreach (var header in headers)
            {
                req.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var resp = await GeminiClient.Shared.SendAsync(req, timeout.Token).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var detail = resp.IsSuccessStatusCode ? "" : ExtractBodyError(body);
            if (!resp.IsSuccessStatusCode && detail.Length == 0) detail = $"HTTP {(int)resp.StatusCode}";
            return new RawReply((int)resp.StatusCode, body, detail, false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new RawReply(0, "", "", true);
        }
        catch (HttpRequestException ex)
        {
            return new RawReply(0, "", ex.Message, false);
        }
    }

    internal static ConnectionTestResult ClassifyFailure(
        ModelEndpoint endpoint, int statusCode, string detail, bool timedOut)
    {
        var name = EndpointName(endpoint);
        if (timedOut)
        {
            return new ConnectionTestResult(false, false, 0, $"{name}: timed out. Check Base URL/network and try again.");
        }
        if (statusCode == 0)
        {
            return new ConnectionTestResult(false, false, 0,
                $"Could not reach {endpoint.BaseUrl}: {Truncate(detail.Length > 0 ? detail : "network error", 160)}");
        }

        var lower = (detail ?? "").ToLowerInvariant();
        var authSignal = statusCode is 401 or 403 ||
            lower.Contains("api_key_invalid") || lower.Contains("api key not valid") ||
            lower.Contains("invalid api key") || lower.Contains("invalid_api_key") ||
            lower.Contains("incorrect api key") || lower.Contains("unauthorized");
        var suffix = detail.Length > 0 && detail != $"HTTP {statusCode}"
            ? $" Server: {Truncate(detail, 160)}" : "";

        if (authSignal)
        {
            return new ConnectionTestResult(false, true, statusCode,
                $"{name}: API key rejected (HTTP {statusCode}). Check the key saved for {name}.{suffix}");
        }
        if (statusCode == 429)
        {
            if (endpoint.Vendor.Equals("opencode", StringComparison.OrdinalIgnoreCase))
            {
                var keyNote = string.IsNullOrWhiteSpace(endpoint.ApiKey)
                    ? "No OpenCode API key is saved, and "
                    : "";
                return new ConnectionTestResult(false, false, statusCode,
                    $"OpenCode Zen: HTTP 429 — {keyNote}free models only work inside the OpenCode app. Use an OpenCode Go/paid API key or switch provider.{suffix}");
            }
            if (lower.Contains("free allowance") || lower.Contains("free_tier_limit_reached"))
            {
                var resetWindow = Between(detail, "starts on ", " UTC");
                var paidModel = Between(detail, "paid model '", "'");
                var host = Uri.TryCreate(endpoint.BaseUrl, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
                    ? $" ({uri.Host})"
                    : "";
                var resetNote = resetWindow.Length > 0 ? $" Next free window starts {resetWindow} UTC." : "";
                var paidNote = paidModel.Length > 0
                    ? $" Use the paid model '{paidModel}' (uses credits) or wait/switch provider."
                    : " Wait for the next free window or switch provider.";
                return new ConnectionTestResult(false, false, statusCode,
                    $"{name}{host}: free-model allowance exhausted (HTTP 429).{resetNote}{paidNote}");
            }
            return new ConnectionTestResult(false, false, statusCode,
                $"{name}: rate limit or quota exceeded (HTTP 429). Wait or check credits/billing.{suffix}");
        }
        if (statusCode == 402)
        {
            return new ConnectionTestResult(false, false, statusCode,
                $"{name}: payment required / credits exhausted (HTTP 402).{suffix}");
        }
        if (statusCode == 400)
        {
            return new ConnectionTestResult(false, false, statusCode,
                $"{name}: request rejected (HTTP 400). Check the model id is available for chat completions and the Base URL.{suffix}");
        }
        if (statusCode == 404)
        {
            return new ConnectionTestResult(false, false, statusCode,
                $"{name}: model or endpoint not found (HTTP 404). Check the model id and Base URL.{suffix}");
        }
        if (statusCode >= 500)
        {
            return new ConnectionTestResult(false, false, statusCode,
                $"{name}: provider server error (HTTP {statusCode}). Try again in a moment.{suffix}");
        }
        return new ConnectionTestResult(false, false, statusCode,
            $"{name}: request failed (HTTP {statusCode}).{suffix}");
    }

    private static ConnectionTestResult Success(ModelEndpoint endpoint, string reply, int statusCode)
    {
        var name = EndpointName(endpoint);
        var clean = (reply ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
        if (clean.Length > 60) clean = clean[..60] + "…";
        var message = clean.Length > 0
            ? $"{name} replied with {endpoint.Model}: \"{clean}\" — API is working."
            : $"{name} accepted the request for {endpoint.Model}, but returned an empty reply.";
        return new ConnectionTestResult(true, false, statusCode, message);
    }

    private static string EndpointName(ModelEndpoint endpoint) =>
        string.IsNullOrWhiteSpace(endpoint.Label) ? endpoint.Vendor : endpoint.Label;

    private static string GeminiBase(string? baseUrl)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.Length == 0) b = BrainLaunch.BaseUrlForProvider("gemini");
        if (b.Length == 0) throw new InvalidOperationException("No Gemini base URL: providers.json is missing.");
        if (b.EndsWith("/models", StringComparison.OrdinalIgnoreCase)) b = b[..^"/models".Length].TrimEnd('/');
        return b.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase) ? b : b + "/v1beta";
    }

    private static (string Reply, string Error) ExtractChatReply(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                return ("", ExtractErrorMessage(error));
            }
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("message", out var message) &&
                    message.TryGetProperty("content", out var content))
                {
                    if (content.ValueKind == JsonValueKind.String) return (content.GetString() ?? "", "");
                    if (content.ValueKind == JsonValueKind.Array)
                    {
                        var sb = new StringBuilder();
                        foreach (var part in content.EnumerateArray())
                        {
                            if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                            {
                                sb.Append(text.GetString());
                            }
                        }
                        return (sb.ToString(), "");
                    }
                }
                if (choice.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                {
                    return (textEl.GetString() ?? "", "");
                }
            }
            return ("", "");
        }
        catch (JsonException)
        {
            return ("", Truncate(body, 160));
        }
    }

    private static (string Reply, string Error) ExtractGeminiReply(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                return ("", ExtractErrorMessage(error));
            }
            var sb = new StringBuilder();
            if (root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array &&
                candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];
                if (candidate.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(text.GetString());
                        }
                    }
                }
            }
            return (sb.ToString(), "");
        }
        catch (JsonException)
        {
            return ("", Truncate(body, 160));
        }
    }

    private static string ExtractBodyError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error)) return ExtractErrorMessage(error);
            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString() ?? "";
            }
        }
        catch (JsonException)
        {
        }
        return Truncate(body, 160);
    }

    private static string Between(string text, string start, string end)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var i = text.IndexOf(start, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return "";
        i += start.Length;
        var j = text.IndexOf(end, i, StringComparison.OrdinalIgnoreCase);
        return (j < 0 ? text[i..] : text[i..j]).Trim();
    }

    private static string Truncate(string text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }
    public static async Task<string> CallJsonAsync(
        ModelEndpoint endpoint,
        string geminiPayloadJson,
        Action<string>? onText,
        CancellationToken token)
    {
        if (endpoint.Protocol == ModelProtocol.Gemini)
        {
            return await GeminiClient.CallJsonAsync(
                endpoint.ApiKey, endpoint.Model, geminiPayloadJson, onText, token, endpoint.BaseUrl).ConfigureAwait(false);
        }
        if (endpoint.Protocol == ModelProtocol.Anthropic)
        {
            return await CallAnthropicAsync(endpoint, geminiPayloadJson, onText, token).ConfigureAwait(false);
        }
        return await CallOpenAICompatibleAsync(endpoint, geminiPayloadJson, onText, token).ConfigureAwait(false);
    }

    private static async Task<string> CallAnthropicAsync(
        ModelEndpoint endpoint, string geminiPayloadJson, Action<string>? onText, CancellationToken token)
    {
        var url = endpoint.BaseUrl.TrimEnd('/') + "/messages";
        var payload = ModelEndpoints.ToAnthropicMessagesPayload(endpoint, geminiPayloadJson);
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("x-api-key", endpoint.ApiKey.Trim());
        req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var resp = await GeminiClient.Shared.SendAsync(req, timeout.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var detail = ExtractBodyError(body);
            if (detail.Length == 0) detail = $"HTTP {(int)resp.StatusCode}";
            throw new HttpRequestException($"{endpoint.Vendor} at {endpoint.BaseUrl}: {detail}");
        }
        var (reply, error) = ExtractAnthropicReply(body);
        if (error.Length > 0) throw new HttpRequestException($"{endpoint.Vendor} at {endpoint.BaseUrl}: {error}");
        if (reply.Length > 0) onText?.Invoke(reply);
        return ModelEndpoints.StripCodeFence(reply);
    }

    private static async Task<string> CallOpenAICompatibleAsync(
        ModelEndpoint endpoint, string geminiPayloadJson, Action<string>? onText, CancellationToken token)
    {
        var chatPayload = ModelEndpoints.ToOpenAIChatPayload(endpoint, geminiPayloadJson);
        try
        {
            return await StreamChatAsync(endpoint, chatPayload, stream: true, onText, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception streamError)
        {
            try
            {
                // Retry plainer: some compatible servers reject
                // response_format/stream_options; the prompts already
                // demand JSON-only, so dropping it is safe.
                var plain = ModelEndpoints.StripCodeFence(
                    await StreamChatAsync(endpoint, WithoutResponseFormat(chatPayload), stream: false, onText, token).ConfigureAwait(false));
                return plain;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception fallbackError)
            {
                throw new HttpRequestException(
                    fallbackError.Message.Length > 0 ? fallbackError.Message : streamError.Message, fallbackError);
            }
        }
    }

    private static string WithoutResponseFormat(string chatPayloadJson)
    {
        try
        {
            var obj = System.Text.Json.Nodes.JsonNode.Parse(chatPayloadJson) as System.Text.Json.Nodes.JsonObject;
            if (obj == null) return chatPayloadJson;
            obj.Remove("response_format");
            obj.Remove("stream_options");
            obj.Remove("stream");
            return obj.ToJsonString();
        }
        catch (JsonException)
        {
            return chatPayloadJson;
        }
    }

    private static async Task<string> StreamChatAsync(
        ModelEndpoint endpoint, string chatPayloadJson, bool stream, Action<string>? onText, CancellationToken token)
    {
        var payload = chatPayloadJson;
        if (stream)
        {
            // Add stream:true (+ usage) without disturbing the translated body.
            var obj = System.Text.Json.Nodes.JsonNode.Parse(chatPayloadJson) as System.Text.Json.Nodes.JsonObject
                      ?? new System.Text.Json.Nodes.JsonObject();
            obj["stream"] = true;
            obj["stream_options"] = new System.Text.Json.Nodes.JsonObject { ["include_usage"] = true };
            payload = obj.ToJsonString();
        }

        var url = endpoint.BaseUrl.TrimEnd('/') + "/chat/completions";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(endpoint.ApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.ApiKey.Trim());
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(stream ? 60 : 45));

        var http = GeminiClient.Shared;
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            throw new HttpRequestException(ExtractError(body, (int)resp.StatusCode, endpoint));
        }

        if (!stream)
        {
            var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var text = ExtractChatText(body);
            if (text.Length > 0) onText?.Invoke(text);
            return text;
        }

        await using var streamBody = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(streamBody, Encoding.UTF8);
        var full = new StringBuilder();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (line == null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line.Substring(5).Trim();
            if (data.Length == 0 || data == "[DONE]") continue;
            var delta = ExtractDeltaText(data);
            if (delta.Length == 0) continue;
            full.Append(delta);
            onText?.Invoke(ModelEndpoints.StripCodeFence(full.ToString()));
        }
        return ModelEndpoints.StripCodeFence(full.ToString());
    }

    /// <summary>
    /// GET {base}/models for dynamic discovery (Settings > Connection >
    /// "Discover models"). Returns every advertised id; the caller filters
    /// to vision-capable ones for the screen planner.
    /// </summary>
    public static async Task<IReadOnlyList<ModelEndpoints.DiscoveredModel>> DiscoverModelsAsync(
        string baseUrl, string? apiKey, CancellationToken token)
    {
        var url = ModelEndpoints.NormalizeBaseUrl(baseUrl) + "/models";
        if (string.IsNullOrWhiteSpace(url) || url == "/models")
        {
            throw new HttpRequestException("No endpoint URL to discover models from.");
        }
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var resp = await GeminiClient.Shared.SendAsync(req, timeout.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode} from {url}");
        }
        return ModelEndpoints.ParseModels(body);
    }

    private static string ExtractDeltaText(string dataJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                throw new HttpRequestException(ExtractErrorMessage(error));
            }
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                return "";
            }
            var choice = choices[0];
            if (choice.TryGetProperty("delta", out var delta) &&
                delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
            {
                return content.GetString() ?? "";
            }
            if (choice.TryGetProperty("message", out var message) &&
                message.TryGetProperty("content", out var msg) && msg.ValueKind == JsonValueKind.String)
            {
                return msg.GetString() ?? "";
            }
        }
        catch (JsonException)
        {
            // Incomplete SSE frame: skip it, keep reading.
        }
        return "";
    }

    private static string ExtractChatText(string bodyJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(bodyJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                throw new HttpRequestException(ExtractErrorMessage(error));
            }
            if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("message", out var message) &&
                    message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    return content.GetString() ?? "";
                }
                if (choice.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    return text.GetString() ?? "";
                }
            }
        }
        catch (JsonException)
        {
            // Fall through: return the raw body so the caller's JSON parser
            // produces its usual "unreadable reply" handling.
        }
        return bodyJson;
    }

    private static string ExtractError(string body, int statusCode, ModelEndpoint endpoint)
    {
        var msg = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error)) msg = ExtractErrorMessage(error);
        }
        catch (JsonException)
        {
        }
        if (msg.Length == 0) msg = $"HTTP {statusCode}";
        return $"{endpoint.Vendor} at {endpoint.BaseUrl}: {msg}";
    }

    private static string ExtractErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String) return error.GetString() ?? "";
        if (error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
        {
            return m.GetString() ?? "";
        }
        return error.ToString();
    }
}
