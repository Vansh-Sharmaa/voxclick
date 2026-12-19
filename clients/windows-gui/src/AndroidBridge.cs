using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Freefall.Windows;

/// <summary>
/// Lightweight LAN bridge that forwards phone-targeted voice commands
/// (e.g. "open Zomato on my phone") to a paired Android companion app.
/// </summary>
public static class AndroidBridge
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static readonly Regex _phoneSuffix = new(
        @"\s+on\s+(?:my\s+)?(?:phone|android|mobile)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool TryHandle(string text, string bridgeUrl, string token, out string status)
    {
        status = "";
        if (string.IsNullOrWhiteSpace(text) || !_phoneSuffix.IsMatch(text))
            return false;

        if (string.IsNullOrWhiteSpace(bridgeUrl))
        {
            status = "Set PhoneBridgeUrl in Settings first";
            return true;
        }

        var cleaned = _phoneSuffix.Replace(text, "").Trim();
        var action = cleaned.StartsWith("open ", StringComparison.OrdinalIgnoreCase) ? "open_app" : "command";
        var target = action == "open_app" ? cleaned.Substring(5).Trim() : cleaned;

        var url = bridgeUrl.TrimEnd('/') + "/command";
        var payload = JsonSerializer.Serialize(new { action, target, raw = text });

        _ = Task.Run(async () =>
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(token))
                    req.Headers.Add("X-VoxClick-Token", token);
                await _http.SendAsync(req).ConfigureAwait(false);
            }
            catch { }
        });

        status = $"Sent to phone: {target}";
        return true;
    }
}
