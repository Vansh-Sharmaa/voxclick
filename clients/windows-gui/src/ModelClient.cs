using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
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
        return await CallOpenAICompatibleAsync(endpoint, geminiPayloadJson, onText, token).ConfigureAwait(false);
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
