using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Freefall.Windows;

/// <summary>
/// One persistent, pre-warmed HTTP client for Gemini so every call reuses the
/// already-open TLS connection instead of paying a handshake per request.
/// Supports SSE streaming (for live status tokens) with a non-streaming
/// fallback.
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
    /// arrive; falls back to a plain generateContent call if streaming fails.
    /// </summary>
    public static async Task<string> CallJsonAsync(
        string apiKey,
        string model,
        string payloadJson,
        Action<string>? onText,
        CancellationToken token,
        string? baseUrl = null)
    {
        try
        {
            return await StreamAsync(apiKey, model, payloadJson, onText, token, baseUrl).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception streamError)
        {
            // Retry once without streaming so a streaming quirk never breaks the action.
            try
            {
                var text = await GenerateAsync(apiKey, model, payloadJson, token, baseUrl).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(text)) onText?.Invoke(text);
                return text;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception generateError)
            {
                throw new HttpRequestException(
                    generateError.Message.Length > 0 ? generateError.Message : streamError.Message,
                    generateError);
            }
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
        string? baseUrl = null)
    {
        var url = $"{GeminiBase(baseUrl)}/models/{model}:streamGenerateContent?alt=sse&key={apiKey}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            throw new HttpRequestException(ExtractErrorMessage(body, (int)resp.StatusCode));
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var full = new StringBuilder();

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (line == null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line.Substring(5).Trim();
            if (data.Length == 0 || data == "[DONE]") continue;

            try
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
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
                    if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                    {
                        var delta = textEl.GetString() ?? string.Empty;
                        if (delta.Length == 0) continue;
                        full.Append(delta);
                        onText?.Invoke(full.ToString());
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore an incomplete SSE frame and keep reading.
            }
        }

        return full.ToString();
    }

    private static async Task<string> GenerateAsync(
        string apiKey,
        string model,
        string payloadJson,
        CancellationToken token,
        string? baseUrl = null)
    {
        var url = $"{GeminiBase(baseUrl)}/models/{model}:generateContent?key={apiKey}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));

        using var resp = await Http.SendAsync(req, timeout.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException(ExtractErrorMessage(body, (int)resp.StatusCode));
        }

        var text = new StringBuilder();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            if (candidate.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts))
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    {
                        text.Append(t.GetString());
                    }
                }
            }
        }

        return text.ToString();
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
}
