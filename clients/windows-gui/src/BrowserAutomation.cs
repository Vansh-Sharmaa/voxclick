using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

public enum BrowserFailureKind
{
    None,
    Disabled,
    InvalidUrl,
    Unavailable,
    Timeout,
    Failed,
}

public sealed record BrowserResult(bool Success, string Message = "", string Value = "")
{
    public BrowserFailureKind FailureKind { get; init; } = BrowserFailureKind.None;

    public static BrowserResult Ok(string message = "", string value = "") => new(true, message, value);
    public static BrowserResult Fail(string message = "", BrowserFailureKind kind = BrowserFailureKind.Failed) =>
        new(false, message) { FailureKind = kind };
}

/// <summary>
/// Decides whether a failed CDP navigation may be retried by opening the URL
/// once in the user's browser/default browser. A timeout means the CDP command
/// may already have reached the browser, so it must never trigger a second open.
/// </summary>
public static class BrowserNavigationPolicy
{
    public static bool AllowsDirectOpen(BrowserResult? result) =>
        result != null &&
        !result.Success &&
        (result.FailureKind == BrowserFailureKind.Unavailable ||
         result.FailureKind == BrowserFailureKind.Disabled);
}

public readonly record struct BrowserKeySpec(string Key, string Code, int VirtualKey, int Modifiers);

/// <summary>Data table of search/play URL templates; no per-song or per-site code paths.</summary>
public static class BrowserSiteTemplates
{
    public sealed record SiteTemplate(string Key, string DisplayName, string[] Aliases, string HomeUrl, string SearchTemplate);

    private static readonly SiteTemplate[] Sites =
    {
        new("youtube", "YouTube", new[] { "youtube", "yt", "you tube" }, "https://www.youtube.com",
            "https://www.youtube.com/results?search_query={q}"),
        new("spotify", "Spotify", new[] { "spotify" }, "https://open.spotify.com",
            "https://open.spotify.com/search/{q}"),
        new("soundcloud", "SoundCloud", new[] { "soundcloud", "sound cloud" }, "https://soundcloud.com",
            "https://soundcloud.com/search?q={q}"),
        new("apple music", "Apple Music", new[] { "apple music", "apple-music", "applemusic" }, "https://music.apple.com",
            "https://music.apple.com/search?term={q}"),
        new("google", "Google", new[] { "google", "web", "google search", "search" }, "https://www.google.com",
            "https://www.google.com/search?q={q}"),
        new("maps", "Google Maps", new[] { "maps", "google maps", "map" }, "https://www.google.com/maps",
            "https://www.google.com/maps/search/{q}"),
        new("amazon", "Amazon", new[] { "amazon" }, "https://www.amazon.com",
            "https://www.amazon.com/s?k={q}"),
        new("github", "GitHub", new[] { "github", "git hub" }, "https://github.com",
            "https://github.com/search?q={q}"),
        new("bing", "Bing", new[] { "bing" }, "https://www.bing.com",
            "https://www.bing.com/search?q={q}"),
        new("duckduckgo", "DuckDuckGo", new[] { "duckduckgo", "duck", "duck duck go" }, "https://duckduckgo.com",
            "https://duckduckgo.com/?q={q}"),
        new("wikipedia", "Wikipedia", new[] { "wikipedia", "wiki" }, "https://www.wikipedia.org",
            "https://en.wikipedia.org/w/index.php?search={q}"),
    };

    public static IReadOnlyList<SiteTemplate> All => Sites;

    public static string DefaultPlaySite => "youtube";

    public static bool TryFind(string? site, out SiteTemplate template)
    {
        var wanted = Collapse((site ?? string.Empty).Trim().ToLowerInvariant());
        foreach (var candidate in Sites)
        {
            if (candidate.Key == wanted || candidate.Aliases.Contains(wanted))
            {
                template = candidate;
                return true;
            }
        }
        template = Sites[0];
        return false;
    }

    public static string BuildSearchUrl(string? site, string? query)
    {
        var q = Uri.EscapeDataString((query ?? string.Empty).Trim());
        if (!TryFind(site, out var template))
        {
            template = Sites.First(s => s.Key == "google");
        }
        return template.SearchTemplate.Replace("{q}", q, StringComparison.Ordinal);
    }

    public static string BuildPlayUrl(string? query, string? site = null)
    {
        var chosen = string.IsNullOrWhiteSpace(site) ? DefaultPlaySite : site;
        return BuildSearchUrl(chosen, query);
    }

    public static string DisplayNameForUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "browser";
        foreach (var site in Sites)
        {
            if (Uri.TryCreate(site.HomeUrl, UriKind.Absolute, out var home) &&
                string.Equals(home.Host, uri.Host, StringComparison.OrdinalIgnoreCase))
            {
                return site.DisplayName;
            }
        }
        return uri.Host;
    }

    private static string Collapse(string value) =>
        string.Join(" ", value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}

public static class BrowserUrlPolicy
{
    public static bool TryNormalizeHttpUrl(string? raw, out string url)
    {
        url = string.Empty;
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return false;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (uri.Host.Length == 0) return false;
        // Never accept embedded credentials in a URL we might log or navigate.
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        url = uri.AbsoluteUri;
        return true;
    }

    public static bool IsLoopbackHost(string? host)
    {
        var h = (host ?? string.Empty).Trim().Trim('[', ']').ToLowerInvariant();
        return h is "127.0.0.1" or "localhost" or "::1";
    }

    public static bool IsLoopbackWebSocket(string? wsUrl, int expectedPort)
    {
        if (!Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase)) return false;
        if (!IsLoopbackHost(uri.Host)) return false;
        return uri.Port == expectedPort;
    }

    public static bool TryDebugPort(string? raw, out int port)
    {
        port = 0;
        if (!int.TryParse((raw ?? string.Empty).Trim(), out var parsed)) return false;
        if (parsed < 1 || parsed > 65535) return false;
        port = parsed;
        return true;
    }

    /// <summary>Parses one or more comma/semicolon/space separated CDP debug ports.</summary>
    public static int[] ParseDebugPorts(string? raw, int[]? fallback = null)
    {
        var ports = new List<int>();
        foreach (var part in (raw ?? string.Empty).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryDebugPort(part, out var port)) continue;
            if (!ports.Contains(port)) ports.Add(port);
        }
        if (ports.Count > 0) return ports.ToArray();
        return fallback ?? new[] { 9222 };
    }
}

public static class BrowserKeyMap
{
    private static readonly Dictionary<string, (string Key, string Code, int Vk)> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = ("Enter", "Enter", 13),
        ["return"] = ("Enter", "Enter", 13),
        ["tab"] = ("Tab", "Tab", 9),
        ["escape"] = ("Escape", "Escape", 27),
        ["esc"] = ("Escape", "Escape", 27),
        ["space"] = (" ", "Space", 32),
        ["backspace"] = ("Backspace", "Backspace", 8),
        ["delete"] = ("Delete", "Delete", 46),
        ["insert"] = ("Insert", "Insert", 45),
        ["up"] = ("ArrowUp", "ArrowUp", 38),
        ["arrowup"] = ("ArrowUp", "ArrowUp", 38),
        ["down"] = ("ArrowDown", "ArrowDown", 40),
        ["arrowdown"] = ("ArrowDown", "ArrowDown", 40),
        ["left"] = ("ArrowLeft", "ArrowLeft", 37),
        ["arrowleft"] = ("ArrowLeft", "ArrowLeft", 37),
        ["right"] = ("ArrowRight", "ArrowRight", 39),
        ["arrowright"] = ("ArrowRight", "ArrowRight", 39),
        ["home"] = ("Home", "Home", 36),
        ["end"] = ("End", "End", 35),
        ["pageup"] = ("PageUp", "PageUp", 33),
        ["pagedown"] = ("PageDown", "PageDown", 34),
    };

    public static bool TryParse(string? combo, out BrowserKeySpec spec)
    {
        spec = default;
        var raw = (combo ?? string.Empty).Trim();
        if (raw.Length == 0) return false;
        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        var modifiers = 0;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "alt": modifiers |= 1; break;
                case "ctrl":
                case "control": modifiers |= 2; break;
                case "meta":
                case "win":
                case "cmd":
                case "command": modifiers |= 4; break;
                case "shift": modifiers |= 8; break;
                default: return false;
            }
        }

        var key = parts[^1];
        for (var f = 1; f <= 12; f++)
        {
            if (key.Equals("f" + f, StringComparison.OrdinalIgnoreCase))
            {
                spec = new BrowserKeySpec("F" + f, "F" + f, 111 + f, modifiers);
                return true;
            }
        }
        if (Named.TryGetValue(key, out var named))
        {
            spec = new BrowserKeySpec(named.Key, named.Code, named.Vk, modifiers);
            return true;
        }
        if (key.Length == 1)
        {
            var ch = char.ToUpperInvariant(key[0]);
            if (ch is >= 'A' and <= 'Z')
            {
                spec = new BrowserKeySpec(key.ToLowerInvariant(), "Key" + ch, ch, modifiers);
                return true;
            }
            if (ch is >= '0' and <= '9')
            {
                spec = new BrowserKeySpec(key, "Digit" + ch, ch, modifiers);
                return true;
            }
        }
        return false;
    }
}

/// <summary>Pure classification of browser DOM operations for approval gating.</summary>
public static class BrowserDomPolicy
{
    private static readonly string[] MutatingOperations =
    {
        "click", "fill", "press", "key", "type", "scroll", "navigate", "open", "goto", "back",
    };

    public static string Normalize(string? operation)
    {
        var op = (operation ?? string.Empty).Trim().ToLowerInvariant();
        if (op.Length == 0) return "snapshot";
        return op switch
        {
            "snapshot" or "read" or "click" or "fill" or "press" or "key" or "type" or
            "scroll" or "navigate" or "open" or "goto" or "back" => op,
            _ => string.Empty,
        };
    }

    public static bool IsMutating(string? operation)
    {
        var op = Normalize(operation);
        return op.Length > 0 && MutatingOperations.Contains(op, StringComparer.Ordinal);
    }

    public static int CountElements(string? snapshotJson)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(snapshotJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("elements", out var elements) &&
                elements.ValueKind == JsonValueKind.Array)
            {
                return elements.GetArrayLength();
            }
        }
        catch (JsonException) { }
        return 0;
    }
}

public interface IBrowserBackend : IAsyncDisposable
{
    bool IsConnected { get; }
    Task<bool> ConnectAsync(CancellationToken token);
    Task<BrowserResult> NavigateAsync(string url, CancellationToken token);
    Task<BrowserResult> ClickAsync(string target, CancellationToken token);
    Task<BrowserResult> TypeAsync(string text, CancellationToken token);
    Task<BrowserResult> PressAsync(string key, CancellationToken token);
    Task<BrowserResult> ReadPageAsync(CancellationToken token);
    Task<BrowserResult> ScreenshotAsync(CancellationToken token);

    // DOM-path operations have default implementations so older/test backends
    // keep compiling and simply report the DOM path as unavailable.
    Task<bool> ConnectForDomAsync(CancellationToken token) => ConnectAsync(token);

    Task<BrowserResult> SnapshotAsync(int maxElements, int maxChars, CancellationToken token) =>
        Task.FromResult(BrowserResult.Fail("browser snapshot unavailable", BrowserFailureKind.Unavailable));

    Task<BrowserResult> FillAsync(string target, string text, CancellationToken token) =>
        Task.FromResult(BrowserResult.Fail("browser fill unavailable", BrowserFailureKind.Unavailable));

    Task<BrowserResult> ScrollAsync(string direction, CancellationToken token) =>
        Task.FromResult(BrowserResult.Fail("browser scroll unavailable", BrowserFailureKind.Unavailable));
}

/// <summary>
/// Persistent browser tool adapter. Uses a replaceable CDP backend (or a test
/// double) and exposes navigate/search/play/click/type/press/readPage/screenshot
/// with bounded timeouts. Failures return quickly so callers can fall back to
/// the native/UIA path.
/// </summary>
public sealed class BrowserAutomation : IDisposable
{
    public const int DefaultOperationTimeoutMs = 900;
    public const int DomOperationTimeoutMs = 2400;
    public const int DomConnectTimeoutMs = 6500;

    public const string BridgeUrlEnvVar = "VOXCLICK_BROWSER_BRIDGE_URL";
    public const string BridgeTokenEnvVar = "VOXCLICK_BROWSER_BRIDGE_TOKEN";

    private readonly IBrowserBackend _backend;
    private readonly BrowserBridgeClient? _bridge;
    private readonly int _operationTimeoutMs;
    private readonly bool _enabled;

    public BrowserAutomation(IBrowserBackend? backend = null, int operationTimeoutMs = DefaultOperationTimeoutMs, bool? enabled = null)
    {
        _bridge = backend is null ? TryCreateBridgeClient() : null;
        _backend = backend ?? CreateDefaultBackend(_bridge);
        _operationTimeoutMs = Math.Clamp(operationTimeoutMs, 100, 15000);
        _enabled = enabled ?? SpeedFlags.FromEnvironment().BrowserAutomation;
    }

    public static bool Enabled => SpeedFlags.FromEnvironment().BrowserAutomation;

    public bool IsEnabled => _enabled;
    public bool IsConnected => _backend.IsConnected;

    /// <summary>True when the Chrome extension bridge can be used as a CDP fallback.</summary>
    public bool HasBridgeFallback => _bridge != null;

    private static BrowserBridgeClient? TryCreateBridgeClient()
    {
        try
        {
            var baseUrl = Environment.GetEnvironmentVariable(BridgeUrlEnvVar);
            var token = Environment.GetEnvironmentVariable(BridgeTokenEnvVar);
            return new BrowserBridgeClient(baseUrl, token);
        }
        catch (Exception ex)
        {
            try { StartupLog.Note("browser", "bridge client unavailable: " + ex.GetType().Name); } catch { }
            return null;
        }
    }

    private static IBrowserBackend CreateDefaultBackend(BrowserBridgeClient? bridge)
    {
        var cdp = new CdpBrowserBackend();
        if (bridge is null) return cdp;
        return new FallbackBrowserBackend(cdp, new BrowserBridgeBackend(bridge));
    }

    /// <summary>
    /// Chrome extension bridge status check (the fallback path when CDP remote
    /// debugging is not available).
    /// </summary>
    public Task<BrowserResult> BridgeStatusAsync(CancellationToken token = default) =>
        RunBridgeAsync((client, ct) => client.GetStatusAsync(ct), token, "bridgeStatus");

    /// <summary>Lists the tabs the Chrome extension bridge can drive.</summary>
    public Task<BrowserResult> BridgeListTabsAsync(CancellationToken token = default) =>
        RunBridgeAsync((client, ct) => client.ListTabsAsync(ct), token, "bridgeTabs");

    /// <summary>Reads the current page text through the Chrome extension bridge.</summary>
    public Task<BrowserResult> BridgeReadPageAsync(int? tabId = null, int? maxLength = null, CancellationToken token = default) =>
        RunBridgeAsync((client, ct) => client.ReadPageAsync(tabId, maxLength, ct), token, "bridgeReadPage");

    /// <summary>Clicks a CSS selector through the Chrome extension bridge.</summary>
    public Task<BrowserResult> BridgeClickSelectorAsync(string? selector, int? tabId = null, CancellationToken token = default) =>
        RunBridgeAsync((client, ct) => client.ClickSelectorAsync(selector ?? string.Empty, tabId, ct), token, "bridgeClick");

    /// <summary>Types into a CSS selector through the Chrome extension bridge.</summary>
    public Task<BrowserResult> BridgeTypeSelectorAsync(string? selector, string? text, bool clear = true, bool submit = false, int? tabId = null, CancellationToken token = default) =>
        RunBridgeAsync((client, ct) => client.TypeSelectorAsync(selector ?? string.Empty, text ?? string.Empty, clear, submit, tabId, ct), token, "bridgeType");

    /// <summary>Scrolls the page through the Chrome extension bridge.</summary>
    public Task<BrowserResult> BridgeScrollAsync(string? direction = "down", int amount = 500, string? selector = null, int? tabId = null, CancellationToken token = default) =>
        RunBridgeAsync((client, ct) => client.ScrollAsync(direction ?? "down", amount, selector, tabId, ct), token, "bridgeScroll");

    private async Task<BrowserResult> RunBridgeAsync(
        Func<BrowserBridgeClient, CancellationToken, Task<BrowserBridgeResponse>> call,
        CancellationToken token,
        string name)
    {
        if (!_enabled) return BrowserResult.Fail("browser automation disabled", BrowserFailureKind.Disabled);
        var client = _bridge;
        if (client is null) return BrowserResult.Fail("browser bridge unavailable", BrowserFailureKind.Unavailable);
        return await RunAsync(async ct =>
        {
            var reply = await call(client, ct).ConfigureAwait(false);
            return BrowserBridgeBackend.ToResult(reply, name);
        }, token, name, Math.Max(_operationTimeoutMs, DomOperationTimeoutMs)).ConfigureAwait(false);
    }

    public async Task<bool> WarmAsync(CancellationToken token = default)
    {
        if (!_enabled) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Math.Max(_operationTimeoutMs, 1500));
            return await _backend.ConnectAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    public void WarmInBackground()
    {
        if (!_enabled) return;
        _ = Task.Run(async () =>
        {
            try { await WarmAsync(CancellationToken.None).ConfigureAwait(false); }
            catch { }
        });
    }

    public async Task<BrowserResult> NavigateAsync(string? url, CancellationToken token = default)
    {
        if (!_enabled) return BrowserResult.Fail("browser automation disabled", BrowserFailureKind.Disabled);
        if (!BrowserUrlPolicy.TryNormalizeHttpUrl(url, out var normalized))
        {
            return BrowserResult.Fail("invalid or unsafe URL", BrowserFailureKind.InvalidUrl);
        }
        return await RunAsync(async ct =>
        {
            if (!await _backend.ConnectAsync(ct).ConfigureAwait(false))
            {
                return BrowserResult.Fail("browser unavailable", BrowserFailureKind.Unavailable);
            }
            return await _backend.NavigateAsync(normalized, ct).ConfigureAwait(false);
        }, token, operationName: "navigate").ConfigureAwait(false);
    }

    public Task<BrowserResult> SearchAsync(string? site, string? query, CancellationToken token = default) =>
        NavigateAsync(BrowserSiteTemplates.BuildSearchUrl(site, query), token);

    public Task<BrowserResult> PlayAsync(string? query, string? site = null, CancellationToken token = default) =>
        NavigateAsync(BrowserSiteTemplates.BuildPlayUrl(query, site), token);

    public Task<BrowserResult> ClickAsync(string? target, CancellationToken token = default) =>
        RunConnectedAsync(ct => _backend.ClickAsync(target ?? string.Empty, ct), token, "click");

    public Task<BrowserResult> TypeAsync(string? text, CancellationToken token = default) =>
        RunConnectedAsync(ct => _backend.TypeAsync(text ?? string.Empty, ct), token, "type");

    public Task<BrowserResult> PressAsync(string? key, CancellationToken token = default) =>
        RunConnectedAsync(ct => _backend.PressAsync(key ?? string.Empty, ct), token, "press");

    public Task<BrowserResult> ReadPageAsync(CancellationToken token = default) =>
        RunConnectedAsync(ct => _backend.ReadPageAsync(ct), token, "readPage");

    public Task<BrowserResult> ScreenshotAsync(CancellationToken token = default) =>
        RunConnectedAsync(ct => _backend.ScreenshotAsync(ct), token, "screenshot");

    public async Task<bool> EnsureDomConnectedAsync(CancellationToken token = default)
    {
        if (!_enabled) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Math.Max(_operationTimeoutMs, DomConnectTimeoutMs));
            return await _backend.ConnectForDomAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    public Task<BrowserResult> SnapshotAsync(int maxElements = 60, int maxChars = 3000, CancellationToken token = default) =>
        RunDomAsync(ct => _backend.SnapshotAsync(maxElements, maxChars, ct), token, "snapshot");

    public Task<BrowserResult> DomClickAsync(string? target, CancellationToken token = default) =>
        RunDomAsync(ct => _backend.ClickAsync(target ?? string.Empty, ct), token, "click");

    public Task<BrowserResult> DomTypeAsync(string? text, CancellationToken token = default) =>
        RunDomAsync(ct => _backend.TypeAsync(text ?? string.Empty, ct), token, "type");

    public Task<BrowserResult> DomFillAsync(string? target, string? text, CancellationToken token = default) =>
        RunDomAsync(ct => _backend.FillAsync(target ?? string.Empty, text ?? string.Empty, ct), token, "fill");

    public Task<BrowserResult> DomPressAsync(string? key, CancellationToken token = default) =>
        RunDomAsync(ct => _backend.PressAsync(key ?? string.Empty, ct), token, "press");

    public Task<BrowserResult> DomReadAsync(CancellationToken token = default) =>
        RunDomAsync(ct => _backend.ReadPageAsync(ct), token, "readPage");

    public Task<BrowserResult> DomScrollAsync(string? direction, CancellationToken token = default) =>
        RunDomAsync(ct => _backend.ScrollAsync(direction ?? "down", ct), token, "scroll");

    public async Task<BrowserResult> DomNavigateAsync(string? url, CancellationToken token = default)
    {
        if (!_enabled) return BrowserResult.Fail("browser automation disabled", BrowserFailureKind.Disabled);
        if (!BrowserUrlPolicy.TryNormalizeHttpUrl(url, out var normalized))
        {
            return BrowserResult.Fail("invalid or unsafe URL", BrowserFailureKind.InvalidUrl);
        }
        return await RunDomAsync(ct => _backend.NavigateAsync(normalized, ct), token, "navigate").ConfigureAwait(false);
    }

    private async Task<BrowserResult> RunConnectedAsync(
        Func<CancellationToken, Task<BrowserResult>> operation,
        CancellationToken token,
        string name)
    {
        if (!_enabled) return BrowserResult.Fail("browser automation disabled", BrowserFailureKind.Disabled);
        return await RunAsync(async ct =>
        {
            if (!await _backend.ConnectAsync(ct).ConfigureAwait(false))
            {
                return BrowserResult.Fail("browser unavailable", BrowserFailureKind.Unavailable);
            }
            return await operation(ct).ConfigureAwait(false);
        }, token, name).ConfigureAwait(false);
    }

    private async Task<BrowserResult> RunDomAsync(
        Func<CancellationToken, Task<BrowserResult>> operation,
        CancellationToken token,
        string name)
    {
        if (!_enabled) return BrowserResult.Fail("browser automation disabled", BrowserFailureKind.Disabled);
        return await RunAsync(async ct =>
        {
            if (!await _backend.ConnectForDomAsync(ct).ConfigureAwait(false))
            {
                return BrowserResult.Fail("browser unavailable for DOM control", BrowserFailureKind.Unavailable);
            }
            return await operation(ct).ConfigureAwait(false);
        }, token, name, Math.Max(_operationTimeoutMs, DomConnectTimeoutMs)).ConfigureAwait(false);
    }

    private async Task<BrowserResult> RunAsync(
        Func<CancellationToken, Task<BrowserResult>> operation,
        CancellationToken token,
        string operationName,
        int? timeoutMs = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(timeoutMs.HasValue ? Math.Max(_operationTimeoutMs, timeoutMs.Value) : _operationTimeoutMs);
        try
        {
            return await operation(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return BrowserResult.Fail(operationName + " timed out", BrowserFailureKind.Timeout);
        }
        catch (Exception ex)
        {
            try { StartupLog.Note("browser", $"{operationName} failed: {ex.GetType().Name}"); } catch { }
            return BrowserResult.Fail(ex.Message, BrowserFailureKind.Failed);
        }
    }

    public void Dispose()
    {
        try { _backend.DisposeAsync().AsTask().Wait(250); } catch { }
        // The bridge client is owned by the fallback backend when one was built;
        // disposing it twice is harmless.
        try { _bridge?.Dispose(); } catch { }
    }
}

/// <summary>
/// Browser backend backed by the VoxClick Chrome Native Messaging bridge.
/// Used when Chrome's CDP remote debugging endpoint is unavailable. It
/// covers the bridge verbs: status, list_tabs, read_page, click_selector,
/// type_selector and scroll.
/// </summary>
public sealed class BrowserBridgeBackend : IBrowserBackend
{
    private readonly BrowserBridgeClient _client;
    private volatile bool _connected;
    private volatile bool _disposed;

    public BrowserBridgeBackend(BrowserBridgeClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public bool IsConnected => !_disposed && _connected;

    public async Task<bool> ConnectAsync(CancellationToken token)
    {
        if (_disposed) return false;
        try
        {
            var reply = await _client.GetStatusAsync(token).ConfigureAwait(false);
            _connected = reply.Ok;
            return _connected;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            _connected = false;
            return false;
        }
    }

    public Task<bool> ConnectForDomAsync(CancellationToken token) => ConnectAsync(token);

    public Task<BrowserResult> NavigateAsync(string url, CancellationToken token) =>
        Task.FromResult(BrowserResult.Fail("browser bridge does not support navigation", BrowserFailureKind.Unavailable));

    public async Task<BrowserResult> ClickAsync(string target, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(target))
            return BrowserResult.Fail("selector required", BrowserFailureKind.Failed);
        try
        {
            var reply = await _client.ClickSelectorAsync(target.Trim(), tabId: null, token).ConfigureAwait(false);
            return Record(reply, "clicked");
        }
        catch (ArgumentException ex)
        {
            return BrowserResult.Fail(ex.Message, BrowserFailureKind.Failed);
        }
    }

    public async Task<BrowserResult> TypeAsync(string text, CancellationToken token)
    {
        if (string.IsNullOrEmpty(text)) return BrowserResult.Ok("typed");
        try
        {
            // The bridge types into a selector; ":focus" targets whatever the
            // caller just clicked/focused without needing a selector here.
            var reply = await _client.TypeSelectorAsync(":focus", text, clear: false, submit: false, tabId: null, token)
                .ConfigureAwait(false);
            return Record(reply, "typed");
        }
        catch (ArgumentException ex)
        {
            return BrowserResult.Fail(ex.Message, BrowserFailureKind.Failed);
        }
    }

    public Task<BrowserResult> PressAsync(string key, CancellationToken token) =>
        Task.FromResult(BrowserResult.Fail("browser bridge does not support key presses", BrowserFailureKind.Unavailable));

    public async Task<BrowserResult> ReadPageAsync(CancellationToken token)
    {
        var reply = await _client.ReadPageAsync(tabId: null, maxLength: null, token).ConfigureAwait(false);
        return Record(reply, "readPage");
    }

    public Task<BrowserResult> ScreenshotAsync(CancellationToken token) =>
        Task.FromResult(BrowserResult.Fail("browser bridge does not support screenshots", BrowserFailureKind.Unavailable));

    public async Task<BrowserResult> SnapshotAsync(int maxElements, int maxChars, CancellationToken token)
    {
        var page = await ReadPageAsync(token).ConfigureAwait(false);
        if (!page.Success || string.IsNullOrWhiteSpace(page.Value)) return page;
        try
        {
            using var doc = JsonDocument.Parse(page.Value);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var root = doc.RootElement;
                var title = root.TryGetProperty("title", out var titleProp) && titleProp.ValueKind == JsonValueKind.String
                    ? titleProp.GetString() ?? string.Empty
                    : string.Empty;
                var url = root.TryGetProperty("url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                    ? urlProp.GetString() ?? string.Empty
                    : string.Empty;
                var text = root.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String
                    ? textProp.GetString() ?? string.Empty
                    : string.Empty;
                var hasElements = false;
                JsonElement elements = default;
                if (root.TryGetProperty("elements", out var elementsProp) && elementsProp.ValueKind == JsonValueKind.Array)
                {
                    elements = elementsProp;
                    hasElements = true;
                }
                else if (root.TryGetProperty("interactive", out var interactiveProp) && interactiveProp.ValueKind == JsonValueKind.Array)
                {
                    elements = interactiveProp;
                    hasElements = true;
                }
                var snapshot = hasElements
                    ? JsonSerializer.Serialize(new { title, url, elements, text })
                    : JsonSerializer.Serialize(new { title, url, text });
                return BrowserResult.Ok("snapshot", snapshot);
            }
        }
        catch (JsonException)
        {
            // Fall through to the raw bridge payload.
        }
        return BrowserResult.Ok("snapshot", page.Value);
    }

    public async Task<BrowserResult> FillAsync(string target, string text, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(target))
            return BrowserResult.Fail("selector required", BrowserFailureKind.Failed);
        try
        {
            var reply = await _client.TypeSelectorAsync(target.Trim(), text ?? string.Empty, clear: true, submit: false, tabId: null, token)
                .ConfigureAwait(false);
            return Record(reply, "filled");
        }
        catch (ArgumentException ex)
        {
            return BrowserResult.Fail(ex.Message, BrowserFailureKind.Failed);
        }
    }

    public async Task<BrowserResult> ScrollAsync(string direction, CancellationToken token)
    {
        var reply = await _client.ScrollAsync(direction ?? "down", 500, selector: null, tabId: null, token)
            .ConfigureAwait(false);
        return Record(reply, "scrolled");
    }

    private BrowserResult Record(BrowserBridgeResponse reply, string operation)
    {
        if (reply.StatusCode == 0 || reply.StatusCode is 401 or 403 or 503)
        {
            _connected = false;
        }
        else if (reply.Ok)
        {
            _connected = true;
        }
        return ToResult(reply, operation);
    }

    /// <summary>Converts a bridge envelope into a <see cref="BrowserResult"/>.</summary>
    public static BrowserResult ToResult(BrowserBridgeResponse reply, string operation)
    {
        if (reply is null) return BrowserResult.Fail(operation + " failed", BrowserFailureKind.Failed);
        if (reply.Ok)
        {
            return BrowserResult.Ok(operation, ExtractValue(reply.Result));
        }

        var error = string.IsNullOrWhiteSpace(reply.Error) ? operation + " failed" : reply.Error!;
        if (string.Equals(error, "cancelled", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            return BrowserResult.Fail(error, BrowserFailureKind.Timeout);
        }

        var kind = reply.StatusCode switch
        {
            401 or 403 => BrowserFailureKind.Failed,
            408 or 504 => BrowserFailureKind.Timeout,
            404 or 503 => BrowserFailureKind.Unavailable,
            0 => BrowserFailureKind.Unavailable,
            _ => BrowserFailureKind.Failed,
        };
        return BrowserResult.Fail(error, kind);
    }

    private static string ExtractValue(JsonElement? result)
    {
        if (!result.HasValue) return string.Empty;
        var value = result.Value;
        return value.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null => string.Empty,
            JsonValueKind.String => value.GetString() ?? string.Empty,
            _ => value.GetRawText(),
        };
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _connected = false;
        // The client is owned by BrowserAutomation; do not dispose it here.
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Runs operations against the primary (CDP) backend and falls back to the
/// Chrome extension bridge when CDP remote debugging is unavailable.
/// </summary>
public sealed class FallbackBrowserBackend : IBrowserBackend
{
    private readonly IBrowserBackend _primary;
    private readonly IBrowserBackend _fallback;
    private volatile bool _preferFallback;

    public FallbackBrowserBackend(IBrowserBackend primary, IBrowserBackend fallback)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    }

    public bool IsConnected => _primary.IsConnected || _fallback.IsConnected;

    public async Task<bool> ConnectAsync(CancellationToken token)
        => await PickAsync(token, dom: false).ConfigureAwait(false) != null;

    public async Task<bool> ConnectForDomAsync(CancellationToken token)
        => await PickAsync(token, dom: true).ConfigureAwait(false) != null;

    public Task<BrowserResult> NavigateAsync(string url, CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.NavigateAsync(url, ct), token, dom: false);

    public Task<BrowserResult> ClickAsync(string target, CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.ClickAsync(target, ct), token, dom: false);

    public Task<BrowserResult> TypeAsync(string text, CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.TypeAsync(text, ct), token, dom: false);

    public Task<BrowserResult> PressAsync(string key, CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.PressAsync(key, ct), token, dom: false);

    public Task<BrowserResult> ReadPageAsync(CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.ReadPageAsync(ct), token, dom: false);

    public Task<BrowserResult> ScreenshotAsync(CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.ScreenshotAsync(ct), token, dom: false);

    public Task<BrowserResult> SnapshotAsync(int maxElements, int maxChars, CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.SnapshotAsync(maxElements, maxChars, ct), token, dom: true);

    public Task<BrowserResult> FillAsync(string target, string text, CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.FillAsync(target, text, ct), token, dom: true);

    public Task<BrowserResult> ScrollAsync(string direction, CancellationToken token)
        => RunWithFallbackAsync((backend, ct) => backend.ScrollAsync(direction, ct), token, dom: true);

    private async Task<IBrowserBackend?> PickAsync(CancellationToken token, bool dom)
    {
        if (!_preferFallback && await TryConnectAsync(_primary, token, dom).ConfigureAwait(false))
            return _primary;

        if (await TryConnectAsync(_fallback, token, dom).ConfigureAwait(false))
        {
            _preferFallback = true;
            return _fallback;
        }

        if (_preferFallback && await TryConnectAsync(_primary, token, dom).ConfigureAwait(false))
        {
            _preferFallback = false;
            return _primary;
        }

        return null;
    }

    private async Task<BrowserResult> RunWithFallbackAsync(
        Func<IBrowserBackend, CancellationToken, Task<BrowserResult>> operation,
        CancellationToken token,
        bool dom)
    {
        var backend = await PickAsync(token, dom).ConfigureAwait(false);
        if (backend == null)
            return BrowserResult.Fail("browser unavailable", BrowserFailureKind.Unavailable);

        var result = await InvokeAsync(operation, backend, token).ConfigureAwait(false);
        if (ReferenceEquals(backend, _fallback) || !AllowsFallback(result)) return result;

        if (!await TryConnectAsync(_fallback, token, dom).ConfigureAwait(false)) return result;
        _preferFallback = true;
        var fallbackResult = await InvokeAsync(operation, _fallback, token).ConfigureAwait(false);
        return fallbackResult.Success ? fallbackResult : result;
    }

    private static async Task<BrowserResult> InvokeAsync(
        Func<IBrowserBackend, CancellationToken, Task<BrowserResult>> operation,
        IBrowserBackend backend,
        CancellationToken token)
    {
        try
        {
            return await operation(backend, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return BrowserResult.Fail(ex.Message, BrowserFailureKind.Failed);
        }
    }

    private static async Task<bool> TryConnectAsync(IBrowserBackend backend, CancellationToken token, bool dom)
    {
        try
        {
            return dom
                ? await backend.ConnectForDomAsync(token).ConfigureAwait(false)
                : await backend.ConnectAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static bool AllowsFallback(BrowserResult result) =>
        !result.Success &&
        (result.FailureKind == BrowserFailureKind.Unavailable ||
         result.FailureKind == BrowserFailureKind.Disabled);

    public async ValueTask DisposeAsync()
    {
        try { await _primary.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await _fallback.DisposeAsync().ConfigureAwait(false); } catch { }
    }
}

/// <summary>
/// Single navigation gate used by the app: try CDP only when an endpoint is
/// available, otherwise open once in the browser the user is using or the
/// Windows default browser. Never opens a second browser after a timeout.
/// </summary>
public sealed class BrowserNavigator
{
    private readonly BrowserAutomation _automation;
    private readonly bool _automationEnabled;
    private readonly Func<string, CancellationToken, BrowserResult> _openDirect;

    public BrowserNavigator(
        BrowserAutomation automation,
        bool automationEnabled,
        Func<string, CancellationToken, BrowserResult>? openDirect = null)
    {
        _automation = automation ?? throw new ArgumentNullException(nameof(automation));
        _automationEnabled = automationEnabled;
        _openDirect = openDirect ?? BrowserDiscovery.OpenUrl;
    }

    public async Task<BrowserResult> NavigateAsync(string? url, CancellationToken token = default)
    {
        if (!BrowserUrlPolicy.TryNormalizeHttpUrl(url, out var normalized))
        {
            return BrowserResult.Fail("invalid or unsafe URL", BrowserFailureKind.InvalidUrl);
        }

        if (_automationEnabled)
        {
            var result = await _automation.NavigateAsync(normalized, token).ConfigureAwait(false);
            if (result.Success || !BrowserNavigationPolicy.AllowsDirectOpen(result))
            {
                return result;
            }
            try { StartupLog.Note("browser", "cdp unavailable: " + (result.Message ?? string.Empty)); } catch { }
        }

        token.ThrowIfCancellationRequested();
        return await Task.Run(() => _openDirect(normalized, token), token).ConfigureAwait(false);
    }
}

/// <summary>
/// Minimal Chrome DevTools Protocol client over a localhost-only WebSocket.
/// One browser connection is reused across commands; navigation reuses an
/// already-open tab for the target site when present.
/// </summary>
public sealed class CdpBrowserBackend : IBrowserBackend
{
    private const string Loopback = "127.0.0.1";
    private const int DefaultDebugPort = 9222;

    private readonly int _defaultPort;
    private readonly int[] _candidatePorts;
    private readonly bool _allowManagedLaunch;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMilliseconds(1200) };
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _recvCts;
    private Task? _recvTask;
    private string _baseUrl = "";
    private int _currentPort;
    private int _nextId;
    private volatile bool _disposed;

    public CdpBrowserBackend(int? debugPort = null, bool allowManagedLaunch = true)
    {
        _allowManagedLaunch = allowManagedLaunch;
        var envPort = Environment.GetEnvironmentVariable("VOXCLICK_BROWSER_DEBUG_PORT");
        if (debugPort.HasValue && debugPort.Value is >= 1 and <= 65535)
        {
            _candidatePorts = new[] { debugPort.Value };
        }
        else if (BrowserUrlPolicy.TryDebugPort(envPort, out var parsed))
        {
            _candidatePorts = new[] { parsed };
        }
        else if (!string.IsNullOrWhiteSpace(envPort))
        {
            _candidatePorts = BrowserUrlPolicy.ParseDebugPorts(envPort, new[] { DefaultDebugPort });
        }
        else
        {
            _candidatePorts = new[] { DefaultDebugPort, DefaultDebugPort + 1, DefaultDebugPort + 2 };
        }
        _defaultPort = _candidatePorts[0];
    }

    public bool IsConnected => !_disposed && _ws != null && _ws.State == WebSocketState.Open;

    public async Task<bool> ConnectAsync(CancellationToken token)
    {
        if (_disposed) return false;
        if (IsConnected) return true;
        await _connectGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (IsConnected) return true;
            return await ConnectCoreAsync(token).ConfigureAwait(false);
        }
        finally
        {
            try { _connectGate.Release(); } catch { }
        }
    }

    public async Task<bool> ConnectForDomAsync(CancellationToken token)
    {
        if (_disposed) return false;
        if (IsConnected) return true;
        if (await ConnectAsync(token).ConfigureAwait(false)) return true;
        if (!_allowManagedLaunch) return false;

        await _connectGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (IsConnected) return true;
            if (await ConnectCoreAsync(token).ConfigureAwait(false)) return true;
            var port = _candidatePorts[0];
            if (!BrowserDiscovery.TryLaunchForDebugging(port, token)) return false;
            var baseUrl = $"http://{Loopback}:{port}";
            var deadline = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (await IsEndpointAliveAsync(baseUrl, 300, token).ConfigureAwait(false))
                {
                    return await ConnectCoreAsync(token).ConfigureAwait(false);
                }
                await Task.Delay(150, token).ConfigureAwait(false);
            }
            return false;
        }
        finally
        {
            try { _connectGate.Release(); } catch { }
        }
    }

    private async Task<bool> ConnectCoreAsync(CancellationToken token)
    {
        for (var i = 0; i < _candidatePorts.Length; i++)
        {
            var port = _candidatePorts[i];
            var baseUrl = $"http://{Loopback}:{port}";
            if (!await IsEndpointAliveAsync(baseUrl, i == 0 ? 350 : 150, token).ConfigureAwait(false))
            {
                continue;
            }

            var targets = await FetchPageTargetsAsync(baseUrl, port, token).ConfigureAwait(false);
            var target = PickNormalTarget(targets)
                ?? await CreatePageTargetAsync(baseUrl, port, token).ConfigureAwait(false);
            if (target == null) continue;
            if (await AttachAsync(baseUrl, port, target.WsUrl, target.Url, token).ConfigureAwait(false))
            {
                return true;
            }
        }
        return false;
    }

    public async Task<BrowserResult> NavigateAsync(string url, CancellationToken token)
    {
        if (!BrowserUrlPolicy.TryNormalizeHttpUrl(url, out var normalized)) return BrowserResult.Fail("invalid URL");
        if (string.IsNullOrEmpty(_baseUrl)) return BrowserResult.Fail("not connected");
        var host = new Uri(normalized).Host;

        // Reuse an existing tab for this site when one is already open.
        var targets = await FetchPageTargetsAsync(_baseUrl, _currentPort, token).ConfigureAwait(false);
        var existing = targets.FirstOrDefault(t =>
            IsHttpPageUrl(t.Url) &&
            Uri.TryCreate(t.Url, UriKind.Absolute, out var u) &&
            string.Equals(u.Host, host, StringComparison.OrdinalIgnoreCase));
        if (existing != null && !string.IsNullOrEmpty(existing.WsUrl) &&
            !string.Equals(existing.WsUrl, CurrentWsUrl, StringComparison.Ordinal))
        {
            if (!await AttachAsync(_baseUrl, _currentPort, existing.WsUrl, existing.Url, token).ConfigureAwait(false))
            {
                return BrowserResult.Fail("could not attach to existing tab");
            }
        }
        else if (!IsNormalPageUrl(_currentPageUrl))
        {
            var target = PickNormalTarget(targets)
                ?? await CreatePageTargetAsync(_baseUrl, _currentPort, token).ConfigureAwait(false);
            if (target == null || string.IsNullOrEmpty(target.WsUrl))
            {
                return BrowserResult.Fail("no browser tab");
            }
            if (!string.Equals(target.WsUrl, CurrentWsUrl, StringComparison.Ordinal) &&
                !await AttachAsync(_baseUrl, _currentPort, target.WsUrl, target.Url, token).ConfigureAwait(false))
            {
                return BrowserResult.Fail("could not attach to tab");
            }
        }

        var response = await SendCommandAsync("Page.navigate", new Dictionary<string, object?> { ["url"] = normalized }, 900, token)
            .ConfigureAwait(false);
        if (!response.Success)
        {
            return BrowserResult.Fail(
                response.Error,
                string.Equals(response.Error, "timeout", StringComparison.OrdinalIgnoreCase)
                    ? BrowserFailureKind.Timeout
                    : BrowserFailureKind.Failed);
        }
        return BrowserResult.Ok("navigated", host);
    }

    public async Task<BrowserResult> ClickAsync(string target, CancellationToken token)
    {
        var expression = BuildClickExpression(target);
        var response = await EvaluateAsync(expression, token).ConfigureAwait(false);
        if (!response.Success) return response;
        return response.Value.Equals("true", StringComparison.OrdinalIgnoreCase)
            ? BrowserResult.Ok("clicked")
            : BrowserResult.Fail("element not found");
    }

    public async Task<BrowserResult> SnapshotAsync(int maxElements, int maxChars, CancellationToken token)
    {
        var elements = Math.Clamp(maxElements, 1, 120);
        var chars = Math.Clamp(maxChars, 200, 12000);
        var response = await EvaluateAsync(BuildSnapshotExpression(elements, chars), token, 2200).ConfigureAwait(false);
        if (!response.Success) return response;
        if (string.IsNullOrWhiteSpace(response.Value)) return BrowserResult.Fail("empty page snapshot");
        return BrowserResult.Ok("snapshot", response.Value);
    }

    public async Task<BrowserResult> FillAsync(string target, string text, CancellationToken token)
    {
        var response = await EvaluateAsync(BuildFillExpression(target, text), token, 1600).ConfigureAwait(false);
        if (!response.Success) return response;
        var value = (response.Value ?? string.Empty).Trim();
        if (value.Equals("ok", StringComparison.OrdinalIgnoreCase)) return BrowserResult.Ok("filled");
        if (value.Equals("sensitive", StringComparison.OrdinalIgnoreCase))
        {
            return BrowserResult.Fail("sensitive field requires manual entry", BrowserFailureKind.Failed);
        }
        return BrowserResult.Fail("field not found", BrowserFailureKind.Failed);
    }

    public async Task<BrowserResult> ScrollAsync(string direction, CancellationToken token)
    {
        var response = await EvaluateAsync(BuildScrollExpression(direction), token, 1000).ConfigureAwait(false);
        if (!response.Success) return response;
        return BrowserResult.Ok("scrolled");
    }

    public async Task<BrowserResult> TypeAsync(string text, CancellationToken token)
    {
        var response = await SendCommandAsync("Input.insertText", new Dictionary<string, object?> { ["text"] = text ?? string.Empty }, 700, token)
            .ConfigureAwait(false);
        return response.Success ? BrowserResult.Ok("typed") : BrowserResult.Fail(response.Error);
    }

    public async Task<BrowserResult> PressAsync(string key, CancellationToken token)
    {
        if (!BrowserKeyMap.TryParse(key, out var spec)) return BrowserResult.Fail("unknown key");
        var down = new Dictionary<string, object?>
        {
            ["type"] = "keyDown",
            ["key"] = spec.Key,
            ["code"] = spec.Code,
            ["windowsVirtualKeyCode"] = spec.VirtualKey,
            ["nativeVirtualKeyCode"] = spec.VirtualKey,
            ["modifiers"] = spec.Modifiers,
        };
        if (spec.Key.Length == 1 && spec.Modifiers == 0) down["text"] = spec.Key;
        var r1 = await SendCommandAsync("Input.dispatchKeyEvent", down, 600, token).ConfigureAwait(false);
        if (!r1.Success) return BrowserResult.Fail(r1.Error);
        var up = new Dictionary<string, object?>
        {
            ["type"] = "keyUp",
            ["key"] = spec.Key,
            ["code"] = spec.Code,
            ["windowsVirtualKeyCode"] = spec.VirtualKey,
            ["nativeVirtualKeyCode"] = spec.VirtualKey,
            ["modifiers"] = spec.Modifiers,
        };
        var r2 = await SendCommandAsync("Input.dispatchKeyEvent", up, 600, token).ConfigureAwait(false);
        return r2.Success ? BrowserResult.Ok("pressed") : BrowserResult.Fail(r2.Error);
    }

    public Task<BrowserResult> ReadPageAsync(CancellationToken token) =>
        EvaluateAsync("(document.body ? document.body.innerText : '')", token);

    public async Task<BrowserResult> ScreenshotAsync(CancellationToken token)
    {
        var response = await SendCommandAsync("Page.captureScreenshot", new Dictionary<string, object?> { ["format"] = "png" }, 900, token)
            .ConfigureAwait(false);
        if (!response.Success) return BrowserResult.Fail(response.Error);
        try
        {
            using var doc = JsonDocument.Parse(response.ResultJson);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
            {
                return BrowserResult.Ok("screenshot", data.GetString() ?? string.Empty);
            }
        }
        catch (JsonException) { }
        return BrowserResult.Fail("no screenshot data");
    }

    private async Task<BrowserResult> EvaluateAsync(string expression, CancellationToken token, int timeoutMs = 800)
    {
        var response = await SendCommandAsync("Runtime.evaluate", new Dictionary<string, object?>
        {
            ["expression"] = expression,
            ["returnByValue"] = true,
            ["awaitPromise"] = true,
        }, timeoutMs, token).ConfigureAwait(false);
        if (!response.Success) return BrowserResult.Fail(response.Error);
        try
        {
            using var doc = JsonDocument.Parse(response.ResultJson);
            if (doc.RootElement.TryGetProperty("result", out var result) &&
                result.TryGetProperty("value", out var value))
            {
                var text = value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? string.Empty
                    : value.GetRawText();
                return BrowserResult.Ok("ok", text);
            }
            if (doc.RootElement.TryGetProperty("exceptionDetails", out _))
            {
                return BrowserResult.Fail("page script failed");
            }
            return BrowserResult.Ok("ok", string.Empty);
        }
        catch (JsonException)
        {
            return BrowserResult.Fail("invalid CDP response");
        }
    }

    internal static string BuildClickExpression(string? target)
    {
        var json = JsonSerializer.Serialize(target ?? string.Empty);
        return "(function(){var t=" + json + ";if(!t)return false;var el=null;" +
               "var m=/^@?(\\d+)$/.exec(t);if(m){el=document.querySelector('[data-voxclick-idx=\"'+m[1]+'\"]');}" +
               "if(!el){try{el=document.querySelector(t)}catch(e){}}" +
               "if(!el){var q=t.toLowerCase();var cand=Array.from(document.querySelectorAll('a,button,[role=button],input[type=submit],input[type=button],label,[aria-label]'));" +
               "for(var i=0;i<cand.length;i++){var c=cand[i];var n=(c.innerText||c.value||c.getAttribute('aria-label')||c.title||'').trim().toLowerCase();if(n===q){el=c;break;}}" +
               "if(!el){for(var i=0;i<cand.length;i++){var c=cand[i];var n=(c.innerText||c.value||c.getAttribute('aria-label')||c.title||'').trim().toLowerCase();if(n&&n.indexOf(q)>=0){el=c;break;}}}}" +
               "if(!el)return false;try{el.scrollIntoView({block:'center'})}catch(e){}el.click();return true;})()";
    }

    internal static string BuildFillExpression(string? target, string? text)
    {
        var targetJson = JsonSerializer.Serialize(target ?? string.Empty);
        var textJson = JsonSerializer.Serialize(text ?? string.Empty);
        return "(function(){var t=" + targetJson + ",v=" + textJson + ";var el=null;" +
               "function find(q){if(!q)return null;var m=/^@?(\\d+)$/.exec(q);if(m){var e=document.querySelector('[data-voxclick-idx=\"'+m[1]+'\"]');if(e)return e;}" +
               "try{var e=document.querySelector(q);if(e)return e;}catch(e){}" +
               "var low=q.toLowerCase();var cand=Array.from(document.querySelectorAll('input,textarea,select,[contenteditable=true],[role=textbox],[role=searchbox],[role=combobox]'));" +
               "function name(c){return (c.getAttribute('aria-label')||c.getAttribute('placeholder')||c.getAttribute('name')||c.id||c.innerText||'').trim().toLowerCase();}" +
               "for(var i=0;i<cand.length;i++){if(name(cand[i])===low)return cand[i];}" +
               "for(var i=0;i<cand.length;i++){var n=name(cand[i]);if(n&&n.indexOf(low)>=0)return cand[i];}return null;}" +
               "el=find(t);if(!el)return 'missing';" +
               "var type=(el.getAttribute('type')||'').toLowerCase();var ac=(el.getAttribute('autocomplete')||'').toLowerCase();" +
               "if(type==='password'||ac.indexOf('cc-')===0||ac==='one-time-code')return 'sensitive';" +
               "try{el.focus();if(el.isContentEditable){el.innerText=v;}else{var proto=el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:el.tagName==='SELECT'?HTMLSelectElement.prototype:HTMLInputElement.prototype;" +
               "var setter=Object.getOwnPropertyDescriptor(proto,'value');if(setter&&setter.set)setter.set.call(el,v);else el.value=v;}" +
               "try{el.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:v}));}catch(e){el.dispatchEvent(new Event('input',{bubbles:true}));}" +
               "el.dispatchEvent(new Event('change',{bubbles:true}));return 'ok';}catch(e){return 'error';}})()";
    }

    internal static string BuildScrollExpression(string? direction)
    {
        var dir = (direction ?? "down").Trim().ToLowerInvariant();
        var json = JsonSerializer.Serialize(dir);
        return "(function(){var d=" + json + ";var h=Math.max(300,Math.round(window.innerHeight*0.85));" +
               "if(d==='top')window.scrollTo(0,0);else if(d==='bottom')window.scrollTo(0,Math.max(document.body.scrollHeight,document.documentElement.scrollHeight));" +
               "else if(d==='up')window.scrollBy(0,-h);else if(d==='left')window.scrollBy(-h,0);else if(d==='right')window.scrollBy(h,0);" +
               "else window.scrollBy(0,h);return true;})()";
    }

    internal static string BuildSnapshotExpression(int maxElements, int maxChars)
    {
        var maxEl = Math.Clamp(maxElements, 1, 120);
        var maxText = Math.Clamp(maxChars, 200, 12000);
        var take =
            "var old=document.querySelectorAll('[data-voxclick-idx]');for(var r=0;r<old.length;r++)old[r].removeAttribute('data-voxclick-idx');" +
            "function visible(el){var b=el.getBoundingClientRect();var s=window.getComputedStyle(el);return b.width>1&&b.height>1&&s.visibility!=='hidden'&&s.display!=='none'&&b.bottom>=0&&b.top<=window.innerHeight&&b.right>=0&&b.left<=window.innerWidth;}" +
            "function label(el){var tag=(el.tagName||'').toLowerCase();var type=(el.getAttribute('type')||'').toLowerCase();" +
            "if(tag==='input'||tag==='textarea'||tag==='select'){if(type==='password')return '[password field]';return (el.getAttribute('aria-label')||el.getAttribute('placeholder')||el.getAttribute('name')||el.id||'').replace(/\\s+/g,' ').trim().slice(0,80);}" +
            "return (el.getAttribute('aria-label')||el.innerText||el.title||el.getAttribute('name')||'').replace(/\\s+/g,' ').trim().slice(0,90);}" +
            "var nodes=document.querySelectorAll('a,button,input,select,textarea,[role=button],[role=link],[role=textbox],[role=searchbox],[role=combobox],[role=checkbox],[role=radio],[role=tab],[role=menuitem],[contenteditable=true],[onclick]');" +
            "var els=[];var idx=0;for(var i=0;i<nodes.length&&els.length<" + maxEl + ";i++){var el=nodes[i];" +
            "if((el.tagName||'').toLowerCase()==='input'&&(el.getAttribute('type')||'').toLowerCase()==='hidden')continue;" +
            "if(!visible(el))continue;idx++;el.setAttribute('data-voxclick-idx',String(idx));" +
            "els.push({i:idx,tag:(el.tagName||'').toLowerCase(),type:(el.getAttribute('type')||'').toLowerCase(),label:label(el),href:el.tagName==='A'?(el.getAttribute('href')||'').slice(0,120):''});}" +
            "var text=(document.body?document.body.innerText:'').replace(/\\n{3,}/g,'\\n\\n').trim().slice(0," + maxText + ");" +
            "res(JSON.stringify({title:document.title||'',url:location.href||'',elements:els,text:text}));";
        return "(function(){return new Promise(function(res){var done=false;function take(){" + take + "}" +
               "if(document.readyState==='complete'){take();return;}" +
               "var fired=false;function go(){if(fired)return;fired=true;take();}" +
               "window.addEventListener('load',go,{once:true});setTimeout(go,900);});})()";
    }

    private async Task<bool> IsEndpointAliveAsync(string baseUrl, int timeoutMs, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(timeoutMs);
            using var resp = await _http.GetAsync(baseUrl + "/json/version", HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private sealed record PageTarget(string? WsUrl, string Url);

    private async Task<List<PageTarget>> FetchPageTargetsAsync(string baseUrl, int port, CancellationToken token)
    {
        var result = new List<PageTarget>();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(700);
            using var resp = await _http.GetAsync(baseUrl + "/json/list", timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return result;
            var json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var type = item.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (!string.Equals(type, "page", StringComparison.OrdinalIgnoreCase)) continue;
                var ws = item.TryGetProperty("webSocketDebuggerUrl", out var w) ? w.GetString() : null;
                var url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "about:blank" : "about:blank";
                if (!BrowserUrlPolicy.IsLoopbackWebSocket(ws, port)) continue;
                result.Add(new PageTarget(ws, url));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // CDP endpoint unavailable: caller treats as no targets.
        }
        return result;
    }

    private async Task<PageTarget?> CreatePageTargetAsync(string baseUrl, int port, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(800);
            using var req = new HttpRequestMessage(HttpMethod.Put, baseUrl + "/json/new?about:blank");
            using var resp = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                using var fallback = await _http.GetAsync(baseUrl + "/json/new?about:blank", timeout.Token).ConfigureAwait(false);
                if (!fallback.IsSuccessStatusCode) return null;
                var json = await fallback.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                return ParseTarget(json, port);
            }
            var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return ParseTarget(body, port);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static PageTarget? ParseTarget(string json, int port)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var ws = root.TryGetProperty("webSocketDebuggerUrl", out var w) ? w.GetString() : null;
            var url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "about:blank" : "about:blank";
            return BrowserUrlPolicy.IsLoopbackWebSocket(ws, port) ? new PageTarget(ws, url) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsHttpPageUrl(string? url) =>
        Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsNormalPageUrl(string? url) =>
        string.Equals(url, "about:blank", StringComparison.OrdinalIgnoreCase) || IsHttpPageUrl(url);

    private static PageTarget? PickNormalTarget(List<PageTarget> targets) =>
        targets.FirstOrDefault(t => string.Equals(t.Url, "about:blank", StringComparison.OrdinalIgnoreCase)) ??
        targets.FirstOrDefault(t => IsHttpPageUrl(t.Url));

    private string CurrentWsUrl => _currentWsUrl;
    private string _currentWsUrl = "";
    private string _currentPageUrl = "";

    private async Task<bool> AttachAsync(string baseUrl, int port, string? wsUrl, string pageUrl, CancellationToken token)
    {
        if (!BrowserUrlPolicy.IsLoopbackWebSocket(wsUrl, port)) return false;
        DisposeSocket();
        try
        {
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connect.CancelAfter(800);
                await ws.ConnectAsync(new Uri(wsUrl!), connect.Token).ConfigureAwait(false);
            }
            _ws = ws;
            _currentWsUrl = wsUrl!;
            _currentPageUrl = pageUrl ?? string.Empty;
            _baseUrl = baseUrl;
            _currentPort = port;
            _recvCts = new CancellationTokenSource();
            _recvTask = Task.Run(() => ReceiveLoopAsync(ws, _recvCts.Token));
            StartupLog.Note("browser", $"cdp attached host={SafeHost(pageUrl)}");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            DisposeSocket();
            return false;
        }
    }

    private static string SafeHost(string? url)
    {
        if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out var uri)) return "page";
        return uri.Host;
    }

    private sealed record CdpResponse(bool Success, string ResultJson, string Error);

    private async Task<CdpResponse> SendCommandAsync(string method, object? parameters, int timeoutMs, CancellationToken token)
    {
        var ws = _ws;
        if (_disposed || ws == null || ws.State != WebSocketState.Open) return new CdpResponse(false, "", "not connected");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters ?? new Dictionary<string, object?>(),
            });
            var bytes = Encoding.UTF8.GetBytes(payload);
            await _sendLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
                }
            }
            finally
            {
                try { _sendLock.Release(); } catch { }
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Math.Max(50, timeoutMs));
            var message = await tcs.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
            {
                var msg = err.TryGetProperty("message", out var m) ? m.GetString() ?? "CDP error" : "CDP error";
                return new CdpResponse(false, "", msg);
            }
            return root.TryGetProperty("result", out var result)
                ? new CdpResponse(true, result.GetRawText(), "")
                : new CdpResponse(true, "{}", "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new CdpResponse(false, "", "timeout");
        }
        catch (Exception ex)
        {
            return new CdpResponse(false, "", ex.Message);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken token)
    {
        var buffer = new byte[32 * 1024];
        try
        {
            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (ms.Length == 0) continue;
                var json = Encoding.UTF8.GetString(ms.ToArray());
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("id", out var idEl) &&
                        idEl.ValueKind == JsonValueKind.Number &&
                        idEl.TryGetInt32(out var id) &&
                        _pending.TryGetValue(id, out var tcs))
                    {
                        tcs.TrySetResult(json);
                    }
                }
                catch (JsonException) { }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void DisposeSocket()
    {
        try { _recvCts?.Cancel(); } catch { }
        var ws = _ws;
        _ws = null;
        _currentWsUrl = "";
        _currentPageUrl = "";
        if (ws != null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).Wait(150);
                }
            }
            catch { }
            try { ws.Dispose(); } catch { }
        }
        try { _recvTask?.Wait(200); } catch { }
        try { _recvCts?.Dispose(); } catch { }
        _recvCts = null;
        _recvTask = null;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        DisposeSocket();
        foreach (var pair in _pending) pair.Value.TrySetResult("{}");
        _pending.Clear();
        _connectGate.Dispose();
        _sendLock.Dispose();
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}
