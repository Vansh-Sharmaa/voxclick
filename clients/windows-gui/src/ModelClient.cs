using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        var suppressReasoning = ModelEndpoints.SupportsReasoningEffort(endpoint) &&
            !ModelHealth.IsReasoningEffortUnsupported(endpoint);
        var raw = await PostJsonAsync(url,
            BuildTestChatPayload(endpoint.Model, useMaxCompletionTokens: false, suppressReasoning),
            bearer, token).ConfigureAwait(false);
        if (raw.StatusCode == 400 && raw.Detail.Contains("max_tokens", StringComparison.OrdinalIgnoreCase))
        {
            // Newer OpenAI reasoning models reject max_tokens in favour of max_completion_tokens.
            raw = await PostJsonAsync(url,
                BuildTestChatPayload(endpoint.Model, useMaxCompletionTokens: true, suppressReasoning),
                bearer, token).ConfigureAwait(false);
        }
        if (raw.StatusCode == 400 && suppressReasoning &&
            (raw.Detail.Contains("reasoning_effort", StringComparison.OrdinalIgnoreCase) ||
             raw.Detail.Contains("reasoning effort", StringComparison.OrdinalIgnoreCase)))
        {
            ModelHealth.MarkReasoningEffortUnsupported(endpoint);
            raw = await PostJsonAsync(url,
                BuildTestChatPayload(endpoint.Model, useMaxCompletionTokens: false, suppressReasoning: false),
                bearer, token).ConfigureAwait(false);
            if (raw.StatusCode == 400 && raw.Detail.Contains("max_tokens", StringComparison.OrdinalIgnoreCase))
            {
                raw = await PostJsonAsync(url,
                    BuildTestChatPayload(endpoint.Model, useMaxCompletionTokens: true, suppressReasoning: false),
                    bearer, token).ConfigureAwait(false);
            }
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

    private static string BuildTestChatPayload(string model, bool useMaxCompletionTokens, bool suppressReasoning = false)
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
        if (suppressReasoning) payload["reasoning_effort"] = "none";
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
    internal static TimeSpan? ParseRetryAfter(HttpResponseHeaders? headers)
    {
        if (headers == null) return null;
        if (headers.RetryAfter != null)
        {
            if (headers.RetryAfter.Delta is { } delta) return delta;
            if (headers.RetryAfter.Date is { } date)
            {
                var wait = date - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
            }
        }
        if (headers.TryGetValues("retry-after-ms", out var values))
        {
            foreach (var value in values)
            {
                if (double.TryParse(value, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms > 0)
                {
                    return TimeSpan.FromMilliseconds(ms);
                }
            }
        }
        return null;
    }

    internal static ModelCallException CreateFailure(
        ModelEndpoint endpoint, int statusCode, string detail, bool timedOut, TimeSpan? retryAfter = null)
    {
        var kind = timedOut
            ? ModelFailureKind.Timeout
            : ModelFailoverPolicy.ClassifyStatus(statusCode, detail);
        var classified = ClassifyFailure(endpoint, statusCode, detail ?? "", timedOut);
        return new ModelCallException(timedOut ? 0 : statusCode, kind, classified.Message, retryAfter, detail ?? "");
    }

    private static ModelCallException EventFailure(ModelEndpoint endpoint, string detail) =>
        new(0, ModelFailureKind.Server, $"{EndpointName(endpoint)}: {detail}", detail: detail);

    private static ModelCallException FormatFailure(ModelEndpoint endpoint, string detail) =>
        new(0, ModelFailureKind.Format, $"{EndpointName(endpoint)}: response was not valid JSON.",
            detail: Truncate(detail, 160));

    private static string ShortEndpointLabel(ModelEndpoint endpoint)
    {
        var name = string.IsNullOrWhiteSpace(endpoint.Model) ? endpoint.Vendor : endpoint.Model;
        return name.Length <= 28 ? name : name[..28] + "…";
    }

    public static async Task<string> CallJsonAsync(
        ModelEndpoint endpoint,
        string geminiPayloadJson,
        Action<string>? onText,
        CancellationToken token)
    {
        if (ModelHealth.TryGetActive(endpoint, out var cooldown))
        {
            throw ModelHealth.CooldownException(cooldown);
        }
        try
        {
            string result;
            if (endpoint.Protocol == ModelProtocol.Gemini)
            {
                result = await GeminiClient.CallJsonAsync(
                    endpoint.ApiKey, endpoint.Model, geminiPayloadJson, onText, token,
                    endpoint.BaseUrl, endpoint).ConfigureAwait(false);
            }
            else if (endpoint.Protocol == ModelProtocol.Anthropic)
            {
                result = await CallAnthropicAsync(endpoint, geminiPayloadJson, onText, token).ConfigureAwait(false);
            }
            else
            {
                result = await CallOpenAICompatibleAsync(endpoint, geminiPayloadJson, onText, token).ConfigureAwait(false);
            }
            ModelHealth.ReportSuccess(endpoint);
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            var timeout = CreateFailure(endpoint, 0, "timed out", timedOut: true);
            ModelHealth.ReportFailure(endpoint, timeout);
            throw timeout;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ModelCallException ex)
        {
            ModelHealth.ReportFailure(endpoint, ex);
            throw;
        }
        catch (HttpRequestException ex)
        {
            var wrapped = CreateFailure(endpoint, 0, ex.Message, timedOut: false);
            ModelHealth.ReportFailure(endpoint, wrapped);
            throw wrapped;
        }
    }

    /// <summary>
    /// Calls the primary endpoint and, when configured, falls back to other
    /// endpoints. A fallback is hedged after <paramref name="hedgeAfterMs"/>
    /// if the primary has produced no content yet; the first endpoint to emit
    /// text wins and the other attempts are cancelled. Failures (429, auth,
    /// quota, 5xx, timeout, network) fail fast into the next candidate — the
    /// same endpoint is never retried after a failure.
    /// </summary>
    public static async Task<string> CallJsonWithFallbackAsync(
        ModelEndpoint primary,
        IReadOnlyList<ModelEndpoint>? fallbacks,
        string geminiPayloadJson,
        Action<string>? onText,
        CancellationToken token,
        int hedgeAfterMs = ModelFailoverPolicy.DefaultHedgeAfterMs)
    {
        var all = new List<ModelEndpoint>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddCandidate(ModelEndpoint? endpoint)
        {
            if (endpoint == null || !endpoint.Usable) return;
            if (seen.Add(ModelFailoverPolicy.EndpointKey(endpoint))) all.Add(endpoint);
        }
        AddCandidate(primary);
        if (fallbacks != null)
        {
            foreach (var fallback in fallbacks) AddCandidate(fallback);
        }
        if (all.Count == 0)
        {
            throw new ModelCallException(0, ModelFailureKind.None,
                primary.Usable ? "No model endpoint configured." : primary.UnusableReason);
        }

        var candidates = all.Where(endpoint => !ModelHealth.TryGetActive(endpoint, out _)).ToList();
        if (candidates.Count == 0)
        {
            if (ModelHealth.TryGetActive(all[0], out var active)) throw ModelHealth.CooldownException(active);
            throw new ModelCallException(0, ModelFailureKind.Unknown, "No model endpoint is available.");
        }

        var gate = new object();
        var attemptCts = new Dictionary<int, CancellationTokenSource>();
        var attemptEndpoints = new Dictionary<int, ModelEndpoint>();
        var tasks = new Dictionary<int, Task<string>>();
        var marked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var winner = -1;
        var nextAttempt = 0;
        var nextCandidate = 0;
        ModelCallException? lastError = null;

        void MarkEndpoint(ModelEndpoint endpoint, bool fallback)
        {
            var key = $"{endpoint.Vendor}|{endpoint.Model}";
            if (marked.Add(key))
            {
                LatencyTrace.MarkCurrentOnce("model:" + ShortEndpointLabel(endpoint));
            }
            if (fallback) LatencyTrace.MarkCurrentOnce("fallback-start");
        }

        void CancelExcept(int keep)
        {
            List<CancellationTokenSource>? cancel = null;
            lock (gate)
            {
                foreach (var pair in attemptCts)
                {
                    if (pair.Key == keep) continue;
                    (cancel ??= new List<CancellationTokenSource>()).Add(pair.Value);
                }
            }
            if (cancel == null) return;
            foreach (var cts in cancel)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        void Launch(ModelEndpoint endpoint, bool fallback)
        {
            var idx = nextAttempt++;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            attemptCts[idx] = cts;
            attemptEndpoints[idx] = endpoint;
            MarkEndpoint(endpoint, fallback);
            Action<string> wrapped = full =>
            {
                bool forward;
                lock (gate)
                {
                    if (winner == -1) winner = idx;
                    forward = winner == idx;
                }
                if (!forward) return;
                CancelExcept(idx);
                onText?.Invoke(full);
            };
            tasks[idx] = CallJsonAsync(endpoint, geminiPayloadJson, wrapped, cts.Token);
        }

        bool TryLaunchNext()
        {
            while (nextCandidate < candidates.Count)
            {
                var endpoint = candidates[nextCandidate];
                var fallback = nextCandidate > 0;
                nextCandidate++;
                if (ModelHealth.TryGetActive(endpoint, out var cooldown))
                {
                    lastError ??= ModelHealth.CooldownException(cooldown);
                    continue;
                }
                Launch(endpoint, fallback);
                return true;
            }
            return false;
        }

        try
        {
            TryLaunchNext();
            if (tasks.TryGetValue(0, out var primaryTask) &&
                candidates.Count > 1 && nextCandidate < candidates.Count)
            {
                if (hedgeAfterMs > 0)
                {
                    var delay = Task.Delay(hedgeAfterMs, token);
                    var first = await Task.WhenAny(primaryTask, delay).ConfigureAwait(false);
                    if (first == delay)
                    {
                        token.ThrowIfCancellationRequested();
                        bool primaryRunning;
                        bool hasWinner;
                        lock (gate)
                        {
                            primaryRunning = !primaryTask.IsCompleted;
                            hasWinner = winner != -1;
                        }
                        if (primaryRunning && !hasWinner && nextCandidate < candidates.Count)
                        {
                            var fallbackEndpoint = candidates[nextCandidate];
                            nextCandidate++;
                            if (!ModelHealth.TryGetActive(fallbackEndpoint, out _))
                            {
                                Launch(fallbackEndpoint, fallback: true);
                            }
                            else
                            {
                                TryLaunchNext();
                            }
                        }
                    }
                }
                else
                {
                    TryLaunchNext();
                }
            }

            while (true)
            {
                if (tasks.Count == 0)
                {
                    if (!TryLaunchNext()) break;
                    continue;
                }
                var done = await Task.WhenAny(tasks.Values).ConfigureAwait(false);
                var idx = tasks.First(pair => ReferenceEquals(pair.Value, done)).Key;
                tasks.Remove(idx);
                try
                {
                    var text = await done.ConfigureAwait(false);
                    bool isWinner;
                    lock (gate)
                    {
                        if (winner == -1) winner = idx;
                        isWinner = winner == idx;
                    }
                    if (isWinner && !string.IsNullOrWhiteSpace(text))
                    {
                        CancelExcept(idx);
                        return text;
                    }
                    if (isWinner)
                    {
                        lock (gate)
                        {
                            if (winner == idx) winner = -1;
                        }
                        var ep = attemptEndpoints[idx];
                        lastError = new ModelCallException(0, ModelFailureKind.Format,
                            $"{EndpointName(ep)}: returned an empty reply.");
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    lock (gate)
                    {
                        if (winner == idx) winner = -1;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (ModelCallException ex)
                {
                    lastError = ex;
                    lock (gate)
                    {
                        if (winner == idx) winner = -1;
                    }
                }
                catch (Exception ex)
                {
                    lastError = new ModelCallException(0, ModelFailureKind.Network,
                        $"{EndpointName(attemptEndpoints[idx])}: {ex.Message}", detail: ex.Message, inner: ex);
                    lock (gate)
                    {
                        if (winner == idx) winner = -1;
                    }
                }

                if (tasks.Count == 0)
                {
                    TryLaunchNext();
                }
            }
        }
        finally
        {
            CancelExcept(-1);
            if (tasks.Count > 0)
            {
                try
                {
                    await Task.WhenAll(tasks.Values).WaitAsync(TimeSpan.FromMilliseconds(300))
                        .ConfigureAwait(false);
                }
                catch
                {
                    // Losing attempts are cancelled; observe their errors.
                }
            }
            foreach (var cts in attemptCts.Values)
            {
                try { cts.Dispose(); } catch { }
            }
        }

        if (token.IsCancellationRequested) token.ThrowIfCancellationRequested();
        throw lastError ?? new ModelCallException(0, ModelFailureKind.Unknown,
            "No model endpoint could complete the request.");
    }

    private static async Task<string> CallAnthropicAsync(
        ModelEndpoint endpoint, string geminiPayloadJson, Action<string>? onText, CancellationToken token)
    {
        var payload = ModelEndpoints.ToAnthropicMessagesPayload(endpoint, geminiPayloadJson);
        try
        {
            return await StreamAnthropicAsync(endpoint, payload, stream: true, onText, token).ConfigureAwait(false);
        }
        catch (ModelCallException ex) when (ex.StatusCode == 400)
        {
            // Some compatible proxies only accept non-streaming Messages.
            return await StreamAnthropicAsync(endpoint, payload, stream: false, onText, token).ConfigureAwait(false);
        }
    }

    private static async Task<string> StreamAnthropicAsync(
        ModelEndpoint endpoint, string payloadJson, bool stream, Action<string>? onText, CancellationToken token)
    {
        var url = endpoint.BaseUrl.TrimEnd('/') + "/messages";
        var bodyPayload = payloadJson;
        if (stream)
        {
            var obj = JsonNode.Parse(payloadJson) as JsonObject ?? new JsonObject();
            obj["stream"] = true;
            bodyPayload = obj.ToJsonString();
        }
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(bodyPayload, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("x-api-key", endpoint.ApiKey.Trim());
        req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(stream ? 60 : 45));

        HttpResponseMessage resp;
        try
        {
            resp = await GeminiClient.Shared.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw CreateFailure(endpoint, 0, "timed out connecting", timedOut: true);
        }
        catch (HttpRequestException ex)
        {
            throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
        }

        using (resp)
        {
            LatencyTrace.MarkCurrentOnce("http-headers");
            if (!resp.IsSuccessStatusCode)
            {
                string body;
                try
                {
                    body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw CreateFailure(endpoint, 0, "timed out reading error response", timedOut: true);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
                }
                var detail = ExtractBodyError(body);
                if (detail.Length == 0) detail = $"HTTP {(int)resp.StatusCode}";
                throw CreateFailure(endpoint, (int)resp.StatusCode, detail, timedOut: false,
                    ParseRetryAfter(resp.Headers));
            }

            if (!stream)
            {
                string body;
                try
                {
                    body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw CreateFailure(endpoint, 0, "timed out reading response", timedOut: true);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
                }
                LatencyTrace.MarkCurrentOnce("first-byte");
                var parsed = ParseAnthropicMessage(body, endpoint);
                if (parsed.Reasoning.Length > 0) LatencyTrace.MarkCurrentOnce("first-reasoning");
                if (parsed.Reply.Length > 0)
                {
                    LatencyTrace.MarkCurrentOnce("first-content");
                    onText?.Invoke(parsed.Reply);
                }
                return ModelEndpoints.StripCodeFence(parsed.Reply);
            }

            Stream streamBody;
            try
            {
                streamBody = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw CreateFailure(endpoint, 0, "timed out reading response", timedOut: true);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
            }

            await using (streamBody)
            using (var reader = new StreamReader(streamBody, Encoding.UTF8))
            {
                var full = new StringBuilder();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw CreateFailure(endpoint, 0, "timed out while streaming", timedOut: true);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException)
                    {
                        throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
                    }
                    if (line == null) break;
                    LatencyTrace.MarkCurrentOnce("first-byte");
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    var data = line.Substring(5).Trim();
                    if (data.Length == 0 || data == "[DONE]") continue;

                    try
                    {
                        using var doc = JsonDocument.Parse(data);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("error", out var error))
                        {
                            throw EventFailure(endpoint, ExtractErrorMessage(error));
                        }
                        if (root.TryGetProperty("type", out var type) &&
                            type.ValueKind == JsonValueKind.String &&
                            type.GetString() == "error")
                        {
                            var detail = root.TryGetProperty("error", out var errEl) ? ExtractErrorMessage(errEl) : Truncate(data, 160);
                            throw EventFailure(endpoint, detail);
                        }
                        string text = "";
                        if (root.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                        {
                            var deltaType = delta.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
                                ? t.GetString() ?? "" : "";
                            if (deltaType == "thinking_delta")
                            {
                                LatencyTrace.MarkCurrentOnce("first-reasoning");
                                continue;
                            }
                            if (delta.TryGetProperty("text", out var dt) && dt.ValueKind == JsonValueKind.String)
                            {
                                text = dt.GetString() ?? "";
                            }
                        }
                        else if (root.TryGetProperty("content_block", out var block) && block.ValueKind == JsonValueKind.Object)
                        {
                            var blockType = block.TryGetProperty("type", out var bt) && bt.ValueKind == JsonValueKind.String
                                ? bt.GetString() ?? "" : "";
                            if (blockType == "thinking")
                            {
                                LatencyTrace.MarkCurrentOnce("first-reasoning");
                                continue;
                            }
                            if (blockType == "text" && block.TryGetProperty("text", out var btEl) &&
                                btEl.ValueKind == JsonValueKind.String)
                            {
                                text = btEl.GetString() ?? "";
                            }
                        }
                        if (text.Length == 0) continue;
                        full.Append(text);
                        LatencyTrace.MarkCurrentOnce("first-content");
                        onText?.Invoke(ModelEndpoints.StripCodeFence(full.ToString()));
                    }
                    catch (JsonException)
                    {
                        // Incomplete SSE frame; skip it.
                    }
                }
                return ModelEndpoints.StripCodeFence(full.ToString());
            }
        }
    }

    private static (string Reply, string Reasoning) ParseAnthropicMessage(string body, ModelEndpoint endpoint)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                throw EventFailure(endpoint, ExtractErrorMessage(error));
            }
            var reply = new StringBuilder();
            var reasoning = new StringBuilder();
            if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    var blockType = block.TryGetProperty("type", out var type) &&
                                    type.ValueKind == JsonValueKind.String ? type.GetString() ?? "" : "";
                    if (blockType == "thinking")
                    {
                        if (block.TryGetProperty("thinking", out var thinking) &&
                            thinking.ValueKind == JsonValueKind.String)
                        {
                            reasoning.Append(thinking.GetString());
                        }
                        continue;
                    }
                    if (blockType == "text" && block.TryGetProperty("text", out var text) &&
                        text.ValueKind == JsonValueKind.String)
                    {
                        reply.Append(text.GetString());
                    }
                }
            }
            return (reply.ToString(), reasoning.ToString());
        }
        catch (JsonException)
        {
            throw FormatFailure(endpoint, body);
        }
    }

    private static async Task<string> CallOpenAICompatibleAsync(
        ModelEndpoint endpoint, string geminiPayloadJson, Action<string>? onText, CancellationToken token)
    {
        var suppressReasoning = !ModelHealth.IsReasoningEffortUnsupported(endpoint);
        var chatPayload = ModelEndpoints.ToOpenAIChatPayload(endpoint, geminiPayloadJson, suppressReasoning);
        try
        {
            return await StreamChatAsync(endpoint, chatPayload, stream: true, onText, token).ConfigureAwait(false);
        }
        catch (ModelCallException ex) when (ModelFailoverPolicy.ShouldRetryPlain(ex))
        {
            // Only schema/stream incompatibilities (400) get one plain retry;
            // 429/quota/auth/server/timeout failures fail fast so the caller
            // can move to a fallback without duplicating the request.
            if (ModelFailoverPolicy.IsReasoningEffortRejection(ex))
            {
                ModelHealth.MarkReasoningEffortUnsupported(endpoint);
            }
            var retryPayload = ModelFailoverPolicy.BuildPlainRetryPayload(chatPayload, $"{ex.Detail} {ex.Message}");
            var plain = await StreamChatAsync(endpoint, retryPayload, stream: false, onText, token).ConfigureAwait(false);
            return ModelEndpoints.StripCodeFence(plain);
        }
    }

    private static async Task<string> StreamChatAsync(
        ModelEndpoint endpoint, string chatPayloadJson, bool stream, Action<string>? onText, CancellationToken token)
    {
        var payload = chatPayloadJson;
        if (stream)
        {
            // Add stream:true (+ usage) without disturbing the translated body.
            var obj = JsonNode.Parse(chatPayloadJson) as JsonObject ?? new JsonObject();
            obj["stream"] = true;
            obj["stream_options"] = new JsonObject { ["include_usage"] = true };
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

        HttpResponseMessage resp;
        try
        {
            resp = await GeminiClient.Shared.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw CreateFailure(endpoint, 0, "timed out connecting", timedOut: true);
        }
        catch (HttpRequestException ex)
        {
            throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
        }

        using (resp)
        {
            LatencyTrace.MarkCurrentOnce("http-headers");
            if (!resp.IsSuccessStatusCode)
            {
                string body;
                try
                {
                    body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw CreateFailure(endpoint, 0, "timed out reading error response", timedOut: true);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
                }
                var detail = ExtractBodyError(body);
                if (detail.Length == 0) detail = $"HTTP {(int)resp.StatusCode}";
                throw CreateFailure(endpoint, (int)resp.StatusCode, detail, timedOut: false,
                    ParseRetryAfter(resp.Headers));
            }

            if (!stream)
            {
                string body;
                try
                {
                    body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw CreateFailure(endpoint, 0, "timed out reading response", timedOut: true);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
                }
                LatencyTrace.MarkCurrentOnce("first-byte");
                var parsed = ParseChatCompletion(body, endpoint);
                if (parsed.Reasoning.Length > 0) LatencyTrace.MarkCurrentOnce("first-reasoning");
                var completion = parsed.Content;
                if (string.IsNullOrWhiteSpace(completion))
                {
                    completion = ModelEndpoints.SalvageStandaloneJson(parsed.Reasoning);
                }
                if (completion.Length > 0)
                {
                    LatencyTrace.MarkCurrentOnce("first-content");
                    onText?.Invoke(completion);
                }
                return completion;
            }

            Stream streamBody;
            try
            {
                streamBody = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw CreateFailure(endpoint, 0, "timed out reading response", timedOut: true);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
            }

            await using (streamBody)
            using (var reader = new StreamReader(streamBody, Encoding.UTF8))
            {
                var full = new StringBuilder();
                var reasoningFull = new StringBuilder();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw CreateFailure(endpoint, 0, "timed out while streaming", timedOut: true);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException)
                    {
                        throw CreateFailure(endpoint, 0, ex.Message, timedOut: false);
                    }
                    if (line == null) break;
                    LatencyTrace.MarkCurrentOnce("first-byte");
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    var data = line.Substring(5).Trim();
                    if (data.Length == 0 || data == "[DONE]") continue;
                    var parsed = ParseChatDelta(data, endpoint);
                    if (parsed.Reasoning.Length > 0)
                    {
                        reasoningFull.Append(parsed.Reasoning);
                        LatencyTrace.MarkCurrentOnce("first-reasoning");
                    }
                    if (parsed.Content.Length == 0) continue;
                    full.Append(parsed.Content);
                    LatencyTrace.MarkCurrentOnce("first-content");
                    onText?.Invoke(ModelEndpoints.StripCodeFence(full.ToString()));
                }
                if (full.Length == 0 && reasoningFull.Length > 0)
                {
                    var salvaged = ModelEndpoints.SalvageStandaloneJson(reasoningFull.ToString());
                    if (salvaged.Length > 0)
                    {
                        LatencyTrace.MarkCurrentOnce("first-content");
                        onText?.Invoke(salvaged);
                        return salvaged;
                    }
                }
                return ModelEndpoints.StripCodeFence(full.ToString());
            }
        }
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

    private static (string Content, string Reasoning) ParseChatCompletion(string bodyJson, ModelEndpoint endpoint)
    {
        try
        {
            using var doc = JsonDocument.Parse(bodyJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                throw EventFailure(endpoint, ExtractErrorMessage(error));
            }
            if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                string content = "";
                string reasoning = "";
                if (choice.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
                {
                    content = ExtractContentText(message, "content");
                    reasoning = ExtractReasoning(message);
                }
                if (content.Length == 0 &&
                    choice.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    content = text.GetString() ?? "";
                }
                return (content, reasoning);
            }
            return ("", "");
        }
        catch (JsonException)
        {
            throw FormatFailure(endpoint, bodyJson);
        }
    }

    private static (string Content, string Reasoning) ParseChatDelta(string dataJson, ModelEndpoint endpoint)
    {
        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                throw EventFailure(endpoint, ExtractErrorMessage(error));
            }
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                return ("", "");
            }
            var choice = choices[0];
            string content = "";
            string reasoning = "";
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                content = ExtractContentText(delta, "content");
                reasoning = ExtractReasoning(delta);
            }
            if (content.Length == 0 &&
                choice.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                content = ExtractContentText(message, "content");
                if (reasoning.Length == 0) reasoning = ExtractReasoning(message);
            }
            if (content.Length == 0 &&
                choice.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            {
                content = text.GetString() ?? "";
            }
            return (content, reasoning);
        }
        catch (JsonException)
        {
            // Incomplete SSE frame: skip it, keep reading.
            return ("", "");
        }
    }

    private static string ExtractContentText(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";
        var sb = new StringBuilder();
        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                sb.Append(part.GetString() ?? "");
                continue;
            }
            if (part.ValueKind == JsonValueKind.Object &&
                part.TryGetProperty("text", out var text) &&
                text.ValueKind == JsonValueKind.String)
            {
                sb.Append(text.GetString() ?? "");
            }
        }
        return sb.ToString();
    }

    private static string ExtractReasoning(JsonElement obj)
    {
        foreach (var name in new[] { "reasoning_content", "reasoning", "reasoning_text" })
        {
            if (obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString() ?? "";
                if (text.Length > 0) return text;
            }
        }
        return "";
    }

    private static string ExtractErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String) return error.GetString() ?? "";
        if (error.ValueKind == JsonValueKind.Object &&
            error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
        {
            return m.GetString() ?? "";
        }
        return error.ToString();
    }
}
