using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>Outcome of one phone command, as the brain's phone hub reports it.</summary>
public sealed record PhoneCommandResult(bool Ok, string Status, string Detail, string Error);

/// <summary>
/// LAN bridge that forwards phone-targeted voice commands
/// (e.g. "open Zomato on my phone") to the paired Android companion app.
///
/// The brain's phone hub (src/voxclick/server/phone.py) owns the token and the
/// command queue; the app only queues the command and asks for its outcome, so
/// the hub's HTTP routes are GET with query parameters. A command is queued
/// with the user's text as given; the hub decides what is sensitive (a share,
/// send, buy or delete needs an explicit Yes first) and the bridge asks before
/// it forwards one.
/// </summary>
public static class AndroidBridge
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static readonly Regex _phoneSuffix = new(
        @"\s+on\s+(?:my\s+)?(?:phone|android|mobile)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex _sensitive = new(
        @"\b(?:send|share|forward|message|whatsapp|sms|text|email|mail|call|dial|pay|buy|order|purchase|checkout|" +
        @"delete|remove|transfer|book|tweet|post|reply|publish)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Parse "open Zomato on my phone" into a phone action, or false.</summary>
    public static bool TryParse(string text, out string action, out string target, out string raw)
    {
        action = "";
        target = "";
        raw = "";
        if (string.IsNullOrWhiteSpace(text) || !_phoneSuffix.IsMatch(text))
            return false;

        var cleaned = _phoneSuffix.Replace(text, "").Trim();
        action = cleaned.StartsWith("open ", StringComparison.OrdinalIgnoreCase) ? "open_app" : "command";
        target = action == "open_app" ? cleaned.Substring(5).Trim() : cleaned;
        raw = text.Trim();
        return target.Length > 0;
    }

    /// <summary>True when the action touches other people or money and must be confirmed first.</summary>
    public static bool IsSensitive(string action, string target) =>
        _sensitive.IsMatch($"{action} {target}");

    /// <summary>
    /// Queue a command on the brain's phone hub. Returns the command id, or an
    /// empty string on failure with <paramref name="error"/> set. GET only:
    /// the websockets listener rejects POST before routing reaches the hub.
    /// </summary>
    public static async Task<(string Id, string Error)> QueueAsync(
        string bridgeUrl,
        string token,
        string action,
        string target,
        string raw,
        bool confirm,
        CancellationToken cancellation = default)
    {
        var baseUrl = NormalizeUrl(bridgeUrl);
        if (baseUrl.Length == 0)
            return ("", "Set PhoneBridgeUrl in Settings first");

        var url = $"{baseUrl}/phone/command?action={Uri.EscapeDataString(action)}" +
                  $"&target={Uri.EscapeDataString(target)}" +
                  $"&raw={Uri.EscapeDataString(raw)}" +
                  (confirm ? "&confirm=1" : "");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(token))
                request.Headers.Add("X-VoxClick-Token", token);
            using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return (ExtractId(body), "");
            if ((int)response.StatusCode == 401)
                return ("", "The phone bridge rejected the token: pair again in Settings > Phone");
            if ((int)response.StatusCode == 403)
                return ("", "Confirmation needed before sending this to the phone");
            return ("", $"The phone bridge answered HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return ("", "cancelled");
        }
        catch (Exception)
        {
            return ("", "The phone bridge did not answer: is the brain running?");
        }
    }

    /// <summary>The command's outcome, or null while the phone has not answered yet.</summary>
    public static async Task<PhoneCommandResult?> OutcomeAsync(
        string bridgeUrl,
        string token,
        string commandId,
        CancellationToken cancellation = default)
    {
        var baseUrl = NormalizeUrl(bridgeUrl);
        if (baseUrl.Length == 0 || string.IsNullOrWhiteSpace(commandId))
            return null;
        try
        {
            var url = $"{baseUrl}/phone/outcome?id={Uri.EscapeDataString(commandId)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(token))
                request.Headers.Add("X-VoxClick-Token", token);
            using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            var body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            var status = ExtractString(body, "status");
            if (status is not ("done" or "failed"))
                return null;
            var ok = status == "done";
            return new PhoneCommandResult(
                ok,
                status,
                ExtractString(body, "result"),
                ExtractString(body, "error"));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Wait up to <paramref name="timeout"/> for the phone to report the command.</summary>
    public static async Task<PhoneCommandResult?> WaitOutcomeAsync(
        string bridgeUrl,
        string token,
        string commandId,
        TimeSpan timeout,
        CancellationToken cancellation = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var result = await OutcomeAsync(bridgeUrl, token, commandId, cancellation).ConfigureAwait(false);
            if (result != null)
                return result;
            try { await Task.Delay(250, cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) { return null; }
        }
        return null;
    }

    private static string ExtractId(string body) => ExtractString(body, "id");

    private static string ExtractString(string body, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";
        }
        catch (JsonException)
        {
        }
        return "";
    }

    /// <summary>
    /// The phone hub's HTTP address from the brain's WebSocket URL
    /// (ws://host:port/v1/session -> http://host:port), so a paired phone
    /// reaches the same listener without a second setting.
    /// </summary>
    public static string UrlFromBrain(string? brainUrl)
    {
        var url = (brainUrl ?? "").Trim();
        if (url.Length == 0)
            return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return "";
        var scheme = uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase) ? "https" : "http";
        return $"{scheme}://{uri.Host}:{uri.Port}";
    }

    /// <summary>The base URL with a scheme and without a trailing slash, or "" when blank.</summary>
    public static string NormalizeUrl(string? bridgeUrl)
    {
        var url = (bridgeUrl ?? "").Trim();
        if (url.Length == 0)
            return "";
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;
        return url.TrimEnd('/');
    }

    }