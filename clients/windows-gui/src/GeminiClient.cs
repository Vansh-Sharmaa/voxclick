using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// One persistent, pre-warmed HTTP client for Gemini so every call reuses the
/// already-open TLS connection instead of paying a handshake per request.
/// Supports SSE streaming (for live status tokens) with a non-streaming
/// fallback only when streaming itself is rejected.
/// </summary>
internal static class GeminiClient
{
    private static readonly HttpClient Http = CreateClient();
    private static int _warmed;

    public static HttpClient Shared => Http;

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 8,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Opens a TLS connection to the Gemini host at startup (fire-and-forget).</summary>
    public static void Warm()
    {
        if (Interlocked.Exchange(ref _warmed, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/");
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            }
            catch
            {
                // Best effort only: a cold connection still works.
            }
        });
    }

    /// <summary>
    /// Calls Gemini and returns the full generated text. Streams via SSE so
    /// <paramref name="onText"/> receives the accumulated text as tokens
    /// arrive; falls back to a plain generateContent call only when the
    /// streaming transport itself is rejected (400/405). Quota, auth, server
    /// and timeout failures fail fast so the fallback runner can move on.
    /// </summary>
    public static async Task<string> CallJsonAsync(
        string apiKey,
        string model,
        string payloadJson,
        Action<string>? onText,
        CancellationToken token,
        string? baseUrl = null,
        ModelEndpoint? endpoint = null)
    {
        try
        {
            return await StreamAsync(apiKey, model, payloadJson, onText, token, baseUrl, endpoint).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ModelCallException streamError) when (streamError.StatusCode is 400 or 405)
        {
            // The streaming surface may not exist on a proxy; try plain generate once.
            var text = await GenerateAsync(apiKey, model, payloadJson, token, baseUrl, endpoint).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(text)) onText?.Invoke(text);
            return text;
        }
    }

    /// <summary>
    /// Gemini base URL for a call: the user's custom endpoint when set
    /// (a v1beta under a router/proxy), else Google's. A trailing
    /// "/v1/models/…" style paste is trimmed back to the API root.
    /// </summary>
    private static string GeminiBase(string? baseUrl)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.Length == 0) b = BrainLaunch.BaseUrlForProvider("gemini");
        if (b.Length == 0) throw new InvalidOperationException("No Gemini base URL: providers.json is missing.");
        if (b.EndsWith("/models", StringComparison.OrdinalIgnoreCase)) b = b[..^"/models".Length].TrimEnd('/');
        return b.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase) ? b : b + "/v1beta";
    }

    private static async Task<string> StreamAsync(
        string apiKey,
        string model,
        string payloadJson,
        Action<string>? onText,
        CancellationToken token,
        string? baseUrl = null,
        ModelEndpoint? endpoint = null)
    {
        var url = $"{GeminiBase(baseUrl)}/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse&key={Uri.EscapeDataString(apiKey)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw Failure(endpoint, 0, "timed out connecting", timedOut: true);
        }
        catch (HttpRequestException ex)
        {
            throw Failure(endpoint, 0, ex.Message, timedOut: false);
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
                    throw Failure(endpoint, 0, "timed out reading error response", timedOut: true);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    throw Failure(endpoint, 0, ex.Message, timedOut: false);
                }
                throw Failure(endpoint, (int)resp.StatusCode, ExtractErrorMessage(body, (int)resp.StatusCode),
                    timedOut: false, ModelClient.ParseRetryAfter(resp.Headers));
            }

            Stream stream;
            try
            {
                stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw Failure(endpoint, 0, "timed out reading response", timedOut: true);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw Failure(endpoint, 0, ex.Message, timedOut: false);
            }

            await using (stream)
            using (var reader = new StreamReader(stream, Encoding.UTF8))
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
                        throw Failure(endpoint, 0, "timed out while streaming", timedOut: true);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException)
                    {
                        throw Failure(endpoint, 0, ex.Message, timedOut: false);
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
                            var detail = ExtractErrorMessage(error);
                            throw EventFailure(endpoint, detail);
                        }
                        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                        {
                            continue;
                        }

                        var candidate = candidates[0];
                        if (!candidate.TryGetProperty("content", out var content) ||
                            !content.TryGetProperty("parts", out var parts))
                        {
                            continue;
                        }

                        foreach (var part in parts.EnumerateArray())
                        {
                            if (!part.TryGetProperty("text", out var textEl) || textEl.ValueKind != JsonValueKind.String)
                            {
                                continue;
                            }
                            var delta = textEl.GetString() ?? string.Empty;
                            if (delta.Length == 0) continue;
                            if (part.TryGetProperty("thought", out var thought) &&
                                thought.ValueKind == JsonValueKind.True)
                            {
                                LatencyTrace.MarkCurrentOnce("first-reasoning");
                                continue;
                            }
                            full.Append(delta);
                            LatencyTrace.MarkCurrentOnce("first-content");
                            onText?.Invoke(full.ToString());
                        }
                    }
                    catch (JsonException)
                    {
                        // Ignore an incomplete SSE frame and keep reading.
                    }
                }

                return full.ToString();
            }
        }
    }

    private static async Task<string> GenerateAsync(
        string apiKey,
        string model,
        string payloadJson,
        CancellationToken token,
        string? baseUrl = null,
        ModelEndpoint? endpoint = null)
    {
        var url = $"{GeminiBase(baseUrl)}/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));

        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(req, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw Failure(endpoint, 0, "timed out connecting", timedOut: true);
        }
        catch (HttpRequestException ex)
        {
            throw Failure(endpoint, 0, ex.Message, timedOut: false);
        }

        using (resp)
        {
            LatencyTrace.MarkCurrentOnce("http-headers");
            string body;
            try
            {
                body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw Failure(endpoint, 0, "timed out reading response", timedOut: true);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw Failure(endpoint, 0, ex.Message, timedOut: false);
            }
            if (!resp.IsSuccessStatusCode)
            {
                throw Failure(endpoint, (int)resp.StatusCode, ExtractErrorMessage(body, (int)resp.StatusCode),
                    timedOut: false, ModelClient.ParseRetryAfter(resp.Headers));
            }
            LatencyTrace.MarkCurrentOnce("first-byte");

            var text = new StringBuilder();
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var error))
                {
                    throw EventFailure(endpoint, ExtractErrorMessage(error));
                }
                if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
                {
                    var candidate = candidates[0];
                    if (candidate.TryGetProperty("content", out var content) &&
                        content.TryGetProperty("parts", out var parts))
                    {
                        foreach (var part in parts.EnumerateArray())
                        {
                            if (!part.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) continue;
                            var value = t.GetString() ?? "";
                            if (value.Length == 0) continue;
                            if (part.TryGetProperty("thought", out var thought) &&
                                thought.ValueKind == JsonValueKind.True)
                            {
                                LatencyTrace.MarkCurrentOnce("first-reasoning");
                                continue;
                            }
                            text.Append(value);
                        }
                    }
                }
            }
            catch (JsonException)
            {
                var name = endpoint != null ? ModelFailoverPolicy.FormatRole(endpoint) : "Gemini";
                throw new ModelCallException(0, ModelFailureKind.Format,
                    $"{name}: response was not valid JSON.", detail: Truncate(body, 160));
            }

            var result = text.ToString();
            if (result.Length > 0) LatencyTrace.MarkCurrentOnce("first-content");
            return result;
        }
    }

    private static ModelCallException Failure(
        ModelEndpoint? endpoint, int statusCode, string detail, bool timedOut, TimeSpan? retryAfter = null)
    {
        var kind = timedOut
            ? ModelFailureKind.Timeout
            : ModelFailoverPolicy.ClassifyStatus(statusCode, detail);
        if (endpoint != null)
        {
            var classified = ModelClient.ClassifyFailure(endpoint, statusCode, detail, timedOut);
            return new ModelCallException(timedOut ? 0 : statusCode, kind, classified.Message, retryAfter, detail);
        }
        var message = timedOut
            ? "Gemini request timed out."
            : statusCode == 0
                ? $"Could not reach Gemini endpoint: {detail}"
                : $"Gemini HTTP {statusCode}: {detail}";
        return new ModelCallException(timedOut ? 0 : statusCode, kind, message, retryAfter, detail);
    }

    private static ModelCallException EventFailure(ModelEndpoint? endpoint, string detail)
    {
        var name = endpoint != null ? ModelFailoverPolicy.FormatRole(endpoint) : "Gemini";
        return new ModelCallException(0, ModelFailureKind.Server, $"{name}: {detail}", detail: detail);
    }

    private static string Truncate(string text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    private static string ExtractErrorMessage(string body, int statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error) &&
                error.TryGetProperty("message", out var message))
            {
                var msg = message.GetString();
                if (!string.IsNullOrWhiteSpace(msg)) return msg!;
            }
        }
        catch
        {
            // Not JSON: fall through to the HTTP status.
        }

        return $"HTTP {statusCode}";
    }

    private static string ExtractErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String) return error.GetString() ?? "";
        if (error.ValueKind == JsonValueKind.Object &&
            error.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.String)
        {
            return message.GetString() ?? "";
        }
        return error.ToString();
    }
}
