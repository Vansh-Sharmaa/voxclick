using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>Response envelope returned by the VoxClick browser bridge HTTP server.</summary>
public sealed record BrowserBridgeResponse(
    bool Ok,
    JsonElement? Result,
    string Error,
    int StatusCode);

/// <summary>
/// Loopback HTTP client for the VoxClick Chrome Native Messaging bridge
/// (<c>http://127.0.0.1:62223</c> by default, authenticated with a bearer token).
/// </summary>
public sealed class BrowserBridgeClient : IDisposable
{
    public const string DefaultBaseUrl = "http://127.0.0.1:62223";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _baseUrl;
    private readonly string _token;

    public BrowserBridgeClient(
        string? baseUrl = null,
        string? token = null,
        HttpClient? httpClient = null)
    {
        _baseUrl = NormalizeBaseUrl(baseUrl);
        _token = string.IsNullOrWhiteSpace(token) ? LoadToken() : token.Trim();
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public string BaseUrl => _baseUrl;

    /// <summary>Load the shared bearer token from <c>%LOCALAPPDATA%\VoxClick\browser-bridge-token</c>.</summary>
    public static string LoadToken()
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDirectory, "browser-bridge-token");
            if (File.Exists(path))
                return File.ReadAllText(path).Trim();
        }
        catch
        {
            // Ignore unreadable token files; callers will get 401/empty token error.
        }
        return "";
    }

    public Task<BrowserBridgeResponse> GetStatusAsync(CancellationToken cancellation = default) =>
        SendAsync(HttpMethod.Get, "/status", payload: null, cancellation);

    public Task<BrowserBridgeResponse> ListTabsAsync(CancellationToken cancellation = default) =>
        CallActionAsync("list_tabs", parameters: null, cancellation);

    public Task<BrowserBridgeResponse> OpenTabAsync(
        string url,
        bool active = true,
        CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("URL must not be empty.", nameof(url));
        return CallActionAsync("open_tab", new { url, active }, cancellation);
    }

    public Task<BrowserBridgeResponse> FocusTabAsync(
        int tabId,
        CancellationToken cancellation = default) =>
        CallActionAsync("focus_tab", new { tabId }, cancellation);

    public Task<BrowserBridgeResponse> NavigateAsync(
        string url,
        int? tabId = null,
        CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("URL must not be empty.", nameof(url));
        return CallActionAsync("navigate", new { url, tabId }, cancellation);
    }

    public Task<BrowserBridgeResponse> SelectOptionAsync(
        string selector,
        string value,
        int? tabId = null,
        CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(selector))
            throw new ArgumentException("Selector must not be empty.", nameof(selector));
        return CallActionAsync("select_option", new { selector, value = value ?? "", tabId }, cancellation);
    }

    public Task<BrowserBridgeResponse> ReadPageAsync(
        int? tabId = null,
        int? maxLength = null,
        CancellationToken cancellation = default) =>
        CallActionAsync(
            "read_page",
            new { tabId, maxLength },
            cancellation);

    public Task<BrowserBridgeResponse> ClickSelectorAsync(
        string selector,
        int? tabId = null,
        CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(selector))
            throw new ArgumentException("Selector must not be empty.", nameof(selector));
        return CallActionAsync("click_selector", new { selector, tabId }, cancellation);
    }

    public Task<BrowserBridgeResponse> TypeSelectorAsync(
        string selector,
        string text,
        bool clear = true,
        bool submit = false,
        int? tabId = null,
        CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(selector))
            throw new ArgumentException("Selector must not be empty.", nameof(selector));
        return CallActionAsync(
            "type_selector",
            new { selector, text = text ?? "", clear, submit, tabId },
            cancellation);
    }

    public Task<BrowserBridgeResponse> ScrollAsync(
        string? direction = "down",
        int amount = 500,
        string? selector = null,
        int? tabId = null,
        CancellationToken cancellation = default) =>
        CallActionAsync(
            "scroll",
            new { direction, amount, selector, tabId },
            cancellation);

    public Task<BrowserBridgeResponse> CallActionAsync(
        string action,
        object? parameters = null,
        CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(action))
            throw new ArgumentException("Action must not be empty.", nameof(action));
        var payload = new
        {
            action,
            @params = parameters ?? new { }
        };
        return SendAsync(HttpMethod.Post, "/action", payload, cancellation);
    }

    private async Task<BrowserBridgeResponse> SendAsync(
        HttpMethod method,
        string path,
        object? payload,
        CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(method, $"{_baseUrl}{path}");
        if (!string.IsNullOrEmpty(_token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        if (payload is not null)
        {
            var json = JsonSerializer.Serialize(payload);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            return ParseResponse(body, (int)response.StatusCode, response.IsSuccessStatusCode);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new BrowserBridgeResponse(false, null, "cancelled", 0);
        }
        catch (Exception ex)
        {
            return new BrowserBridgeResponse(false, null, ex.Message, 0);
        }
    }

    private static BrowserBridgeResponse ParseResponse(string body, int statusCode, bool isSuccess)
    {
        if (string.IsNullOrWhiteSpace(body))
            return new BrowserBridgeResponse(isSuccess, null, isSuccess ? "" : $"HTTP {statusCode}", statusCode);

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var ok = isSuccess && (!root.TryGetProperty("ok", out var okProp) || okProp.ValueKind != JsonValueKind.False);
            JsonElement? result = root.TryGetProperty("result", out var resProp)
                ? resProp.Clone()
                : null;
            var error = root.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String
                ? errProp.GetString() ?? ""
                : (ok ? "" : $"HTTP {statusCode}");
            return new BrowserBridgeResponse(ok, result, error, statusCode);
        }
        catch (JsonException)
        {
            return new BrowserBridgeResponse(isSuccess, null, isSuccess ? "" : $"HTTP {statusCode}: {body}", statusCode);
        }
    }

    private static string NormalizeBaseUrl(string? baseUrl)
    {
        var raw = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsLoopback)
        {
            throw new ArgumentException($"BrowserBridgeClient requires a loopback HTTP URL, got '{raw}'.", nameof(baseUrl));
        }
        return raw;
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
