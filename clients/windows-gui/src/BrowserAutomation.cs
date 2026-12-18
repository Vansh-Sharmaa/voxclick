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

namespace Freefall.Windows;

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

    private readonly IBrowserBackend _backend;
    private readonly int _operationTimeoutMs;
    private readonly bool _enabled;

    public BrowserAutomation(IBrowserBackend? backend = null, int operationTimeoutMs = DefaultOperationTimeoutMs, bool? enabled = null)
    {
        _backend = backend ?? new CdpBrowserBackend();
        _operationTimeoutMs = Math.Clamp(operationTimeoutMs, 100, 15000);
        _enabled = enabled ?? SpeedFlags.FromEnvironment().BrowserAutomation;
    }

    public static bool Enabled => SpeedFlags.FromEnvironment().BrowserAutomation;

    public bool IsEnabled => _enabled;
    public bool IsConnected => _backend.IsConnected;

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

    private async Task<BrowserResult> RunAsync(
        Func<CancellationToken, Task<BrowserResult>> operation,
        CancellationToken token,
        string operationName)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(_operationTimeoutMs);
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
        _ = allowManagedLaunch;
        var envPort = Environment.GetEnvironmentVariable("VOXCLICK_BROWSER_DEBUG_PORT");
        if (debugPort.HasValue && debugPort.Value is >= 1 and <= 65535) _defaultPort = debugPort.Value;
        else if (BrowserUrlPolicy.TryDebugPort(envPort, out var parsed)) _defaultPort = parsed;
        else _defaultPort = DefaultDebugPort;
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

    private async Task<bool> ConnectCoreAsync(CancellationToken token)
    {
        var baseUrl = $"http://{Loopback}:{_defaultPort}";
        if (!await IsEndpointAliveAsync(baseUrl, 300, token).ConfigureAwait(false))
        {
            return false;
        }

        var targets = await FetchPageTargetsAsync(baseUrl, _defaultPort, token).ConfigureAwait(false);
        var target = PickNormalTarget(targets)
            ?? await CreatePageTargetAsync(baseUrl, _defaultPort, token).ConfigureAwait(false);
        if (target == null) return false;
        return await AttachAsync(baseUrl, _defaultPort, target.WsUrl, target.Url, token).ConfigureAwait(false);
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

    private async Task<BrowserResult> EvaluateAsync(string expression, CancellationToken token)
    {
        var response = await SendCommandAsync("Runtime.evaluate", new Dictionary<string, object?>
        {
            ["expression"] = expression,
            ["returnByValue"] = true,
            ["awaitPromise"] = true,
        }, 800, token).ConfigureAwait(false);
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
               "try{el=document.querySelector(t)}catch(e){}" +
               "if(!el){var q=t.toLowerCase();var cand=Array.from(document.querySelectorAll('a,button,[role=button],input[type=submit],input[type=button],label,[aria-label]'));" +
               "for(var i=0;i<cand.length;i++){var c=cand[i];var n=(c.innerText||c.value||c.getAttribute('aria-label')||c.title||'').trim().toLowerCase();if(n===q){el=c;break;}}" +
               "if(!el){for(var i=0;i<cand.length;i++){var c=cand[i];var n=(c.innerText||c.value||c.getAttribute('aria-label')||c.title||'').trim().toLowerCase();if(n&&n.indexOf(q)>=0){el=c;break;}}}}" +
               "if(!el)return false;try{el.scrollIntoView({block:'center'})}catch(e){}el.click();return true;})()";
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
