using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// One tiny real call to a provider before a pasted key is saved, so a bad
/// key is refused in the app instead of failing later mid-task.
///
/// Only free metadata endpoints (GET /models, OpenRouter's /key) are used:
/// no tokens are generated, so testing never charges. A provider with no
/// known probe (or an unreachable network) still saves the key, but says
/// plainly that it was not tested.
/// </summary>
public static class KeyProbe
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>Save = keep the key; Message is shown to the user as is.</summary>
    public sealed record Result(bool Save, string Message);

    /// <summary>Probe the provider that owns <paramref name="envVar"/> with <paramref name="key"/>.</summary>
    public static async Task<Result> TestAsync(string envVar, string key)
    {
        var entry = ProviderCatalog.Current.Providers.FirstOrDefault(
            e => e.KeyEnvs.Any(k => k.Equals(envVar, StringComparison.OrdinalIgnoreCase)));
        if (entry == null)
            return new Result(true, "saved (no test for this key).");

        var baseUrl = (entry.BaseUrl ?? "").TrimEnd('/');
        if (baseUrl.Length == 0)
            return new Result(true, "saved (this provider has no endpoint to test).");

        using var request = new HttpRequestMessage(HttpMethod.Get, null as Uri) { };
        switch (entry.Id)
        {
            case "gemini":
            case "gemini-live":
            case "gemini-computer-use":
                // Google takes the key in the query string on its metadata endpoint.
                request.RequestUri = new Uri($"{baseUrl}/models?key={Uri.EscapeDataString(key)}");
                break;
            case "openrouter":
                request.RequestUri = new Uri($"{baseUrl}/key");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                break;
            case "anthropic":
                request.RequestUri = new Uri($"{baseUrl}/models");
                request.Headers.TryAddWithoutValidation("x-api-key", key);
                request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                break;
            default:
                request.RequestUri = new Uri($"{baseUrl}/models");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                break;
        }

        try
        {
            using var response = await Http.SendAsync(request);
            var code = (int)response.StatusCode;
            if (code is >= 200 and < 300) return new Result(true, "checked: the provider accepted the key.");
            if (code is 401 or 403) return new Result(false, $"the provider refused this key (HTTP {code}); not saved.");
            return new Result(true, $"saved, but the provider answered HTTP {code}, so the key is untested.");
        }
        catch (Exception exc) when (exc is HttpRequestException or TaskCanceledException)
        {
            return new Result(true, $"saved, but {entry.Name} could not be reached to test it.");
        }
    }
}
